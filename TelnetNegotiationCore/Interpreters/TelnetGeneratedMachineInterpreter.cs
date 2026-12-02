using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Machine;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Interpreters;

/// <summary>
/// The StateAlchemist-generated machine that now drives every protocol's negotiation and subnegotiation.
/// Every interpreter built through <see cref="Builders.TelnetInterpreterBuilder"/> uses it.
/// </summary>
/// <remarks>
/// <c>ConfigureStateMachine</c> still runs for every plugin because it is also where a plugin
/// registers its initial negotiation offer, which has nothing to do with which machine reads bytes off
/// the wire.
/// </remarks>
public partial class TelnetInterpreter
{
    private TelnetCoreMachine? _generatedMachine;

    /// <summary>STATUS, when registered: it keeps a ledger of every verb sent and received.</summary>
    private Protocols.StatusProtocol? _statusLedger;

    /// <summary>Option bytes whose negotiation acceptance is wired to their real protocol logic so far.</summary>
    private static readonly Dictionary<byte, Type> s_wiredOptions = new()
    {
        [31] = typeof(Protocols.NAWSProtocol),
        [3] = typeof(Protocols.SuppressGoAheadProtocol),
        [25] = typeof(Protocols.EORProtocol),
        [1] = typeof(Protocols.EchoProtocol),
        [33] = typeof(Protocols.FlowControlProtocol),
        [32] = typeof(Protocols.TerminalSpeedProtocol),
        [35] = typeof(Protocols.XDisplayProtocol),
        [201] = typeof(Protocols.GMCPProtocol),
        [69] = typeof(Protocols.MSDPProtocol),
        [70] = typeof(Protocols.MSSPProtocol),
        [24] = typeof(Protocols.TerminalTypeProtocol),
        [42] = typeof(Protocols.CharsetProtocol),
        [39] = typeof(Protocols.NewEnvironProtocol),
        [36] = typeof(Protocols.EnvironProtocol),
        [90] = typeof(Protocols.MSPProtocol),
        [91] = typeof(Protocols.MXPProtocol),
        [86] = typeof(Protocols.MCCPProtocol),
        [87] = typeof(Protocols.MCCPProtocol),
        [34] = typeof(Protocols.LineModeProtocol),
        [37] = typeof(Protocols.AuthenticationProtocol),
        [38] = typeof(Protocols.EncryptionProtocol),
        [0] = typeof(Protocols.TransmitBinaryProtocol),
        [5] = typeof(Protocols.StatusProtocol),
        [6] = typeof(Protocols.TimingMarkProtocol),
        [18] = typeof(Protocols.LogoutProtocol),
        [23] = typeof(Protocols.SendLocationProtocol),
        [44] = typeof(Protocols.ComPortProtocol),
        [93] = typeof(Protocols.ZMPProtocol),
        [102] = typeof(Protocols.AardwolfProtocol),
        [200] = typeof(Protocols.ATCPProtocol),
    };

    /// <summary>Builds and starts the generated machine. Called once, after plugins have configured themselves.</summary>
    internal async ValueTask StartGeneratedMachineAsync()
    {
        _statusLedger = PluginManager?.GetPlugin<Protocols.StatusProtocol>();
        _generatedMachine = new TelnetCoreMachine(new GeneratedContext(this), new TelnetMachineConfig(CarriageReturnMode))
        {
            TransitionFailed = LogTransitionFailure,
            ValueUnhandled = (state, value) => _logger.LogCritical(
                "Generated machine did not handle byte {Value} while {State} was active.", value, state.Name),
        };
        await _generatedMachine.StartAsync();
        await _generatedMachine.FireAsync(new InitializeConnection());
    }

    private void LogTransitionFailure(Exception exception, StateAlchemist.TransitionInfo<byte> transition) =>
        _logger.LogError(
            exception,
            "Generated machine {Phase} failure in {Transition} from {Source} to {Target} while {Leaf} was active. Connection continues.",
            transition.Phase,
            transition.Transition,
            transition.Source.Name,
            transition.Target.Name,
            transition.Leaf.Name);

    /// <summary>Fires telnet bytes through cooperative protocol boundaries.</summary>
    private async ValueTask FireGeneratedBytesAsync(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            var offset = 0;
            while (offset < bytes.Length)
            {
                var consumed = await _generatedMachine!.FireUntilBoundaryAsync(bytes.Slice(offset, Math.Min(MachineBatchSize, bytes.Length - offset)));
                if (consumed <= 0)
                {
                    throw new InvalidOperationException("The generated machine returned a batch boundary without consuming input.");
                }

                offset += consumed;
                await DrainPendingInputAsync();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Dropping telnet input that could not be processed by the generated machine. Connection continues.");
        }
    }

