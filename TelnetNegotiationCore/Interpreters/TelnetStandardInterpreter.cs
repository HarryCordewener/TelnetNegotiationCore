using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using TelnetNegotiationCore.Models;
using Microsoft.Extensions.Logging;

namespace TelnetNegotiationCore.Interpreters;

/// <summary>
/// Interprets the bytes passed to <see cref="InterpretByteArrayAsync"/> and writes what it sends through
/// <see cref="CallbackNegotiationAsync"/>, so it runs, and is tested, without a socket.
/// </summary>
/// <remarks>
/// The <see cref="IAsyncDisposable"/> here is load-bearing, however redundant it looks next to a
/// <see cref="DisposeAsync"/> that was already written and already correct. <c>await using</c> finds
/// that method by pattern, so the disposal ran for anyone who wrote the <c>await using</c> by hand
/// and for nobody else — a DI container, a collection of disposables, or any <c>is IAsyncDisposable</c>
/// test looked at the type, saw nothing, and let the interpreter and every plugin it owns leak.
/// </remarks>
public partial class TelnetInterpreter : IAsyncDisposable
{
    /// <summary>
    /// A list of functions to call at the start.
    /// </summary>
    private readonly List<Func<ValueTask>> _initialCall;

    /// <summary>
    /// The plugin manager for protocol plugins (null if not using plugin-based API).
    /// </summary>
    public Plugins.ProtocolPluginManager? PluginManager { get; internal set; }

    /// <summary>
    /// The current Encoding used for interpreting incoming non-negotiation text, and what we should send on outbound.
    /// </summary>
    public Encoding CurrentEncoding { get; internal set; } = Encoding.UTF8;

    /// <summary>
    /// The longest line of ordinary (non-negotiation) input this connection will assemble, in bytes.
    /// Defaults to 5 MiB.
    /// </summary>
    /// <remarks>
    /// A peer decides when to send a newline, so this is the one accumulator an untrusted peer can
    /// grow simply by never terminating a line. A line that passes this is <em>dropped</em>, never
    /// truncated — a line cut at an arbitrary point is a different line, not a shorter one — and the
    /// connection carries on with the next.
    /// </remarks>
    public int MaxBufferSize { get; init; } = DefaultMaxBufferSize;

    /// <summary>
    /// The default value of <see cref="MaxBufferSize"/>: 5 MiB.
    /// </summary>
    public const int DefaultMaxBufferSize = 5242880;

    /// <summary>
    /// What to do with a carriage return that is not part of a <c>CR LF</c> pair. Defaults to
    /// <see cref="Models.CarriageReturnMode.Drop"/>, which is what this library has always done.
    /// </summary>
    /// <remarks>
    /// Set through <c>TelnetInterpreterBuilder.WithCarriageReturnMode</c> or one of its named
    /// shorthands. <c>init</c>-only because the meaning of a carriage return must not change part-way
    /// through a stream: a peer's bytes would then parse differently depending on when the setting
    /// was written.
    /// </remarks>
    public Models.CarriageReturnMode CarriageReturnMode { get; init; } = DefaultCarriageReturnMode;

    /// <summary>The default value of <see cref="CarriageReturnMode"/>.</summary>
    public const Models.CarriageReturnMode DefaultCarriageReturnMode = Models.CarriageReturnMode.Drop;

    /// <summary>
    /// Local buffer for accumulating line data. Allocated on the first byte of input rather than in
    /// the constructor, so that <see cref="MaxBufferSize"/> (an init property, assigned after the
    /// constructor has run) is honoured and a negotiation-only connection allocates nothing.
    /// </summary>
    /// <remarks>
    /// It starts at <see cref="InitialBufferCapacity"/> and doubles towards <see cref="MaxBufferSize"/>
    /// as a line needs it, rather than allocating the ceiling up front: the ceiling is a bound on what
    /// a hostile peer may do, not a size any real line reaches, and a server holding thousands of idle
    /// connections should not pay 5 MiB apiece to hold "look".
    /// </remarks>
    private byte[]? _buffer;

    /// <summary>
    /// Capacity of <see cref="_buffer"/>, held separately so the per-byte path is one integer
    /// comparison that covers "not allocated yet" and "full" together.
    /// </summary>
    private int _bufferCapacity;

    /// <summary>
    /// Starting capacity of the line buffer. Comfortably larger than any line a MUD sends.
    /// </summary>
    private const int InitialBufferCapacity = 1024;

    /// <summary>
    /// Above this, the line buffer is released rather than retained once its line is delivered, so
    /// that one unusually large line does not hold its allocation for the life of the connection.
    /// Matches <see cref="Helpers.SubnegotiationBuffer"/>'s policy.
    /// </summary>
    private const int RetainedBufferCapacity = 64 * 1024;

    /// <summary>
    /// Buffer position where we are writing.
    /// </summary>
    private int _bufferPosition;

    /// <summary>
    /// Whether the line currently being assembled has already passed <see cref="MaxBufferSize"/>,
    /// and so is going to be discarded whole when its newline finally arrives.
    /// </summary>
    private bool _bufferOverflowed;

    /// <summary>
    /// <see cref="CurrentEncoding"/> as it stood when the line currently being assembled began, or
    /// null when no line is open. This, not the encoding at newline time, is what the line is
    /// delivered with.
    /// </summary>
    /// <remarks>
    /// CHARSET can complete part-way through a line, because RFC 2066 page 9 only asks a peer to
    /// hold data back while a subnegotiation runs — "While a CHARSET subnegotiation is in progress,
    /// data SHOULD be queued" — and a SHOULD is not a MUST. When a peer sends anyway, the bytes
    /// already buffered were written in the encoding that was in force when they were sent, and no
    /// later negotiation can change what the peer already put on the wire.
    ///
    /// A line that straddles the switch is genuinely ambiguous: bytes the peer sent after it moved
    /// really are in the new encoding, and one label cannot describe both halves. That ambiguity is
    /// the sender's to avoid by queueing, and is why the RFC asks. Binding at line start is the half
    /// that is right for the case that actually happens — a banner written whole in the old encoding
    /// whose newline arrives after negotiation settles — and it never invents an encoding the peer
    /// had not yet agreed to.
    /// </remarks>
    private Encoding? _lineEncoding;

    /// <summary>
    /// How many items have been accepted onto <see cref="_byteChannel"/>, and how many the processing
    /// loop has finished handling. <see cref="WaitForProcessingAsync"/> is the difference between
    /// them.
    /// </summary>
    /// <remarks>
    /// Counted per channel item rather than per decoded byte, because an item is the unit that gets
    /// queued: one wire byte through an inbound transform can decode to none or to many, and all of
    /// that is the handling of the one item that was written.
    /// </remarks>
    private long _itemsQueued;

    /// <inheritdoc cref="_itemsQueued"/>
    private long _itemsHandled;

    /// <summary>
    /// Completed by the processing loop the next time <see cref="_itemsHandled"/> moves, so that
    /// <see cref="WaitForProcessingAsync"/> can await progress rather than poll for it. Null while
    /// nobody is waiting, so the loop pays one exchange per item and allocates nothing.
    /// </summary>
    /// <remarks>
    /// A waiter installs it and only then reads <see cref="_itemsHandled"/>; the loop adds to the
    /// count and only then takes it. Either the loop's add comes before the waiter's read, and the
    /// waiter sees the new count, or it comes after the waiter installed the signal, and the loop
    /// completes it. Continuations run asynchronously so a waiter never resumes on the loop's thread.
    /// </remarks>
    private TaskCompletionSource<bool>? _handledSignal;