    /// <summary>
    /// Bridges the generated machine to this interpreter's own buffer, callbacks and plugins — the same
    /// things <see cref="Plugins.ProtocolContext"/> bridges protocol handlers to, reused rather than
    /// duplicated. Nested so it can reach this interpreter's private members the way any other part of it
    /// can, the same reason <c>TelnetSafeInterpreter.cs</c> and its neighbours are partial classes of it
    /// rather than separate collaborators.
    /// </summary>
    private sealed class GeneratedContext(TelnetInterpreter owner) : TelnetCoreContext
    {
        public override void Write(ReadOnlySpan<byte> text)
        {
            // Ordinary text with nothing watching it byte by byte: one copy for the whole run.
            if (owner._pendingInputCallbacks.Count == 0 && owner._pendingInputWrites.Count == 0
                && owner._inputByteFilter is null && owner.CallbackOnByteAsync is null && owner.InputByteObserver is null)
            {
                owner.WriteSpanToBuffer(text);
                return;
            }

            for (var position = 0; position < text.Length; position++)
            {
                if (owner._pendingInputCallbacks.Count > 0 || owner._pendingInputWrites.Count > 0)
                {
                    // A Run transition has already consumed this whole span. Preserve only its
                    // remaining application bytes until the report finishes at the async boundary.
                    owner._pendingInputWrites.Enqueue((text.Slice(position).ToArray(), owner.CurrentEncoding));
                    owner._generatedMachine!.RequestBatchBoundary();
                    return;
                }

                var b = text[position];
                // Unobserved ordinary text keeps the allocation-free synchronous path.
                if (owner._inputByteFilter is null && owner.CallbackOnByteAsync is null && owner.InputByteObserver is null)
                {
                    owner.WriteToBufferAndAdvance(b);
                }
                else
                {
                    var write = owner.WriteToBufferAndAdvanceAsync(b);
                    if (write.IsCompleted) write.GetAwaiter().GetResult();
                    else
                    {
                        // A synchronous machine Write cannot await. Stop at its cooperative
                        // boundary instead of blocking a thread; the next iteration retains any
                        // suffix until this byte (observer, filter and echo) has finished.
                        owner.QueueInputWriteCompletion(write);
                        owner._generatedMachine!.RequestBatchBoundary();
                    }
                }
            }

            if (owner._pendingInputCallbacks.Count > 0)
                owner._generatedMachine!.RequestBatchBoundary();
        }

        internal override async ValueTask ObserveLineControlAsync(byte value)
        {
            // A preserved CR can have queued an asynchronous legacy callback within this same
            // transition. Finish it before observing the next original line-control byte.
            await owner.DrainPendingInputAsync();
            await owner.ObserveInputByteAsync(value);
        }

        public override ValueTask SubmitAsync() => owner.WriteToOutput();

        public override ValueTask NegotiateAsync(byte verb, byte option)
        {
            if (owner.StormGuard is not { } guard || !guard.NoteInbound(out var stormBegan))
            {
                return DispatchNegotiationAsync(verb, option);
            }

            if (stormBegan)
            {
                owner._logger.LogWarning(
                    "Connection: more than {Threshold} negotiation commands in one window. Not answering negotiation until it ends.",
                    guard.Threshold);
            }

            return DispatchInStormAsync(verb, option);
        }

        private async ValueTask DispatchInStormAsync(byte verb, byte option)
        {
            // Set inside this async method, so it flows into everything the dispatch awaits and is gone
            // again when it returns.
            owner._answeringInStorm.Value = true;
            await DispatchNegotiationAsync(verb, option);
        }