    /// <summary>
    /// Observers that see each assembled line before <see cref="CallbackOnSubmitAsync"/> does, and
    /// may rewrite or consume it. See <see cref="RegisterInputLineObserver"/>.
    /// </summary>
    private readonly List<Func<byte[], Encoding, ValueTask<byte[]?>>> _inputLineObservers = [];

    // Application-data filtering runs after telnet framing, before either consumer callback.
    private Func<byte, Encoding, ValueTask<bool>>? _inputByteFilter;
    private Func<ValueTask<bool>>? _finishInputByteFilterLine;
    private Func<bool>? _hasPendingInputBytes;

    // A terminal-report callback completed by a synchronous machine Write is awaited after its
    // cooperative boundary. The remaining application bytes in that run wait there too.
    private readonly Queue<Func<ValueTask>> _pendingInputCallbacks = new();
    private readonly Queue<(byte[] Bytes, Encoding Encoding)> _pendingInputWrites = new();

    internal void QueueInputCallback(Func<ValueTask> callback) => _pendingInputCallbacks.Enqueue(callback);

    // Keep the closure allocation out of the synchronous per-byte path.
    private void QueueInputWriteCompletion(ValueTask write) => QueueInputCallback(() => write);

    private async ValueTask DrainPendingInputCallbacksAsync()
    {
        while (_pendingInputCallbacks.Count > 0)
        {
            var callback = _pendingInputCallbacks.Dequeue();
            try
            {
                await callback();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "An input protocol callback failed. Connection continues.");
            }
        }
    }

    private async ValueTask DrainPendingInputAsync()
    {
        await DrainPendingInputCallbacksAsync();
        while (_pendingInputWrites.Count > 0)
        {
            var pending = _pendingInputWrites.Dequeue();
            try
            {
                foreach (var b in pending.Bytes)
                {
                    await WriteToBufferAndAdvanceAsync(b, pending.Encoding);
                    await DrainPendingInputCallbacksAsync();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Match the machine's completed-action recovery: discard the rest of this text run,
                // then continue with later input rather than terminating the processing loop.
                _logger.LogError(ex, "Deferred application input could not be processed. Connection continues.");
            }
        }
    }

    internal void RegisterInputByteFilter(Func<byte, Encoding, ValueTask<bool>> filter, Func<ValueTask<bool>> finishLine, Func<bool> hasPendingBytes)
    {
        if (_inputByteFilter is not null) throw new InvalidOperationException("An input byte filter is already registered.");
        _inputByteFilter = filter;
        _finishInputByteFilterLine = finishLine;
        _hasPendingInputBytes = hasPendingBytes;
    }

    /// <summary>
    /// One item on <see cref="_byteChannel"/>: up to <see cref="MachineBatchSize"/> wire bytes in an
    /// array rented from <see cref="ArrayPool{T}.Shared"/>, which the processing loop returns once the
    /// bytes are handled. A null <see cref="Buffer"/> is <see cref="InferredPromptSentinel"/>.
    /// </summary>
    private readonly struct InputChunk(byte[]? buffer, int length)
    {
        public byte[]? Buffer { get; } = buffer;

        public int Length { get; } = length;
    }

    /// <summary>
    /// Written to <see cref="_byteChannel"/> in place of wire bytes, so
    /// <see cref="Protocols.PacketPatchProtocol"/>'s hold-time decision runs on the byte-processing
    /// loop -- the thread that owns the line buffer -- instead of its own timer thread. It carries no
    /// buffer, so it can never be mistaken for input.
    /// </summary>
    private static readonly InputChunk InferredPromptSentinel = new(null, 0);

    /// <summary>The most wire bytes one channel item holds, and so one bounded machine batch.</summary>
    internal const int MachineBatchSize = 4 * 1024;

    /// <summary>
    /// How many chunks the channel holds before a writer waits: at most 16 KiB of unprocessed input
    /// per connection, about what the 10,000 single bytes it used to hold came to.
    /// </summary>
    private const int ChannelCapacity = 4;

    /// <summary>
    /// Channel for byte processing pipeline with backpressure.
    /// </summary>
    /// <remarks>
    /// It carries chunks, not bytes. It used to carry one <c>short</c> per wire byte, which cost a
    /// channel lock on each side and often an async suspension for every byte: 94% of the time to
    /// interpret a 4 MiB burst of text went to the queue, not to the state machine.
    /// </remarks>
    private readonly Channel<InputChunk> _byteChannel;

    /// <summary>
    /// SemaphoreSlim used to serialize all writes to the output stream,
    /// preventing concurrent write conflicts on the dual-channel telnet pipe.
    /// </summary>
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Cancellation token source for graceful shutdown.
    /// </summary>
    private readonly CancellationTokenSource _processingCts = new();

    /// <summary>
    /// The one shutdown task shared by every caller of <see cref="DisposeAsync"/>.
    /// </summary>
    /// <remarks>
    /// Published before cleanup begins, so a concurrent caller joins the same work and observes the
    /// same result instead of returning while resources are still live.
    /// </remarks>
    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    /// <summary>
    /// Cancelled when the interpreter is disposed. Protocols that run their own background timers
    /// link to this so that nothing outlives the connection it belongs to.
    /// </summary>
    /// <remarks>
    /// Reads as already-cancelled once disposal has run to completion, rather than throwing: a
    /// disposed interpreter <em>is</em> a cancelled connection, and a caller asking "is this
    /// connection still alive" should get that answer rather than an exception.
    /// </remarks>
    internal CancellationToken ProcessingToken
    {
        get
        {
            try
            {
                return _processingCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return new CancellationToken(canceled: true);
            }
        }
    }

    /// <summary>
    /// Background processing task.
    /// </summary>
    private Task? _processingTask;

    /// <summary>
    /// Optional decoder sitting between the network and the state machine. Only the byte-processing
    /// loop ever calls it, so the reference just needs publishing, not locking.
    /// </summary>
    private IInboundByteTransform? _inboundTransform;

    /// <summary>
    /// Decoders that have been swapped out and are waiting to be disposed by the byte-processing
    /// loop.
    /// </summary>
    /// <remarks>
    /// Whoever swaps one out cannot dispose it: the loop may be inside
    /// <see cref="IInboundByteTransform.DecodeAsync"/>, and a decoder is typically a zlib inflater,
    /// where disposing under a thread that is reading from it is a native use-after-free rather
    /// than a tidy <see cref="ObjectDisposedException"/>. The loop disposes them itself, between
    /// bytes, which is the one place it is provably not inside one.
    /// </remarks>
    private readonly ConcurrentQueue<IInboundByteTransform> _retiredInboundTransforms = new();

    /// <summary>
    /// Set when something is waiting in <see cref="_retiredInboundTransforms"/>. Read once per
    /// received byte, so it is a plain volatile bool rather than a queue probe: retirement happens
    /// at most a couple of times in a connection's life, and the per-byte path should not pay for
    /// it.
    /// </summary>
    private volatile bool _hasRetiredInboundTransforms;

    /// <summary>
    /// Optional encoder sitting between the library and the network. Both its use and its
    /// replacement happen under <see cref="_writeLock"/>, which is what keeps a write from being
    /// inside an encoder that is being disposed.
    /// </summary>
    private IOutboundByteTransform? _outboundTransform;

    /// <summary>
    /// The Logger
    /// </summary>
    private readonly ILogger _logger;
    private readonly IDisposable? _loggerScope;

    /// <summary>The logger this interpreter was built with, for the connection that runs it.</summary>
    internal ILogger Logger => _logger;

    public enum TelnetMode
    {
        Error = 0,
        Client = 1,
        Server = 2
    };

    public TelnetMode Mode { get; }

    /// <summary>
    /// Callback to run on a submission (linefeed)
    /// </summary>
    public required Func<byte[], Encoding, TelnetInterpreter, ValueTask>? CallbackOnSubmitAsync { get; init; }

    /// <summary>
    /// Callback to the output stream directly for negotiation.
    /// Internal use - writes go straight out, serialized by <see cref="_writeLock"/> and never queued.
    /// </summary>
    public required Func<ReadOnlyMemory<byte>, ValueTask> CallbackNegotiationAsync { get; init; }

    /// <summary>
    /// Callback per byte.
    /// </summary>
    public Func<byte, Encoding, ValueTask>? CallbackOnByteAsync { get; init; }

    /// <summary>
    /// Called when the peer sends <c>IAC AYT</c> (RFC 854, Are You There). Null, the default, answers nothing.
    /// </summary>
    /// <remarks>
    /// RFC 854 asks for "visible evidence" that the system is up. Set it through
    /// <see cref="Builders.TelnetInterpreterBuilder.OnAreYouThere"/> or
    /// <see cref="Builders.TelnetInterpreterBuilder.AnswerAreYouThere"/>.
    /// </remarks>
    public Func<TelnetInterpreter, ValueTask>? CallbackOnAreYouThereAsync { get; init; }

    /// <summary>
    /// Stops refusals going out when the peer floods negotiation. Null, the default, answers every one.
    /// See <see cref="Builders.TelnetInterpreterBuilder.WithNegotiationStormGuard"/>.
    /// </summary>
    internal Helpers.NegotiationStormGuard? StormGuard { get; init; }

    /// <summary>
    /// True inside the handling of a negotiation command that arrived past the storm threshold, so that
    /// <see cref="WriteToNetworkAsync"/> drops the answer that handling produces and nothing else. Async-local
    /// because the application may write on another flow while the command is being handled.
    /// </summary>
    private readonly AsyncLocal<bool> _answeringInStorm = new();

    /// <summary>
    /// How many negotiation answers the storm guard has held back. Always 0 without
    /// <see cref="Builders.TelnetInterpreterBuilder.WithNegotiationStormGuard"/>.
    /// </summary>
    public long SuppressedNegotiationAnswers => StormGuard?.Suppressed ?? 0;

    // Separate from the legacy post-filter callback, which the ECHO plugin owns.
    private Func<byte, Encoding, ValueTask>? InputByteObserver { get; set; }
    private Action? _inputByteObserverBoundary;

    // Only built-in in-band protocols register here, during setup. This is not a public plugin API.
    internal void RegisterInputByteObserver(Func<byte, Encoding, ValueTask> observer, Action onBoundary)
    {
        if (observer is null) throw new ArgumentNullException(nameof(observer));
        if (onBoundary is null) throw new ArgumentNullException(nameof(onBoundary));
        if (InputByteObserver is not null) throw new InvalidOperationException("An input byte observer is already registered.");
        InputByteObserver = observer;
        _inputByteObserverBoundary = onBoundary;
    }

    internal ValueTask ObserveInputByteAsync(byte b, Encoding? encoding = null)
    {
        if (InputByteObserver is not { } observer) return default;
        try
        {
            var observed = observer(b, encoding ?? CurrentEncoding);
            if (!observed.IsCompleted) return AwaitObserverAsync(observed);
            observed.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "An application-byte observer failed. Input continues unchanged.");
        }
        return default;
    }

    private async ValueTask AwaitObserverAsync(ValueTask observed)
    {
        try { await observed; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "An application-byte observer failed. Input continues unchanged.");
        }
    }

    /// <summary>
    /// Constructor, sets up for standard Telnet protocol with NAWS and Character Set support.
    /// </summary>
    /// <remarks>
    /// After calling this constructor, one should subscribe to the Triggers, register a Stream, and then run Process()
    /// </remarks>
    /// <param name="mode">Server or Client mode</param>
    /// <param name="logger">A Serilog Logger. If null, we will use the default one with a Context of the Telnet Interpreter.</param>
    public TelnetInterpreter(TelnetMode mode, ILogger logger)
    {
        Mode = mode;
        _logger = logger;
        _loggerScope = logger.BeginScope(new Dictionary<string, object> { { "TelnetMode", mode } });

        _initialCall = [];

        _byteChannel = Channel.CreateBounded<InputChunk>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,  // Backpressure: block producer if full
            SingleReader = true,   // Optimization: only one consumer
            SingleWriter = false   // Multiple threads may write
        });
    }

    /// <summary>
    /// Validates the configuration, then sets up the initial calls for negotiation.
    /// </summary>
    /// <returns>The Telnet Interpreter</returns>
    public async ValueTask<TelnetInterpreter> BuildAsync()
    {
        var validatedInterpreter = Validate();

        // Start background processing task
        _processingTask = Task.Run(() => ProcessBytesAsync(_processingCts.Token));

        // Start the idle keep-alive loop, if one was configured.
        StartKeepAlive();

        await RunInitialNegotiationAsync();

        return validatedInterpreter;
    }

    /// <summary>
    /// Registers an observer that sees each assembled line of ordinary input before
    /// <see cref="CallbackOnSubmitAsync"/> does, and may rewrite or consume it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This exists for protocols that are carried as text rather than as negotiation — the plaintext
    /// MSSP exchange and MCP — where the protocol's own lines must not be handed to the host
    /// application as if a user had typed them. Observers run in registration order, each one seeing
    /// what the one before it returned, and the first to answer <see langword="null"/> stops the line
    /// there.
    /// </para>
    /// <para>
    /// <b>Rewriting is why this returns a line rather than a flag.</b> Consuming covers a protocol
    /// whose lines are wholly its own, which is all plaintext MSSP ever needs. MCP's quoting rule is
    /// not that shape: a line the peer sent as <c>#$"foo</c> must reach the application as
    /// <c>foo</c> — neither delivered as it arrived nor dropped. An observer that could only answer
    /// yes or no would have to consume the line and re-inject it, which reorders it against anything
    /// already queued behind it.
    /// </para>
    /// </remarks>
    /// <param name="observer">Receives the line's bytes and the encoding it arrived in; returns the
    /// line to carry on with — the same bytes, or different ones — or <see langword="null"/> if the
    /// line belongs to it and must not be delivered.</param>
    internal void RegisterInputLineObserver(Func<byte[], Encoding, ValueTask<byte[]?>> observer)
    {
        if (observer == null) throw new ArgumentNullException(nameof(observer));

        _inputLineObservers.Add(observer);
    }

    /// <summary>
    /// Write the character into a buffer.
    /// </summary>
    /// <param name="b">A useful byte for the Client/Server</param>
    private ValueTask WriteToBufferAndAdvanceAsync(byte b, Encoding? inputEncoding = null)
    {
        var encoding = inputEncoding ?? CurrentEncoding;
        // The machine observes CR when it arrives, even if normalization later drops it. A CR
        // written here is a preserved pending CR, so observing it again would duplicate input.
        if (b != 13 && InputByteObserver is not null)
        {
            var observed = ObserveInputByteAsync(b, encoding);
            if (!observed.IsCompleted) return AwaitObserverAndWriteAsync(observed, b, encoding);
            observed.GetAwaiter().GetResult();
        }
        return FilterAndWriteInputByteAsync(b, encoding);
    }

    private async ValueTask AwaitObserverAndWriteAsync(ValueTask observed, byte b, Encoding encoding)
    {
        await observed;
        await FilterAndWriteInputByteAsync(b, encoding);
    }

    private ValueTask FilterAndWriteInputByteAsync(byte b, Encoding encoding) => _inputByteFilter is null
        ? WriteUnfilteredInputByteAsync(b, encoding)
        : FilterAndWriteAwaitedAsync(b, encoding);

    private async ValueTask FilterAndWriteAwaitedAsync(byte b, Encoding encoding)
    {
        if (await _inputByteFilter!(b, encoding)) return;
        await WriteUnfilteredInputByteAsync(b, encoding);
    }

    /// <summary>Releases ordinary bytes retained by the application-data filter, in their original order.</summary>
    internal ValueTask WriteUnfilteredInputByteAsync(byte b, Encoding encoding)
    {
        if (WriteToBufferAndAdvance(b, encoding) && CallbackOnByteAsync is { } callback)
            return callback(b, encoding);
        return default;
    }

    /// <summary>
    /// <see cref="WriteToBufferAndAdvance"/> for a whole run of text at once, for when nothing needs to
    /// see the bytes one at a time: no input filter, no byte observer, no per-byte callback.
    /// </summary>
    /// <remarks>
    /// The same ceiling as the byte-at-a-time writer: what fits below <see cref="MaxBufferSize"/> is
    /// stored and the rest only marks the line as overflowed. It reaches the same state as calling
    /// <see cref="WriteToBufferAndAdvance"/> once per byte, with one copy instead of a call, a bounds
    /// check and a log-level check for every byte.
    /// </remarks>
    internal void WriteSpanToBuffer(ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty) return;

        if (_logger.IsEnabled(LogLevel.Trace))
        {
            _logger.LogTrace("Debug: Writing {Count} bytes into buffer", text.Length);
        }

        _lineEncoding ??= CurrentEncoding;

        var room = Math.Max(MaxBufferSize - _bufferPosition, 0);
        if (text.Length > room)
        {
            _bufferOverflowed = true;
            text = text.Slice(0, room);
        }

        // Terminates: text is no longer than MaxBufferSize - _bufferPosition, and growth stops at MaxBufferSize.
        while (_bufferCapacity - _bufferPosition < text.Length)
        {
            GrowLineBuffer();
        }

        text.CopyTo(_buffer.AsSpan(_bufferPosition));
        _bufferPosition += text.Length;
    }

    /// <summary>
    /// The synchronous line-buffer writer, separated from filtering and the optional
    /// per-byte callback. Split out for the generated
    /// machine's <c>Write</c>, which is itself synchronous — text is the hot path, and stays allocation-free.
    /// </summary>
    /// <returns>True when the byte was stored, so the caller knows whether to run its per-byte callback.</returns>
    /// <remarks>
    /// This used to discard a carriage return here, on the grounds that it "is not part of the line".
    /// That duplicated a policy the state machine already owns — <c>AfterCarriageReturn</c> and
    /// <see cref="Models.CarriageReturnMode"/> decide what a carriage return means — and the
    /// duplicate silently won: under <see cref="Models.CarriageReturnMode.Preserve"/> the machine
    /// wrote the carriage return the consumer asked for and this method dropped it again. The machine
    /// is now the only place that decides, and under the default mode it never writes one, so nothing
    /// reaches here that did not before.
    /// </remarks>
    private bool WriteToBufferAndAdvance(byte b, Encoding? encoding = null)
    {
        if (_logger.IsEnabled(LogLevel.Trace))
        {
            _logger.LogTrace("Debug: Writing into buffer: {Byte}", b);
        }

        // The first byte of a line pins the encoding the whole line is delivered with. See _lineEncoding.
        _lineEncoding ??= encoding ?? CurrentEncoding;

        if (_bufferPosition >= MaxBufferSize)
        {
            // Past the ceiling: stop storing, but keep consuming the line so that the connection
            // stays in sync and the next newline still ends it. Writing anyway indexed past the end
            // of the array, which threw out of the state machine and killed byte processing for the
            // rest of the connection.
            _bufferOverflowed = true;
        }
        else
        {
            // One comparison on the hot path: capacity starts at zero, so this covers the first byte
            // of the connection and a full buffer with the same test, and the growth itself is out of
            // line because it happens at most log2(MaxBufferSize / 1 KiB) times per line.
            if (_bufferPosition == _bufferCapacity)
            {
                GrowLineBuffer();
            }

            _buffer![_bufferPosition] = b;
            _bufferPosition++;
        }

        return true;
    }

    /// <summary>
    /// Doubles the line buffer, never past <see cref="MaxBufferSize"/>.
    /// </summary>
    /// <remarks>
    /// Only ever called when the buffer is exactly full and the ceiling has not been reached, so the
    /// new capacity is always strictly larger than the old one and the ceiling still decides where
    /// storing stops. Nothing here changes what an over-long line does: that is decided before this
    /// is reached.
    /// </remarks>
    private void GrowLineBuffer()
    {
        var capacity = _bufferCapacity == 0
            ? Math.Min(InitialBufferCapacity, MaxBufferSize)
            : (int)Math.Min((long)_bufferCapacity * 2, MaxBufferSize);

        Array.Resize(ref _buffer, capacity);
        _bufferCapacity = capacity;
    }

    /// <summary>
    /// Releases the line buffer if one large line grew it past <see cref="RetainedBufferCapacity"/>.
    /// </summary>
    private void ReleaseLineBufferIfLarge()
    {
        if (_bufferCapacity <= RetainedBufferCapacity) return;

        _buffer = null;
        _bufferCapacity = 0;
    }

    /// <summary>
    /// Write it to output - this should become an Event.
    /// </summary>
    private async ValueTask WriteToOutput()
    {
        // CR NUL is also a line boundary in EndOfLine mode, without a raw LF to observe.
        // Notify before a line filter or overflow handling can consume the submission.
        _inputByteObserverBoundary?.Invoke();

        // Reset filter line state on every submission, even if this line is dropped or consumed.
        var consumeEmptyLine = _finishInputByteFilterLine is not null && await _finishInputByteFilterLine();

        if (_bufferOverflowed)
        {
            _logger.LogError(
                "A line of input exceeded the maximum buffer size of {MaxBufferSize} bytes and was dropped. Raise TelnetInterpreter.MaxBufferSize if this is legitimate traffic.",
                MaxBufferSize);

            _bufferOverflowed = false;
            _bufferPosition = 0;
            _lineEncoding = null;
            ReleaseLineBufferIfLarge();
            return;
        }

        // A NEWLINE reaches here only from State.Act, which only a NEWLINE trigger enters — so every
        // call is a genuine line submission, including one with nothing buffered since the last: the
        // second CRLF of a "paragraph break" double newline is exactly that; MUD/MUSH output leans on
        // it for blank lines. Skipping the callback here silently drops those lines before any caller
        // ever sees them. _buffer stays null until something is written to it, so the empty case can't
        // reuse it.
        var cp = _bufferPosition == 0 ? [] : _buffer!.AsSpan()[.._bufferPosition].ToArray();
        _bufferPosition = 0;

        // An empty line holds no bytes to have been written in any particular encoding, so it takes
        // the current one; anything else is delivered in the encoding it arrived in.
        var lineEncoding = _lineEncoding ?? CurrentEncoding;
        _lineEncoding = null;
        ReleaseLineBufferIfLarge();

        if (consumeEmptyLine && cp.Length == 0) return;

        foreach (var observer in _inputLineObservers)
        {
            var kept = await observer(cp, lineEncoding);

            if (kept is null)
            {
                return;
            }

            cp = kept;
        }

        _initialApplicationInput.TrySetResult(true);

        if (CallbackOnSubmitAsync is not null)
        {
            await CallbackOnSubmitAsync(cp, lineEncoding, this);
        }
    }

    /// <summary>
    /// Validates the object is ready to process.
    /// </summary>
    private TelnetInterpreter Validate()
    {
        if (CallbackOnSubmitAsync == null && CallbackOnByteAsync == null)
        {
            throw new ApplicationException(
                $"Writeback Functions ({CallbackOnSubmitAsync}, {CallbackOnByteAsync}) are null or have not been registered.");
        }

        if (CallbackNegotiationAsync == null)
        {
            throw new ApplicationException($"{CallbackNegotiationAsync} is null and has not been registered.");
        }

        // Also checked by TelnetInterpreterBuilder.WithMaxBufferSize; repeated here because
        // MaxBufferSize is a public init property that can be assigned without the builder.
        if (MaxBufferSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBufferSize), MaxBufferSize,
                "Maximum buffer size must be positive.");
        }

        // Also checked by TelnetInterpreterBuilder.WithKeepAlive; repeated here because
        // KeepAliveInterval is a public init property that can be assigned without the builder.
        if (KeepAliveInterval is { } keepAliveInterval)
        {
            ValidateKeepAliveInterval(keepAliveInterval, nameof(KeepAliveInterval));
        }

        return this;
    }

    internal void RegisterInitialWilling(Func<ValueTask> fun)
    {
        _initialCall.Add(fun);
    }

    /// <summary>
    /// Installs (or, with null, removes) the decoder every inbound byte passes through before the
    /// telnet state machine sees it. Any transform already installed is retired, and disposed by
    /// the byte-processing loop once it is out of it.
    /// </summary>
    /// <remarks>
    /// It takes effect from the next byte read off the channel. A plugin installing one from a
    /// state machine handler is running on the byte-processing loop itself, so "the next byte" is
    /// the next byte after the one being processed — which is what a protocol that starts decoding
    /// immediately after a marker needs.
    /// <para>
    /// Safe to call from any thread, which matters because
    /// <see cref="Plugins.ProtocolPluginManager.DisablePluginAsync{T}"/> is public and reaches here
    /// from wherever a consumer calls it. The swap itself is atomic and disposal is deferred, so a
    /// decoder is never disposed while the loop is inside it. What is <i>not</i> supported is
    /// installing the same instance twice with a retirement in between — a stateful decoder cannot
    /// be reused that way regardless.
    /// </para>
    /// </remarks>
    /// <param name="transform">The transform to install, or null to go back to raw telnet.</param>
    internal void SetInboundByteTransform(IInboundByteTransform? transform)
    {
        var previous = Interlocked.Exchange(ref _inboundTransform, transform);
        if (previous is null)
        {
            return;
        }

        _retiredInboundTransforms.Enqueue(previous);
        _hasRetiredInboundTransforms = true;
    }

    /// <summary>
    /// Disposes decoders that have been swapped out. Only ever called where the caller is provably
    /// not inside one: between bytes on the processing loop, or after it has stopped.
    /// </summary>
    private void DisposeRetiredInboundTransforms()
    {
        // Cleared before draining, so a retirement that races this drain leaves the flag set and is
        // picked up next time round rather than being stranded.
        _hasRetiredInboundTransforms = false;

        while (_retiredInboundTransforms.TryDequeue(out var retired))
        {
            retired.Dispose();
        }
    }

    /// <summary>
    /// Installs (or, with null, removes) the encoder every outbound write passes through on its way
    /// to the network, optionally writing one last thing in the clear first. Any transform already
    /// installed is disposed once no write is inside it.
    /// </summary>
    /// <remarks>
    /// Both halves matter and both need <see cref="_writeLock"/>:
    /// <list type="bullet">
    /// <item>A write captures the encoder and uses it under that lock, so swapping without it can
    /// dispose an encoder a write is currently inside.</item>
    /// <item><paramref name="sendFirst"/> exists because a protocol that announces its switch-over
    /// with a marker needs the marker and the switch to be one step. Sending the marker and then
    /// installing as two operations lets another thread's write land in between, going out in the
    /// clear after the peer has already started decoding it as compressed.</item>
    /// </list>
    /// Callers are state machine handlers on the byte-processing loop, which never holds the write
    /// lock across a call back into the state machine, so this cannot deadlock against them.
    /// </remarks>
    /// <param name="transform">The transform to install, or null to go back to raw telnet.</param>
    /// <param name="sendFirst">A final write to make in the clear, before the transform takes over.</param>
    /// <param name="cancellationToken">Token to cancel the wait for the write lock.</param>
    /// <param name="finishPrevious">
    /// Whether to end the stream of the transform being replaced, when it has an orderly end
    /// (<see cref="IFinishableOutboundTransform"/>), and send that end before the new transform takes
    /// over. Only right when this side chose to stop: a peer that already stopped decoding would read
    /// the ending as text.
    /// </param>
    /// <param name="pauseAfterSendFirst">
    /// How long to hold every other write back once <paramref name="sendFirst"/> has gone out, so the
    /// peer reads it on its own before anything the new transform produces arrives. Cancelling
    /// <paramref name="cancellationToken"/> ends the pause early.
    /// </param>
    /// <param name="installed">
    /// Called under the write lock once <paramref name="transform"/> is in place, before any pause, so
    /// a caller's own record of it is right for anyone who waits on the lock.
    /// </param>
    internal async ValueTask SetOutboundByteTransformAsync(
        IOutboundByteTransform? transform,
        ReadOnlyMemory<byte> sendFirst = default,
        CancellationToken cancellationToken = default,
        bool finishPrevious = false,
        TimeSpan pauseAfterSendFirst = default,
        Action? installed = null)
    {
        IOutboundByteTransform? previous = null;
        var wrote = false;
        var acquired = false;

        try
        {
            await _writeLock.WaitAsync(cancellationToken);
            acquired = true;

            if (!sendFirst.IsEmpty && CallbackNegotiationAsync is not null)
            {
                var current = _outboundTransform;
                await CallbackNegotiationAsync(current is null ? sendFirst : current.Encode(sendFirst));
                wrote = true;
            }

            var ending = finishPrevious && _outboundTransform is IFinishableOutboundTransform finishing
                ? finishing.Finish()
                : ReadOnlyMemory<byte>.Empty;

            // Swapped before the ending is written: the finished encoder cannot encode again, so it
            // must not stay installed if that write fails.
            previous = _outboundTransform;
            _outboundTransform = transform;
            installed?.Invoke();

            if (!ending.IsEmpty && CallbackNegotiationAsync is not null)
            {
                await CallbackNegotiationAsync(ending);
                wrote = true;
            }

            // Still holding the write lock, so whatever is written meanwhile waits and then goes out
            // through the new transform.
            // A cancelled pause only ends the pause: the transform is installed and stays so.
            if (wrote && pauseAfterSendFirst > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(pauseAfterSendFirst, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                }
            }
        }
        catch (Exception installationFailure)
        {
            try
            {
                if (!ReferenceEquals(_outboundTransform, transform))
                {
                    transform?.Dispose();
                }

                // Set only once the swap happened, so nothing can reach it any more; the success
                // path below that would release it never runs.
                previous?.Dispose();
            }
            catch (Exception disposalFailure)
            {
                throw new AggregateException(
                    "Installing the outbound transform failed, and releasing it also failed.",
                    installationFailure, disposalFailure);
            }

            ExceptionDispatchInfo.Capture(installationFailure).Throw();
            throw;
        }
        finally
        {
            if (acquired)
            {
                _writeLock.Release();
            }

            if (wrote)
            {
                MarkNetworkWrite();
            }
        }

        // Safe now: no write can reach it again, and any write that was inside it has left.
        previous?.Dispose();
    }

    /// <summary>
    /// Writes data to the output stream in a thread-safe manner using an internal write lock.
    /// All outgoing telnet data (negotiation, user data, prompts) should go through this method
    /// to prevent concurrent write conflicts on the dual-channel telnet pipe.
    /// </summary>
    /// <remarks>
    /// The bytes go out as given, apart from the active outbound transform (MCCP compression, for
    /// one). Nothing escapes IAC bytes in them and nothing appends a line terminator or prompt
    /// marker; <see cref="SendAsync"/> and <see cref="SendPromptAsync"/> do both for ordinary text.
    /// </remarks>
    /// <param name="data">The bytes to send.</param>
    /// <param name="cancellationToken">Token to cancel the wait for the write lock.</param>
    /// <returns>A ValueTask representing the asynchronous operation.</returns>
    public async ValueTask WriteToNetworkAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (CallbackNegotiationAsync is null) return;

        if (_answeringInStorm.Value && Helpers.NegotiationStormGuard.IsNegotiationAnswer(data.Span))
        {
            StormGuard!.NoteSuppressed();
            return;
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            // Encoding happens under the write lock so a stateful encoder (a zlib deflater, say)
            // sees writes in the same order the network will, and so it cannot be swapped out and
            // disposed while this write is inside it.
            var transform = _outboundTransform;
            await CallbackNegotiationAsync(transform is null ? data : transform.Encode(data));

            // Only once it went out: an offer whose write failed was never made.
            NoteOffers(data.Span);
            if (_statusLedger is not null) await _statusLedger.NoteSentAsync(data);
        }
        finally
        {
            _writeLock.Release();
            // Restart the keep-alive idle window. This is an interlocked store of a timestamp,
            // not a call into the keep-alive loop, so it cannot re-enter or deadlock the lock we
            // just released. See TelnetKeepAliveInterpreter.
            MarkNetworkWrite();
        }
    }

    /// <summary>
    /// Interprets the next byte in an asynchronous way.
    /// Non-blocking - submits byte to processing channel and returns immediately.
    /// </summary>
    /// <param name="bt">An integer representation of a byte.</param>
    /// <returns>ValueTask</returns>
    public async ValueTask InterpretAsync(byte bt)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1);
        buffer[0] = bt;
        await QueueAsync(new InputChunk(buffer, 1));
    }

    /// <summary>
    /// Interprets the next byte in an asynchronous way.
    /// Non-blocking - submits bytes to processing channel and returns immediately.
    /// </summary>
    /// <param name="byteArray">An integer representation of a byte.</param>
    /// <returns>ValueTask</returns>
    public async ValueTask InterpretByteArrayAsync(ReadOnlyMemory<byte> byteArray)
    {
        // Copied, because the caller's memory is only promised for the duration of this call: a pipe
        // read loop advances past it as soon as this returns, long before the processing loop runs.
        for (var offset = 0; offset < byteArray.Length; offset += MachineBatchSize)
        {
            var length = Math.Min(MachineBatchSize, byteArray.Length - offset);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            byteArray.Span.Slice(offset, length).CopyTo(buffer);
            await QueueAsync(new InputChunk(buffer, length));
        }
    }

    /// <summary>
    /// Puts one item on the channel, counting it as pending before it can be seen.
    /// </summary>
    /// <remarks>
    /// <b>Counted before it is published, which is defensive rather than load-bearing.</b> Publishing
    /// first leaves a window in which the reader can have taken an item that <see cref="_itemsQueued"/>
    /// does not yet know about, so a concurrent <see cref="WaitForProcessingAsync"/> would compute a
    /// target excluding it. That is not strictly a contract violation -- the barrier promises to cover
    /// what was fed in <em>before</em> the call, and a write still in flight on another thread was not
    /// -- but the window is invisible to a caller and the library enqueues on its own account too
    /// (<see cref="TryEnqueueInferredPrompt"/>, from a timer). Counting first can only overshoot, and
    /// an overshoot merely makes the barrier wait a moment longer than it had to; counting second can
    /// undershoot. The count is put back if the write never lands, so a closed channel does not leave
    /// phantom pending work the barrier can never see completed.
    /// </remarks>
    private async ValueTask QueueAsync(InputChunk chunk)
    {
        Interlocked.Increment(ref _itemsQueued);

        try
        {
            await _byteChannel.Writer.WriteAsync(chunk);
        }
        catch
        {
            Interlocked.Decrement(ref _itemsQueued);
            throw;
        }
    }

    /// <summary>
    /// Waits until everything fed in before this call has been <em>handled</em> -- run through the
    /// state machine and out through the consumer's callbacks -- rather than merely taken off the
    /// queue.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The distinction is what this method is for.</b> Bytes are dequeued one at a time and then
    /// handled, so watching <c>Reader.Count</c> returns while the last byte -- the one that completes
    /// a subnegotiation, or submits a line -- is still inside its handler. That is what this used to
    /// do, with a fixed delay afterwards to cover the gap: a wait that is long enough on an idle
    /// machine and not on a loaded one, which is the shape of a CI flake rather than a barrier.
    /// </para>
    /// <para>
    /// The counters are per channel item, which is the unit that gets queued. One wire byte through
    /// an inbound transform can decode to none or to many, and all of that is the handling of the one
    /// item, so a caller waiting on compressed input waits for the decoded bytes too.
    /// </para>
    /// <para>
    /// <b>It awaits a signal, never a timer.</b> It used to poll with <c>Task.Delay(1)</c>, which is one
    /// timer tick a check (about 4 ms on Linux, 15.6 ms on Windows), and the builder's
    /// <c>OnInputProcessed</c> read loop calls it after every read. See <see cref="_handledSignal"/>.
    /// </para>
    /// </remarks>
    /// <param name="maxWaitMs">How long to wait before giving up and returning anyway (default:
    /// 1000ms). A ceiling on a handler that never finishes, not the mechanism.</param>
    /// <param name="additionalDelayMs">A further fixed delay once the wait is satisfied (default:
    /// 100ms), for work a consumer starts that is not itself the handling of an input byte -- a timer
    /// a plugin arms, say. Nothing that runs inside byte handling needs it any more; pass 0 to skip
    /// it.</param>
    public async ValueTask WaitForProcessingAsync(int maxWaitMs = 1000, int additionalDelayMs = 100)
    {
        // Snapshotted before the loop: this waits for what the caller had already fed in, not for a
        // peer that keeps sending. Otherwise a busy connection would hold the caller here until the
        // ceiling, which reads as a hang rather than as a barrier.
        var target = Interlocked.Read(ref _itemsQueued);

        if (Interlocked.Read(ref _itemsHandled) < target)
        {
            using var ceiling = new CancellationTokenSource(maxWaitMs);
            var timedOut = Task.Delay(Timeout.Infinite, ceiling.Token);

            while (true)
            {
                var signal = Volatile.Read(ref _handledSignal);
                if (signal is null)
                {
                    var fresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    signal = Interlocked.CompareExchange(ref _handledSignal, fresh, null) ?? fresh;
                }

                if (Interlocked.Read(ref _itemsHandled) >= target) break;
                if (await Task.WhenAny(signal.Task, timedOut) == timedOut) break;
            }
        }

        if (additionalDelayMs > 0)
        {
            await Task.Delay(additionalDelayMs);
        }
    }

    /// <summary>
    /// Background task that processes bytes from the channel.
    /// </summary>
    private async Task ProcessBytesAsync(CancellationToken cancellationToken)
    {
        try
        {
            int byteCount = 0;
            await foreach (var raw in _byteChannel.Reader.ReadAllAsync(cancellationToken))
            {
                // In a finally so that every way out of the body counts -- the early continues, and a
                // handler that threw. An item left uncounted would strand WaitForProcessingAsync on a
                // target it can never reach, turning one failed callback into a timeout on every
                // barrier for the rest of the connection.
                var handledItems = 1;
                try
                {
                    if (raw.Buffer is null)
                    {
                        // Not a wire byte -- see TakePartialLineAsPrompt and TryEnqueueInferredPrompt.
                        // The handler is checked first: null means the plugin does not want this honoured
                        // (disabled, disposed, or already latched off), so the buffer is left untouched
                        // rather than drained for a report nobody receives. HasSeenMarkedPrompt is read
                        // here rather than left to TakePartialLineAsPrompt because it must gate the call
                        // itself: a sentinel stale because a marker already won the race and drained the
                        // buffer must not touch it again.
                        var onInferredPrompt = _onInferredPrompt;
                        if (onInferredPrompt is not null && !HasSeenMarkedPrompt && TakePartialLineAsPrompt(marked: false))
                        {
                            try
                            {
                                await onInferredPrompt();
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                // Mirrors FireGeneratedByteAsync's own catch: a consumer's callback
                                // throwing must not take down byte processing for the rest of the connection.
                                _logger.LogError(ex,
                                    "The inferred-prompt callback threw. Connection continues.");
                            }
                        }

                        continue;
                    }

                    if (_hasRetiredInboundTransforms)
                    {
                        DisposeRetiredInboundTransforms();
                    }

                    var buffer = raw.Buffer;
                    var length = raw.Length;

                    // Small chunks already waiting behind this one join it, up to one batch. A caller
                    // feeding one byte per InterpretAsync call otherwise pays a whole batch's setup for
                    // every byte, which the per-byte channel this replaced avoided the same way.
                    if (length < MachineBatchSize
                        && _byteChannel.Reader.TryPeek(out var next)
                        && next.Buffer is not null
                        && length + next.Length <= MachineBatchSize)
                    {
                        var joined = ArrayPool<byte>.Shared.Rent(MachineBatchSize);
                        buffer.AsSpan(0, length).CopyTo(joined);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = joined;

                        while (_byteChannel.Reader.TryPeek(out next)
                               && next.Buffer is not null
                               && length + next.Length <= MachineBatchSize
                               && _byteChannel.Reader.TryRead(out next))
                        {
                            next.Buffer!.AsSpan(0, next.Length).CopyTo(buffer.AsSpan(length));
                            length += next.Length;
                            handledItems++;
                            ArrayPool<byte>.Shared.Return(next.Buffer!);
                        }
                    }

                    // Every chunk takes the batch path, with or without a decoder: it already switches
                    // decoders at the exact byte a marker installs one, and feeds a decoder one byte at a time.
                    try
                    {
                        byteCount += await ProcessRawBatchAsync(buffer.AsMemory(0, length));
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                finally
                {
                    Interlocked.Add(ref _itemsHandled, handledItems);
                    Interlocked.Exchange(ref _handledSignal, null)?.TrySetResult(true);
                }
            }
            _logger.LogDebug("Byte processing completed. Total bytes processed: {ByteCount}", byteCount);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown
            _logger.LogDebug("Byte processing cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in byte processing pipeline at byte position");
        }
    }

    /// <summary>Processes a bounded batch, switching to a newly installed decoder at the exact machine boundary.</summary>
    private async ValueTask<int> ProcessRawBatchAsync(ReadOnlyMemory<byte> raw)
    {
        // A machine run can suspend in its completed action. Disarm any timer left from the preceding
        // idle period before entering that action, just as the former byte-at-a-time loop did after
        // the first byte of a queued burst.
        if (raw.Length > 1 || _byteChannel.Reader.Count > 0)
        {
            await NotifyByteProcessedAsync(idle: false);
        }

        var telnetBytes = 0;
        var offset = 0;
        IInboundChunkTransform? draining = null;
        while (offset < raw.Length || draining is not null)
        {
            var transform = _inboundTransform;
            if (draining is not null && !ReferenceEquals(transform, draining))
            {
                // Swapped out while it still had output to give: it is retired, and nothing it held
                // is telnet any more.
                draining = null;
                continue;
            }

            if (transform is null)
            {
                var consumed = await _generatedMachine!.FireUntilBoundaryAsync(raw.Slice(offset));
                if (consumed <= 0)
                {
                    throw new InvalidOperationException("The generated machine returned a batch boundary without consuming input.");
                }

                offset += consumed;
                await DrainPendingInputAsync();
                telnetBytes += consumed;
                // Skipped outright when nothing listens: each notification reads the channel's count,
                // which takes the channel's lock, and this runs once per consumed byte.
                for (var i = 0; _onByteProcessed is not null && i < consumed; i++)
                {
                    await NotifyByteProcessedAsync();
                }

                continue;
            }

            // A transform is installed (MCCP, in practice), so these wire bytes are not telnet bytes.
            // Only what comes back out of it is, and a few wire bytes can decode to none or to many.
            if (transform is IInboundChunkTransform chunked)
            {
                // The decoder bounds its own output per call, so a whole chunk goes in at once and the
                // memory a peer can make it hold stays flat. See MCCPInflateTransform.
                var result = await chunked.DecodeChunkAsync(raw.Slice(offset));
                offset += result.Consumed;
                draining = result.HasMoreOutput ? chunked : null;

                if (result.Decoded.IsEmpty)
                {
                    // An empty answer to an empty call is just the end of a drain. One to a call with input
                    // left would loop here for ever.
                    if (result.Consumed == 0 && !result.HasMoreOutput && offset < raw.Length
                        && ReferenceEquals(_inboundTransform, transform))
                    {
                        throw new InvalidOperationException("The inbound transform neither consumed input nor produced output.");
                    }

                    await NotifyByteProcessedAsync();
                    continue;
                }

                telnetBytes += result.Decoded.Length;
                await FireGeneratedBytesAsync(result.Decoded);
                for (var i = 0; _onByteProcessed is not null && i < result.Decoded.Length; i++)
                {
                    await NotifyByteProcessedAsync();
                }

                continue;
            }

            // A transform with only the one-byte interface. One byte per call is what bounds its output:
            // DEFLATE, say, expands at most 1032:1 from a single input byte, where a batch would let the
            // peer choose the ceiling.
            var decoded = await transform.DecodeAsync(raw.Span[offset++]);
            if (decoded.Length == 0)
            {
                await NotifyByteProcessedAsync();
                continue;
            }

            telnetBytes += decoded.Length;
            await FireGeneratedBytesAsync(decoded);
            for (var i = 0; _onByteProcessed is not null && i < decoded.Length; i++)
            {
                await NotifyByteProcessedAsync();
            }
        }

        return telnetBytes;
    }


    /// <summary>
    /// Tells a registered handler that one more byte has been processed, and whether the channel is
    /// empty right now.
    /// </summary>
    /// <remarks>
    /// Called after every byte, not only at idle points: a timer armed before a sustained burst must
    /// still be told the burst is happening, or its hold time can elapse mid-burst with nothing
    /// having disarmed it. See <see cref="Protocols.PacketPatchProtocol.OnByteProcessedAsync"/>.
    /// <para>
    /// "Idle" is the channel being empty at this exact instant, which can be true mid-read (see
    /// <see cref="InterpretByteArrayAsync"/>, which writes a long read as several chunks). Harmless: the
    /// handler arms only from the buffer's state at that instant, so a premature idle flag is
    /// corrected by the very next byte if there was truly more to come.
    /// </para>
    /// </remarks>
    private ValueTask NotifyByteProcessedAsync()
        => _onByteProcessed is null ? default : NotifyByteProcessedAsync(_byteChannel.Reader.Count == 0);

    private async ValueTask NotifyByteProcessedAsync(bool idle)
    {
        var handler = _onByteProcessed;
        if (handler is not null)
        {
            await handler(idle);
        }
    }

    /// <summary>
    /// Enqueues <see cref="InferredPromptSentinel"/> for the byte-processing loop to act on. The only
    /// caller is <see cref="Protocols.PacketPatchProtocol"/>'s timer callback, which must not touch
    /// the line buffer itself -- see <see cref="TakePartialLineAsPrompt"/>'s remarks.
    /// </summary>
    /// <remarks>
    /// A non-blocking <c>TryWrite</c>: the timer callback is synchronous and must return quickly, and
    /// a full or closed channel simply leaves the fragment unreported as a prompt.
    /// </remarks>
    /// <returns>False if the sentinel could not be enqueued (the channel is full or closed).</returns>
    internal bool TryEnqueueInferredPrompt()
    {
        // Counted before it is published, for the reason in QueueAsync, and put back if the write is
        // refused.
        Interlocked.Increment(ref _itemsQueued);

        if (_byteChannel.Writer.TryWrite(InferredPromptSentinel)) return true;

        Interlocked.Decrement(ref _itemsQueued);
        return false;
    }

    /// <summary>
    /// Graceful shutdown of the interpreter.
    /// </summary>
    /// <remarks>
    /// Calling this more than once is harmless, as <see cref="IAsyncDisposable"/> requires, and it
    /// does happen: a container that owns the interpreter disposes it whether or not the consumer
    /// already did, and a consumer inside an <c>await using</c> may reasonably close the connection
    /// early by hand. Without the guard the second call did not merely repeat the work, it threw —
    /// <see cref="System.Threading.Channels.ChannelWriter{T}.Complete"/> on an already-completed
    /// channel, and then cancellation on an already-disposed
    /// <see cref="CancellationTokenSource"/>. The first caller starts the shutdown; anyone arriving
    /// later joins the same task and observes the same result.
    /// All owned resources are given an opportunity to dispose when one cleanup step fails. A
    /// single failure is rethrown unchanged; multiple failures are reported together in an
    /// <see cref="AggregateException"/> after cleanup finishes.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            if (_disposeTask is not null)
            {
                return new ValueTask(_disposeTask);
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _ = DisposeAndSignalAsync(completion);
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeAndSignalAsync(TaskCompletionSource<bool> completion)
    {
        try
        {
            await DisposeCoreAsync();
            completion.SetResult(true);
        }
        catch (Exception ex)
        {
            completion.SetException(ex);
        }
    }

    private async Task DisposeCoreAsync()
    {
        _initialConnectionClosed.TrySetResult(true);
        List<Exception>? failures = null;
        _byteChannel.Writer.TryComplete();  // Signal no more data

#if NET6_0_OR_GREATER
        try
        {
            await _processingCts.CancelAsync();  // Cancel processing
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }
#else
        try
        {
            _processingCts.Cancel();
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }
#endif

        // Let the keep-alive loop observe the cancellation and finish any write it already started,
        // BEFORE the write lock and the token source it uses are disposed.
        try
        {
            await StopKeepAliveAsync();
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }

        if (_processingTask != null)
        {
            try
            {
                await _processingTask;  // Wait for processing to finish
            }
            catch (OperationCanceledException)
            {
                // Expected
            }
            catch (Exception ex)
            {
                (failures ??= []).Add(ex);
            }
        }

        // Plugins own unmanaged-ish state (MCCP's zlib streams, for one) and were never disposed.
        if (PluginManager is not null)
        {
            try
            {
                await PluginManager.DisposeAllAsync();
            }
            catch (Exception ex)
            {
                (failures ??= []).Add(ex);
            }
        }

        // The processing loop has stopped, so nothing can be inside a decoder any more, and
        // whatever it never got round to retiring is disposed here instead.
        SetInboundByteTransform(null);
        _hasRetiredInboundTransforms = false;
        while (_retiredInboundTransforms.TryDequeue(out var retired))
        {
            try
            {
                retired.Dispose();
            }
            catch (Exception ex)
            {
                (failures ??= []).Add(ex);
            }
        }

        try
        {
            await SetOutboundByteTransformAsync(null);
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }

        try
        {
            _processingCts.Dispose();
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }

        try
        {
            _writeLock.Dispose();
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }

        try
        {
            _loggerScope?.Dispose();
        }
        catch (Exception ex)
        {
            (failures ??= []).Add(ex);
        }

        if (failures is [var failure])
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        if (failures is { Count: > 1 })
        {
            throw new AggregateException("Multiple failures occurred while disposing the interpreter.", failures);
        }
    }
}