        private async ValueTask DispatchNegotiationAsync(byte verb, byte option)
        {
            owner._statusLedger?.NoteReceived(verb, option);
            if (s_wiredOptions.TryGetValue(option, out var type) && owner.PluginManager?.IsPluginEnabled(type) == true)
            {
                switch (owner.PluginManager.GetPlugin(type))
                {
                    case Protocols.NAWSProtocol naws:
                        await naws.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.SuppressGoAheadProtocol sga:
                        await sga.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.EORProtocol eor:
                        await eor.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.EchoProtocol echo:
                        await echo.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.FlowControlProtocol flowControl:
                        await flowControl.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.TerminalSpeedProtocol tspeed:
                        await tspeed.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.XDisplayProtocol xdisploc:
                        await xdisploc.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.GMCPProtocol gmcp:
                        await gmcp.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.MSDPProtocol msdp:
                        await msdp.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.MSSPProtocol mssp:
                        await mssp.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.TerminalTypeProtocol ttype:
                        await ttype.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.CharsetProtocol charset:
                        await charset.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.NewEnvironProtocol newEnviron:
                        await newEnviron.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.EnvironProtocol environ:
                        await environ.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.MSPProtocol msp:
                        await msp.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.MXPProtocol mxp:
                        await mxp.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.MCCPProtocol mccp:
                        await mccp.OnPeerNegotiatedAsync(verb, option, Context());
                        return;
                    case Protocols.LineModeProtocol lineMode:
                        await lineMode.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.AuthenticationProtocol authentication:
                        await authentication.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.EncryptionProtocol encryption:
                        await encryption.OnPeerNegotiatedAsync(verb, Context());
                        return;
                    case Protocols.IOptionNegotiationHandler handler:
                        await handler.OnPeerNegotiatedAsync(verb, option, Context());
                        return;
                }
            }

            await RefuseAsync(verb, option);
        }

        /// <summary>Refuses an option by its own number, the same answer an unclaimed one gets today.</summary>
        /// <remarks>
        /// Which verb refuses which is RFC 854's asymmetric pairing, and it lives in
        /// <see cref="Helpers.OptionNegotiation"/> rather than here so that this refusal and each
        /// protocol's own cannot drift apart. A null answer means none is owed -- a <c>DONT</c> or
        /// <c>WONT</c> is itself a refusal, and refusing a refusal is not a telnet exchange.
        /// </remarks>
        private async ValueTask RefuseAsync(byte verb, byte option)
        {
            var refusal = Helpers.OptionNegotiation.AnswerFor(honour: false, verb, option);
            if (refusal is null)
            {
                return;
            }

            owner._logger.LogDebug("Connection: refusing option {Option} with {Refusal}.", option, refusal[1]);
            await owner.WriteToNetworkAsync(refusal);
        }

        // The catch-all for a subnegotiation this class has no dedicated handler for: an option the
        // library structurally parses but does not otherwise act on, or one of the "malformed command
        // byte" recoveries (see the various IgnoreMalformed transitions across Machine/*.cs) that route
        // into the shared SubNegotiating/EndSubNegotiation discard states rather than wedging the
        // connection. Nothing to do in either case.
        public override ValueTask SubNegotiatedAsync(byte option, ReadOnlyMemory<byte> payload) => default;

        public override ValueTask StatusSendAsync() =>
            TryGetEnabledPlugin<Protocols.StatusProtocol>(out var status) ? status.OnStatusSendAsync(Context()) : default;

        public override ValueTask StatusIsStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.StatusProtocol>(out var status)) status.BeginReport();
            return default;
        }

        public override ValueTask StatusIsOptionAsync(byte verb, byte option)
        {
            if (TryGetEnabledPlugin<Protocols.StatusProtocol>(out var status)) status.AddReportEntry(verb, option);
            return default;
        }

        public override ValueTask StatusIsEndedAsync() =>
            TryGetEnabledPlugin<Protocols.StatusProtocol>(out var status) ? status.CompleteReportAsync(Context()) : default;

        public override ValueTask SendLocationStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.SendLocationProtocol>(out var sendLocation)) sendLocation.BeginLocation();
            return default;
        }

        public override ValueTask SendLocationDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.SendLocationProtocol>(out var sendLocation)) sendLocation.AppendLocation(data.Span);
            return default;
        }

        public override ValueTask SendLocationEndedAsync() =>
            TryGetEnabledPlugin<Protocols.SendLocationProtocol>(out var sendLocation) ? sendLocation.CompleteLocationAsync(Context()) : default;

        public override ValueTask ComPortStartedAsync(byte command)
        {
            if (TryGetEnabledPlugin<Protocols.ComPortProtocol>(out var comPort)) comPort.BeginMessage(command);
            return default;
        }

        public override ValueTask ComPortDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.ComPortProtocol>(out var comPort)) comPort.AppendMessage(data.Span);
            return default;
        }

        public override ValueTask ComPortEndedAsync() =>
            TryGetEnabledPlugin<Protocols.ComPortProtocol>(out var comPort) ? comPort.CompleteMessageAsync(Context()) : default;

        public override ValueTask ZmpStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.ZMPProtocol>(out var zmp)) zmp.BeginCommand();
            return default;
        }

        public override ValueTask ZmpDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.ZMPProtocol>(out var zmp)) zmp.AppendCommand(data.Span);
            return default;
        }

        public override ValueTask ZmpStringEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.ZMPProtocol>(out var zmp)) zmp.EndString(Context());
            return default;
        }

        public override ValueTask ZmpEndedAsync() =>
            TryGetEnabledPlugin<Protocols.ZMPProtocol>(out var zmp) ? zmp.CompleteCommandAsync(Context()) : default;

        public override ValueTask AardwolfStartedAsync(byte channel)
        {
            if (TryGetEnabledPlugin<Protocols.AardwolfProtocol>(out var aardwolf)) aardwolf.BeginMessage(channel);
            return default;
        }

        public override ValueTask AardwolfDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.AardwolfProtocol>(out var aardwolf)) aardwolf.AppendMessage(data.Span);
            return default;
        }

        public override ValueTask AardwolfEndedAsync() =>
            TryGetEnabledPlugin<Protocols.AardwolfProtocol>(out var aardwolf) ? aardwolf.CompleteMessageAsync(Context()) : default;

        public override ValueTask AtcpStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.ATCPProtocol>(out var atcp)) atcp.BeginMessage();
            return default;
        }

        public override ValueTask AtcpNameDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.ATCPProtocol>(out var atcp)) atcp.AppendName(data.Span);
            return default;
        }

        public override ValueTask AtcpValueDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.ATCPProtocol>(out var atcp)) atcp.AppendValue(data.Span);
            return default;
        }

        public override ValueTask AtcpEndedAsync() =>
            TryGetEnabledPlugin<Protocols.ATCPProtocol>(out var atcp) ? atcp.CompleteMessageAsync(Context()) : default;

        public override ValueTask SlcStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.LineModeProtocol>(out var lineMode)) lineMode.BeginSlc();
            return default;
        }

        public override ValueTask SlcTripletAsync(byte function, byte flags, byte value)
        {
            if (TryGetEnabledPlugin<Protocols.LineModeProtocol>(out var lineMode)) lineMode.AddSlcTriplet(function, flags, value);
            return default;
        }

        public override ValueTask SlcEndedAsync() =>
            TryGetEnabledPlugin<Protocols.LineModeProtocol>(out var lineMode) ? lineMode.CompleteSlcAsync(Context()) : default;

        // Same discriminator-byte restoration AuthenticationSendAsync/AuthenticationIsAsync need --
        // ENCRYPT shares AUTHENTICATION's exact Stateless capture shape (RFC 2946 mirrors RFC 2941's).
        public override ValueTask EncryptionSendAsync(byte[] data)
        {
            if (TryGetEnabledPlugin<Protocols.EncryptionProtocol>(out var encryption))
            {
                return encryption.ProcessEncryptionSupportFromBytesAsync(PrependAuthCommand(1, data), Context());
            }

            return default;
        }

        public override ValueTask EncryptionIsAsync(byte[] data)
        {
            if (TryGetEnabledPlugin<Protocols.EncryptionProtocol>(out var encryption))
            {
                return encryption.ProcessEncryptionIsFromBytesAsync(PrependAuthCommand(0, data), Context());
            }

            return default;
        }

        public override ValueTask EncryptionStartAsync(byte[] keyId)
        {
            if (TryGetEnabledPlugin<Protocols.EncryptionProtocol>(out var encryption))
            {
                return encryption.ProcessEncryptionStartFromBytesAsync(keyId, Context());
            }

            return default;
        }

        public override ValueTask EncryptionEndAsync()
        {
            if (TryGetEnabledPlugin<Protocols.EncryptionProtocol>(out var encryption))
            {
                return encryption.ProcessEncryptionEndFromBytesAsync(Context());
            }

            return default;
        }

        public override ValueTask MsdpStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MSDPProtocol>(out var msdp))
            {
                msdp.StartMsdpMessage();
            }

            return default;
        }

        public override ValueTask MsdpDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.MSDPProtocol>(out var msdp))
            {
                msdp.AppendMsdpBytes(data);
            }

            return default;
        }

        public override ValueTask MsdpEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MSDPProtocol>(out var msdp))
            {
                return msdp.CompleteMsdpAsync(Context());
            }

            return default;
        }
        public override ValueTask MsspStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MSSPProtocol>(out var mssp))
            {
                mssp.StartMsspMessage();
            }

            return default;
        }

        public override ValueTask MsspVariableMarkerAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MSSPProtocol>(out var mssp))
            {
                mssp.OnMsspVariableMarker(Context());
            }

            return default;
        }

        public override ValueTask MsspValueMarkerAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MSSPProtocol>(out var mssp))
            {
                mssp.OnMsspValueMarker(Context());
            }

            return default;
        }

        public override ValueTask MsspDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.MSSPProtocol>(out var mssp))
            {
                mssp.AppendMsspBytes(data);
            }

            return default;
        }

        public override ValueTask MsspEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MSSPProtocol>(out var mssp))
            {
                return mssp.CompleteMsspAsync(Context());
            }

            return default;
        }
        public override ValueTask FlowControlAsync(byte command)
        {
            if (TryGetEnabledPlugin<Protocols.FlowControlProtocol>(out var flowControl))
            {
                return flowControl.OnFlowControlCommandAsync(command, Context());
            }

            return default;
        }
        public override ValueTask LineModeAsync(byte kind, byte[] data)
        {
            if (TryGetEnabledPlugin<Protocols.LineModeProtocol>(out var lineMode))
            {
                return lineMode.CompleteLineModeFromBytesAsync(kind, data, Context());
            }

            return default;
        }
        public override ValueTask GmcpStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.GMCPProtocol>(out var gmcp))
            {
                gmcp.StartGmcpMessage();
            }

            return default;
        }

        public override ValueTask GmcpDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.GMCPProtocol>(out var gmcp))
            {
                gmcp.AppendGmcpBytes(data);
            }

            return default;
        }

        public override ValueTask GmcpEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.GMCPProtocol>(out var gmcp))
            {
                return gmcp.CompleteGmcpAsync(Context());
            }

            return default;
        }
        public override ValueTask CharsetRequestAsync(byte[] text)
        {
            if (TryGetEnabledPlugin<Protocols.CharsetProtocol>(out var charset))
            {
                return charset.CompleteCharsetRequestFromBytesAsync(text, Context());
            }

            return default;
        }

        public override ValueTask CharsetAcceptedAsync(byte[] text)
        {
            if (TryGetEnabledPlugin<Protocols.CharsetProtocol>(out var charset))
            {
                return charset.CompleteAcceptedCharsetFromBytesAsync(text, Context());
            }

            return default;
        }

        public override ValueTask CharsetRejectedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.CharsetProtocol>(out var charset))
            {
                charset.RejectOutstandingOffer();
            }
            return default;
        }

        public override ValueTask CharsetTTableStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.CharsetProtocol>(out var charset))
            {
                charset.StartTTableMessage();
            }

            return default;
        }

        public override ValueTask CharsetTTableDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.CharsetProtocol>(out var charset))
            {
                charset.AppendTTableBytes(data);
            }

            return default;
        }

        public override ValueTask CharsetTTableEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.CharsetProtocol>(out var charset))
            {
                return charset.CompleteTTableFromBufferAsync(Context());
            }

            return default;
        }

        public override ValueTask CharsetTTableRejectedAsync() => default;
        public override ValueTask CharsetTTableAckAsync() => default;
        public override ValueTask CharsetTTableNakAsync() => default;
        // The module hands over the bytes after the IS/SEND discriminator; the plugin's own
        // Stateless-era capture included that discriminator as the callback data's first byte (the
        // byte value doubling as both the Stateless trigger that entered the capturing state and the
        // first trigger OnEntryFrom captured into it) -- AuthenticationTests.cs locks that shape in
        // (e.g. ServerCanReceiveAndProcessAuthenticationResponse expects data[0] to be the IS command),
        // so it is restored here rather than changed out from under existing consumers.
        public override ValueTask AuthenticationSendAsync(byte[] data)
        {
            if (TryGetEnabledPlugin<Protocols.AuthenticationProtocol>(out var authentication))
            {
                return authentication.RespondToAuthenticationSendFromBytesAsync(PrependAuthCommand(1, data), Context());
            }

            return default;
        }

        public override ValueTask AuthenticationIsAsync(byte[] data)
        {
            if (TryGetEnabledPlugin<Protocols.AuthenticationProtocol>(out var authentication))
            {
                return authentication.ProcessAuthenticationResponseFromBytesAsync(PrependAuthCommand(0, data), Context());
            }

            return default;
        }

        private static byte[] PrependAuthCommand(byte command, byte[] data)
        {
            var withCommand = new byte[data.Length + 1];
            withCommand[0] = command;
            Array.Copy(data, 0, withCommand, 1, data.Length);
            return withCommand;
        }
        public override ValueTask MxpStartedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MXPProtocol>(out var mxp))
            {
                return mxp.StartMxpModeAsync(Context());
            }

            return default;
        }

        public override ValueTask GoAheadAsync()
        {
            if (TryGetEnabledPlugin<Protocols.SuppressGoAheadProtocol>(out var sga))
            {
                return sga.OnBareGoAheadAsync(Context());
            }

            return default;
        }

        public override ValueTask AreYouThereAsync() =>
            owner.CallbackOnAreYouThereAsync is { } answer ? answer(owner) : default;

        public override ValueTask EorAsync()
        {
            if (TryGetEnabledPlugin<Protocols.EORProtocol>(out var eor))
            {
                return eor.OnBareEorAsync();
            }

            return default;
        }
        public override ValueTask TerminalTypeRequestedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.TerminalTypeProtocol>(out var ttype))
            {
                return ttype.OnRequestedAsync(Context());
            }

            return default;
        }

        public override ValueTask TerminalTypeAsync(byte[] text)
        {
            if (TryGetEnabledPlugin<Protocols.TerminalTypeProtocol>(out var ttype))
            {
                return ttype.CompleteTerminalTypeFromBytesAsync(text, Context());
            }

            return default;
        }
        public override ValueTask NewEnvironStartedAsync(byte command)
        {
            if (TryGetEnabledPlugin<Protocols.NewEnvironProtocol>(out var newEnviron))
            {
                return newEnviron.OnNewEnvironStartedAsync(command, Context());
            }

            return default;
        }

        public override ValueTask NewEnvironVarAsync()
        {
            if (TryGetEnabledPlugin<Protocols.NewEnvironProtocol>(out var newEnviron))
            {
                return newEnviron.OnNewEnvironVarMarkerAsync(Context());
            }

            return default;
        }

        public override ValueTask NewEnvironUserVarAsync()
        {
            if (TryGetEnabledPlugin<Protocols.NewEnvironProtocol>(out var newEnviron))
            {
                return newEnviron.OnNewEnvironUserVarMarkerAsync(Context());
            }

            return default;
        }

        public override ValueTask NewEnvironValueAsync()
        {
            if (TryGetEnabledPlugin<Protocols.NewEnvironProtocol>(out var newEnviron))
            {
                return newEnviron.OnNewEnvironValueMarkerAsync(Context());
            }

            return default;
        }

        public override ValueTask NewEnvironDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.NewEnvironProtocol>(out var newEnviron))
            {
                return newEnviron.OnNewEnvironDataAsync(data, Context());
            }

            return default;
        }

        public override ValueTask NewEnvironEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.NewEnvironProtocol>(out var newEnviron))
            {
                return newEnviron.OnNewEnvironEndedAsync(Context());
            }

            return default;
        }
        public override ValueTask XDisplayLocationRequestedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.XDisplayProtocol>(out var xdisploc))
            {
                return xdisploc.OnRequestedAsync(Context());
            }

            return default;
        }

        public override ValueTask XDisplayLocationAsync(byte[] text)
        {
            if (TryGetEnabledPlugin<Protocols.XDisplayProtocol>(out var xdisploc))
            {
                return xdisploc.CompleteXDisplayLocationFromBytesAsync(text, Context());
            }

            return default;
        }
        public override async ValueTask Mccp2MarkerAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MCCPProtocol>(out var mccp))
            {
                try
                {
                    await mccp.OnMccp2MarkerAsync(Context());
                }
                finally
                {
                    owner._generatedMachine!.RequestBatchBoundary();
                }
            }
        }

        public override async ValueTask Mccp3MarkerAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MCCPProtocol>(out var mccp))
            {
                try
                {
                    await mccp.OnMccp3MarkerAsync(Context());
                }
                finally
                {
                    owner._generatedMachine!.RequestBatchBoundary();
                }
            }
        }

        public override async ValueTask Mccp1MarkerAsync()
        {
            if (TryGetEnabledPlugin<Protocols.MCCPProtocol>(out var mccp))
            {
                try
                {
                    await mccp.OnMccp1MarkerAsync(Context());
                }
                finally
                {
                    owner._generatedMachine!.RequestBatchBoundary();
                }
            }
        }
        public override ValueTask EnvironStartedAsync(byte command)
        {
            if (TryGetEnabledPlugin<Protocols.EnvironProtocol>(out var environ))
            {
                return environ.OnEnvironStartedAsync(command, Context());
            }

            return default;
        }

        public override ValueTask EnvironVarAsync()
        {
            if (TryGetEnabledPlugin<Protocols.EnvironProtocol>(out var environ))
            {
                return environ.OnEnvironVarMarkerAsync(Context());
            }

            return default;
        }

        public override ValueTask EnvironValueAsync()
        {
            if (TryGetEnabledPlugin<Protocols.EnvironProtocol>(out var environ))
            {
                return environ.OnEnvironValueMarkerAsync(Context());
            }

            return default;
        }

        public override ValueTask EnvironDataAsync(ReadOnlyMemory<byte> data)
        {
            if (TryGetEnabledPlugin<Protocols.EnvironProtocol>(out var environ))
            {
                return environ.OnEnvironDataAsync(data, Context());
            }

            return default;
        }

        public override ValueTask EnvironEndedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.EnvironProtocol>(out var environ))
            {
                return environ.OnEnvironEndedAsync(Context());
            }

            return default;
        }
        public override ValueTask TerminalSpeedRequestedAsync()
        {
            if (TryGetEnabledPlugin<Protocols.TerminalSpeedProtocol>(out var tspeed))
            {
                return tspeed.OnRequestedAsync(Context());
            }

            return default;
        }

        public override ValueTask TerminalSpeedAsync(byte[] text)
        {
            if (TryGetEnabledPlugin<Protocols.TerminalSpeedProtocol>(out var tspeed))
            {
                return tspeed.CompleteTerminalSpeedFromBytesAsync(text, Context());
            }

            return default;
        }

        public override ValueTask WindowSizeAsync(int width, int height)
        {
            if (TryGetEnabledPlugin<Protocols.NAWSProtocol>(out var naws))
            {
                return naws.OnWindowSizeAsync(width, height, Context());
            }

            return default;
        }

        /// <summary>
        /// A protocol's own methods take <see cref="IProtocolContext"/>; this is the one this
        /// interpreter already owns -- the same instance <see cref="Builders.TelnetInterpreterBuilder.BuildAsync"/>
        /// created and populated (<c>WithClientIdentity</c>'s shared state included) before any plugin
        /// configured itself, not a fresh one. A second instance would carry an empty shared-state
        /// dictionary of its own -- <see cref="Plugins.ProtocolContext"/> keeps it per instance -- so a
        /// protocol reading, say, the client identity through this seam would silently see none.
        /// </summary>
        private IProtocolContext Context() => owner.SharedProtocolContext!;

        /// <summary>
        /// Every dispatch in this class goes through this rather than a bare <c>GetPlugin</c>: a disabled
        /// plugin is still registered (<c>GetPlugin</c> would find it) because
        /// <c>ProtocolPluginManager.DisablePluginAsync</c> never tells the peer to stop negotiating --
        /// it only flips <c>IsEnabled</c>. Without this gate, a peer that negotiated an option before
        /// this side disabled the plugin could keep sending subnegotiation data and have it delivered
        /// as if nothing had changed, undoing what disabling the plugin was meant to do. Matches
        /// <see cref="NegotiateAsync"/>'s own <c>IsPluginEnabled</c> gate above.
        /// </summary>
        private bool TryGetEnabledPlugin<T>(out T plugin) where T : class, ITelnetProtocolPlugin
        {
            if (owner.PluginManager?.IsPluginEnabled(typeof(T)) == true &&
                owner.PluginManager.GetPlugin(typeof(T)) is T found)
            {
                plugin = found;
                return true;
            }

            plugin = null!;
            return false;
        }
    }

    /// <summary>
    /// Set once by <see cref="Builders.TelnetInterpreterBuilder.BuildAsync"/>, before
    /// <see cref="StartGeneratedMachineAsync"/> runs, to the same <see cref="Plugins.ProtocolContext"/>
    /// every plugin was configured and initialized against.
    /// </summary>
    internal IProtocolContext? SharedProtocolContext { get; set; }
}

