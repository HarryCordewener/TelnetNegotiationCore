using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TelnetNegotiationCore.Protocols;

namespace TelnetNegotiationCore.Builders;

/// <summary>
/// Extension methods for fluent plugin configuration.
/// </summary>
public static class PluginConfigurationExtensions
{
    /// <summary>
    /// Opts a client into answering cell-size queries with measured physical pixels.
    /// See <see cref="TerminalQueryProtocol.WithCellSizeProvider"/>.
    /// </summary>
    public static PluginConfigurationContext<TerminalQueryProtocol> WithCellSizeProvider(
        this PluginConfigurationContext<TerminalQueryProtocol> context,
        Func<Models.TerminalCellSize?> provider)
    {
        context.Plugin.WithCellSizeProvider(provider);
        return context;
    }

    /// <summary>
    /// Says who this application is from inside a plugin configuration chain.
    /// See <see cref="TelnetInterpreterBuilder.WithClientIdentity(Models.ClientIdentity)"/>.
    /// </summary>
    /// <typeparam name="T">The plugin type currently being configured</typeparam>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="identity">The identity to report</param>
    /// <returns>The builder for continued chaining</returns>
    public static TelnetInterpreterBuilder WithClientIdentity<T>(
        this PluginConfigurationContext<T> context,
        Models.ClientIdentity identity)
        where T : Plugins.ITelnetProtocolPlugin
    {
        TelnetInterpreterBuilder builder = context;
        return builder.WithClientIdentity(identity);
    }

    /// <summary>
    /// Says who this application is from inside a plugin configuration chain.
    /// See <see cref="TelnetInterpreterBuilder.WithClientIdentity(string, string)"/>.
    /// </summary>
    /// <typeparam name="T">The plugin type currently being configured</typeparam>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="name">The name of the application — not of the library it is built on</param>
    /// <param name="version">The version of the application, if it wants to report one</param>
    /// <returns>The builder for continued chaining</returns>
    public static TelnetInterpreterBuilder WithClientIdentity<T>(
        this PluginConfigurationContext<T> context,
        string name,
        string? version = null)
        where T : Plugins.ITelnetProtocolPlugin
    {
        TelnetInterpreterBuilder builder = context;
        return builder.WithClientIdentity(name, version);
    }

    /// <summary>
    /// Replaces the terminal types this client reports, in the order it reports them, in a fluent
    /// manner. See <see cref="TerminalTypeProtocol.WithTerminalTypes"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="terminalTypes">The terminal types to report, in order</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<TerminalTypeProtocol> WithTerminalTypes(
        this PluginConfigurationContext<TerminalTypeProtocol> context,
        params string[] terminalTypes)
    {
        context.Plugin.WithTerminalTypes(terminalTypes);
        return context;
    }

    /// <summary>
    /// Sets the Terminal Type callback in a fluent manner (RFC 1091 and MTTS).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle the latest terminal type snapshot</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<TerminalTypeProtocol> OnTerminalTypes(
        this PluginConfigurationContext<TerminalTypeProtocol> context,
        Func<IReadOnlyList<string>, ValueTask>? callback)
    {
        context.Plugin.OnTerminalTypes(callback);
        return context;
    }

    /// <summary>
    /// Sets the Terminal Type callback after a builder helper has registered the protocol.
    /// </summary>
    /// <param name="builder">The builder containing the Terminal Type protocol</param>
    /// <param name="callback">The callback to handle the latest terminal type snapshot</param>
    /// <returns>The builder for continued chaining</returns>
    /// <exception cref="InvalidOperationException">The Terminal Type protocol is not registered.</exception>
    public static TelnetInterpreterBuilder OnTerminalTypes(
        this TelnetInterpreterBuilder builder,
        Func<IReadOnlyList<string>, ValueTask>? callback)
    {
        var plugin = builder.GetConfiguredPlugin<TerminalTypeProtocol>()
            ?? throw new InvalidOperationException("Terminal Type protocol must be registered before configuring it");
        plugin.OnTerminalTypes(callback);
        return builder;
    }

    /// <summary>
    /// Sets the variables this client sends when a server asks for them (RFC 1572, client mode), in
    /// a fluent manner. See <see cref="NewEnvironProtocol.WithClientEnvironmentVariables"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="environmentVariables">The variables to send, in the order to send them</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<NewEnvironProtocol> WithClientEnvironmentVariables(
        this PluginConfigurationContext<NewEnvironProtocol> context,
        System.Collections.Generic.IReadOnlyDictionary<string, string>? environmentVariables)
    {
        context.Plugin.WithClientEnvironmentVariables(environmentVariables);
        return context;
    }

    /// <summary>
    /// Sets the NAWS (window size) callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle window size changes</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<NAWSProtocol> OnNAWS(
        this PluginConfigurationContext<NAWSProtocol> context,
        Func<int, int, ValueTask>? callback)
    {
        context.Plugin.OnNAWS(callback);
        return context;
    }

    /// <summary>
    /// Sets the GMCP message callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle GMCP messages</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<GMCPProtocol> OnGMCPMessage(
        this PluginConfigurationContext<GMCPProtocol> context,
        Func<(string Package, string Info), ValueTask>? callback)
    {
        context.Plugin.OnGMCPMessage(callback);
        return context;
    }

    /// <summary>
    /// Sets the maximum GMCP message size in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="maxMessageSize">The maximum message size in bytes (default 1 MiB). Messages
    /// larger than this are dropped and reported, never truncated.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<GMCPProtocol> WithMaxMessageSize(
        this PluginConfigurationContext<GMCPProtocol> context,
        int maxMessageSize)
    {
        context.Plugin.WithMaxMessageSize(maxMessageSize);
        return context;
    }

    /// <summary>
    /// Sets the callback invoked when a GMCP message is dropped for exceeding the maximum message
    /// size, in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle oversized GMCP messages</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<GMCPProtocol> OnGMCPMessageTooLarge(
        this PluginConfigurationContext<GMCPProtocol> context,
        Func<(string Package, long ReceivedBytes, int MaxMessageSize), ValueTask>? callback)
    {
        context.Plugin.OnGMCPMessageTooLarge(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback that runs when the peer agrees to, refuses or withdraws GMCP, in a fluent
    /// manner. A client sends <c>Core.Hello</c> from here.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback, given whether GMCP is now agreed</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<GMCPProtocol> OnGMCPNegotiated(
        this PluginConfigurationContext<GMCPProtocol> context,
        Func<bool, ValueTask>? callback)
    {
        context.Plugin.OnGMCPNegotiated(callback);
        return context;
    }

    /// <summary>
    /// Sets the MSDP message callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle MSDP messages</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSDPProtocol> OnMSDPMessage(
        this PluginConfigurationContext<MSDPProtocol> context,
        Func<Interpreters.TelnetInterpreter, string, ValueTask>? callback)
    {
        context.Plugin.OnMSDPMessage(callback);
        return context;
    }

    /// <summary>
    /// Sets the maximum MSDP message size in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="maxMessageSize">The maximum message size in bytes (default 1 MiB). Messages
    /// larger than this are dropped and reported, never truncated.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSDPProtocol> WithMaxMessageSize(
        this PluginConfigurationContext<MSDPProtocol> context,
        int maxMessageSize)
    {
        context.Plugin.WithMaxMessageSize(maxMessageSize);
        return context;
    }

    /// <summary>
    /// Sets the callback invoked when an MSDP message is dropped for exceeding the maximum message
    /// size, in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle oversized MSDP messages</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSDPProtocol> OnMSDPMessageTooLarge(
        this PluginConfigurationContext<MSDPProtocol> context,
        Func<(long ReceivedBytes, int MaxMessageSize), ValueTask>? callback)
    {
        context.Plugin.OnMSDPMessageTooLarge(callback);
        return context;
    }

    /// <summary>
    /// Sets the MSSP request callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle MSSP requests</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSSPProtocol> OnMSSP(
        this PluginConfigurationContext<MSSPProtocol> context,
        Func<Models.MSSPConfig, ValueTask>? callback)
    {
        context.Plugin.OnMSSP(callback);
        return context;
    }

    /// <summary>
    /// Sets the maximum MSSP report size in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="maxMessageSize">The maximum payload size in bytes (default 1 MiB), counted over
    /// the whole subnegotiation. Reports larger than this are dropped and reported, never truncated.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSSPProtocol> WithMaxMessageSize(
        this PluginConfigurationContext<MSSPProtocol> context,
        int maxMessageSize)
    {
        context.Plugin.WithMaxMessageSize(maxMessageSize);
        return context;
    }

    /// <summary>
    /// Sets the callback invoked when an MSSP report is dropped for exceeding the maximum message
    /// size, in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle oversized MSSP reports</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSSPProtocol> OnMSSPMessageTooLarge(
        this PluginConfigurationContext<MSSPProtocol> context,
        Func<(long ReceivedBytes, int MaxMessageSize), ValueTask>? callback)
    {
        context.Plugin.OnMSSPMessageTooLarge(callback);
        return context;
    }

    /// <summary>
    /// Sets how long a plaintext MSSP request waits for the end of a reply, in a fluent manner.
    /// See <see cref="MSSPPlaintextProtocol.ReplyTimeout"/>.
    /// </summary>
    /// <remarks>
    /// This is the ceiling on an unanswered request, not protocol timing: MSSP gives none for this
    /// exchange, and nothing is sent at all until <c>RequestReportAsync</c> is called.
    /// </remarks>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="timeout">How long to wait for the end of a reply (default 10 seconds)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSSPPlaintextProtocol> WithReplyTimeout(
        this PluginConfigurationContext<MSSPPlaintextProtocol> context,
        TimeSpan timeout)
    {
        context.Plugin.WithReplyTimeout(timeout);
        return context;
    }

    /// <summary>
    /// Sets the EOR prompt callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle prompts</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EORProtocol> OnPrompt(
        this PluginConfigurationContext<EORProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnPrompt(callback);
        return context;
    }

    /// <summary>
    /// Sets the Suppress Go-Ahead prompt callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle prompts</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<SuppressGoAheadProtocol> OnPrompt(
        this PluginConfigurationContext<SuppressGoAheadProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnPrompt(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback invoked when a held fragment is called a prompt.
    /// See <see cref="PacketPatchProtocol.OnPrompt"/>.
    /// </summary>
    public static PluginConfigurationContext<PacketPatchProtocol> OnPrompt(
        this PluginConfigurationContext<PacketPatchProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnPrompt(callback);
        return context;
    }

    /// <summary>
    /// Sets how long an unterminated fragment is held before it is called a prompt.
    /// See <see cref="PacketPatchProtocol.WithHoldTime"/>.
    /// </summary>
    public static PluginConfigurationContext<PacketPatchProtocol> WithHoldTime(
        this PluginConfigurationContext<PacketPatchProtocol> context,
        TimeSpan holdTime)
    {
        context.Plugin.WithHoldTime(holdTime);
        return context;
    }

    /// <summary>
    /// Sets the character set order for Charset negotiation in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="charsetOrder">The ordered list of preferred encodings</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<CharsetProtocol> WithCharsetOrder(
        this PluginConfigurationContext<CharsetProtocol> context,
        params System.Text.Encoding[] charsetOrder)
    {
        if (charsetOrder != null && charsetOrder.Length > 0)
        {
            context.Plugin.CharsetOrder = charsetOrder;
        }
        return context;
    }

    /// <summary>
    /// Enables TTABLE (Translation Table) support for the CharsetProtocol in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="enabled">Whether to enable TTABLE support</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<CharsetProtocol> WithTTableSupport(
        this PluginConfigurationContext<CharsetProtocol> context,
        bool enabled = true)
    {
        context.Plugin.EnableTTableSupport = enabled;
        return context;
    }

    /// <summary>
    /// Sets the maximum TTABLE-IS message size in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="maxTTableSize">The maximum TTABLE size in bytes (default 1 MiB). A larger table
    /// is rejected with TTABLE-REJECTED rather than parsed from a truncated buffer.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<CharsetProtocol> WithMaxTTableSize(
        this PluginConfigurationContext<CharsetProtocol> context,
        int maxTTableSize)
    {
        context.Plugin.WithMaxTTableSize(maxTTableSize);
        return context;
    }

    /// <summary>
    /// Sets the TTABLE received callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle received TTABLE data. Return true to ACK, false to NAK.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<CharsetProtocol> OnTTableReceived(
        this PluginConfigurationContext<CharsetProtocol> context,
        Func<byte[], ValueTask<bool>>? callback)
    {
        context.Plugin.OnTTableReceived(callback);
        return context;
    }

    /// <summary>
    /// Sets the TTABLE requested callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to provide TTABLE data when requested. Return null to reject.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<CharsetProtocol> OnTTableRequested(
        this PluginConfigurationContext<CharsetProtocol> context,
        Func<ValueTask<byte[]?>>? callback)
    {
        context.Plugin.OnTTableRequested(callback);
        return context;
    }

    /// <summary>
    /// Sets the MSSP configuration in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="configProvider">The function that provides the MSSP configuration</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSSPProtocol> WithMSSPConfig(
        this PluginConfigurationContext<MSSPProtocol> context,
        Func<Models.MSSPConfig> configProvider)
    {
        context.Plugin.SetMSSPConfig(configProvider);
        return context;
    }

    /// <summary>
    /// Sets the ENVIRON callback in a fluent manner (RFC 1408).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle environment variables</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EnvironProtocol> OnEnvironmentVariables(
        this PluginConfigurationContext<EnvironProtocol> context,
        Func<System.Collections.Generic.Dictionary<string, string>, ValueTask>? callback)
    {
        context.Plugin.OnEnvironmentVariables(callback);
        return context;
    }

    /// <summary>
    /// Sets the environment variables to send when requested by server (RFC 1408, client mode).
    /// Defaults to none. See <see cref="EnvironProtocol.WithClientEnvironmentVariables"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="environmentVariables">The environment variables to send</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EnvironProtocol> WithClientEnvironmentVariables(
        this PluginConfigurationContext<EnvironProtocol> context,
        System.Collections.Generic.IReadOnlyDictionary<string, string>? environmentVariables)
    {
        context.Plugin.WithClientEnvironmentVariables(environmentVariables);
        return context;
    }

    /// <summary>
    /// Sets the NEW-ENVIRON callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle environment variables (regular, user)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<NewEnvironProtocol> OnEnvironmentVariables(
        this PluginConfigurationContext<NewEnvironProtocol> context,
        Func<System.Collections.Generic.Dictionary<string, string>, System.Collections.Generic.Dictionary<string, string>, ValueTask>? callback)
    {
        context.Plugin.OnEnvironmentVariables(callback);
        return context;
    }

    /// <summary>
    /// Sets the MCCP compression state callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle compression state changes (version: 2 or 3, enabled: true/false)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MCCPProtocol> OnCompressionEnabled(
        this PluginConfigurationContext<MCCPProtocol> context,
        Func<int, bool, ValueTask>? callback)
    {
        context.Plugin.OnCompressionEnabled(callback);
        return context;
    }

    /// <summary>
    /// Sets the Echo state change callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle echo state changes (receives true if echoing is enabled, false otherwise)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EchoProtocol> OnEchoStateChanged(
        this PluginConfigurationContext<EchoProtocol> context,
        Func<bool, ValueTask>? callback)
    {
        context.Plugin.OnEchoStateChanged(callback);
        return context;
    }

    /// <summary>
    /// Enables the default echo handler which automatically echoes received bytes back to the client when echo is enabled.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EchoProtocol> UseDefaultEchoHandler(
        this PluginConfigurationContext<EchoProtocol> context)
    {
        context.Plugin.UseDefaultEchoHandler();
        return context;
    }

    /// <summary>
    /// Sets a custom echo handler for processing bytes when echo is enabled.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="handler">Custom handler that receives byte and encoding</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EchoProtocol> WithEchoHandler(
        this PluginConfigurationContext<EchoProtocol> context,
        Func<byte, System.Text.Encoding, ValueTask>? handler)
    {
        context.Plugin.WithEchoHandler(handler);
        return context;
    }

    /// <summary>
    /// Sets the Terminal Speed callback in a fluent manner (RFC 1079).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle terminal speed information (transmitSpeed, receiveSpeed in bps)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<TerminalSpeedProtocol> OnTerminalSpeed(
        this PluginConfigurationContext<TerminalSpeedProtocol> context,
        Func<int, int, ValueTask>? callback)
    {
        context.Plugin.OnTerminalSpeed(callback);
        return context;
    }

    /// <summary>
    /// Sets the terminal speeds to send when requested by server (RFC 1079, client mode).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="transmitSpeed">The transmit speed in bits per second</param>
    /// <param name="receiveSpeed">The receive speed in bits per second</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<TerminalSpeedProtocol> WithClientTerminalSpeed(
        this PluginConfigurationContext<TerminalSpeedProtocol> context,
        int transmitSpeed,
        int receiveSpeed)
    {
        context.Plugin.WithClientTerminalSpeed(transmitSpeed, receiveSpeed);
        return context;
    }

    /// <summary>
    /// Sets the Flow Control state change callback in a fluent manner (RFC 1372).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle flow control state changes (receives true if enabled, false otherwise)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<FlowControlProtocol> OnFlowControlStateChanged(
        this PluginConfigurationContext<FlowControlProtocol> context,
        Func<bool, ValueTask>? callback)
    {
        context.Plugin.OnFlowControlStateChanged(callback);
        return context;
    }

    /// <summary>
    /// Sets the Flow Control restart mode change callback in a fluent manner (RFC 1372).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle restart mode changes</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<FlowControlProtocol> OnRestartModeChanged(
        this PluginConfigurationContext<FlowControlProtocol> context,
        Func<FlowControlProtocol.FlowControlRestartMode, ValueTask>? callback)
    {
        context.Plugin.OnRestartModeChanged(callback);
        return context;
    }

    /// <summary>
    /// Sets the Line Mode change callback in a fluent manner (RFC 1184).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle line mode changes (receives the mode byte)</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<LineModeProtocol> OnModeChanged(
        this PluginConfigurationContext<LineModeProtocol> context,
        Func<byte, ValueTask>? callback)
    {
        context.Plugin.OnModeChanged(callback);
        return context;
    }

    /// <summary>
    /// Sets the authentication request callback in a fluent manner (RFC 2941).
    /// This callback is invoked when a client receives an authentication request from the server.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle authentication requests. Receives the list of auth type pairs,
    /// should return the authentication response data (auth type, modifiers, and credentials), or null to reject with NULL.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<AuthenticationProtocol> OnAuthenticationRequest(
        this PluginConfigurationContext<AuthenticationProtocol> context,
        Func<byte[], ValueTask<byte[]?>>? callback)
    {
        context.Plugin.OnAuthenticationRequest(callback);
        return context;
    }

    /// <summary>
    /// Sets the authentication response callback in a fluent manner (RFC 2941).
    /// This callback is invoked when a server receives an authentication response from the client.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle authentication responses from clients</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<AuthenticationProtocol> OnAuthenticationResponse(
        this PluginConfigurationContext<AuthenticationProtocol> context,
        Func<byte[], ValueTask>? callback)
    {
        context.Plugin.OnAuthenticationResponse(callback);
        return context;
    }

    /// <summary>
    /// Sets the supported authentication types for the server in a fluent manner (RFC 2941).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="provider">Function that provides the list of supported authentication type pairs</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<AuthenticationProtocol> WithAuthenticationTypes(
        this PluginConfigurationContext<AuthenticationProtocol> context,
        Func<ValueTask<List<(byte AuthType, byte Modifiers)>>>? provider)
    {
        context.Plugin.WithAuthenticationTypes(provider);
        return context;
    }

    /// <summary>
    /// Sets the encryption support callback in a fluent manner (RFC 2946).
    /// This callback is invoked when a client receives the server's supported encryption types.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle encryption support. Receives the supported encryption types,
    /// should return the initialization data for the selected type (type byte + init data), or null to reject with NULL.</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EncryptionProtocol> OnEncryptionSupport(
        this PluginConfigurationContext<EncryptionProtocol> context,
        Func<byte[], ValueTask<byte[]?>>? callback)
    {
        context.Plugin.OnEncryptionSupport(callback);
        return context;
    }

    /// <summary>
    /// Sets the encryption request callback in a fluent manner (RFC 2946).
    /// This callback is invoked when a server receives encryption initialization data from the client.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle encryption initialization data from clients</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EncryptionProtocol> OnEncryptionRequest(
        this PluginConfigurationContext<EncryptionProtocol> context,
        Func<byte[], ValueTask>? callback)
    {
        context.Plugin.OnEncryptionRequest(callback);
        return context;
    }

    /// <summary>
    /// Sets the supported encryption types for the server in a fluent manner (RFC 2946).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="provider">Function that provides the list of supported encryption types</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EncryptionProtocol> WithEncryptionTypes(
        this PluginConfigurationContext<EncryptionProtocol> context,
        Func<ValueTask<List<byte>>>? provider)
    {
        context.Plugin.WithEncryptionTypes(provider);
        return context;
    }

    /// <summary>
    /// Sets the encryption start callback in a fluent manner (RFC 2946).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle encryption start, receiving keyid data</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EncryptionProtocol> OnEncryptionStart(
        this PluginConfigurationContext<EncryptionProtocol> context,
        Func<byte[], ValueTask>? callback)
    {
        context.Plugin.OnEncryptionStart(callback);
        return context;
    }

    /// <summary>
    /// Sets the encryption end callback in a fluent manner (RFC 2946).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle encryption ending</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<EncryptionProtocol> OnEncryptionEnd(
        this PluginConfigurationContext<EncryptionProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnEncryptionEnd(callback);
        return context;
    }

    /// <summary>
    /// Sets the X Display Location callback in a fluent manner (RFC 1096).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle X display location information</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<XDisplayProtocol> OnDisplayLocation(
        this PluginConfigurationContext<XDisplayProtocol> context,
        Func<string, ValueTask>? callback)
    {
        context.Plugin.OnDisplayLocation(callback);
        return context;
    }

    /// <summary>
    /// Sets the X display location to send when requested by server (RFC 1096, client mode).
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="displayLocation">The X display location (e.g., "localhost:0.0", "host.example.com:0")</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<XDisplayProtocol> WithClientDisplayLocation(
        this PluginConfigurationContext<XDisplayProtocol> context,
        string displayLocation)
    {
        context.Plugin.WithClientDisplayLocation(displayLocation);
        return context;
    }

    /// <summary>
    /// Sets the callback run when a client answers the Pueblo handshake. See
    /// <see cref="PuebloProtocol.OnPuebloEnabled"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Receives what the client said about itself</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<PuebloProtocol> OnPuebloEnabled(
        this PluginConfigurationContext<PuebloProtocol> context,
        Func<PuebloClient, ValueTask>? callback)
    {
        context.Plugin.OnPuebloEnabled(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback run when a server announces Pueblo to a client. See
    /// <see cref="PuebloProtocol.OnPuebloOffered"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Called once, when the server's hello arrives</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<PuebloProtocol> OnPuebloOffered(
        this PluginConfigurationContext<PuebloProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnPuebloOffered(callback);
        return context;
    }

    /// <summary>
    /// Sets the check that lets a server decline a client's Pueblo handshake. See
    /// <see cref="PuebloProtocol.DeclineHandshakeWhen"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="predicate">True to send the client nothing; receives what the client said about itself</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<PuebloProtocol> DeclineHandshakeWhen(
        this PluginConfigurationContext<PuebloProtocol> context,
        Func<PuebloClient, bool>? predicate)
    {
        context.Plugin.DeclineHandshakeWhen(predicate);
        return context;
    }

    /// <summary>
    /// Sets the callback run when the terminal answers a probe. See
    /// <see cref="TerminalQueryProtocol.OnTerminalReport"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Receives everything the terminal has reported so far</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<TerminalQueryProtocol> OnTerminalReport(
        this PluginConfigurationContext<TerminalQueryProtocol> context,
        Func<TerminalReport, ValueTask>? callback)
    {
        context.Plugin.OnTerminalReport(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback run when the peer answers a <c>&lt;SUPPORT&gt;</c> query. See
    /// <see cref="MXPProtocol.OnMxpSupports"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Receives that reply</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> OnMxpSupports(
        this PluginConfigurationContext<MXPProtocol> context,
        Func<MxpSupport, ValueTask>? callback)
    {
        context.Plugin.OnMxpSupports(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback run when the peer answers a <c>&lt;VERSION&gt;</c> query. See
    /// <see cref="MXPProtocol.OnMxpVersion"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Receives what the peer said about itself</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> OnMxpVersion(
        this PluginConfigurationContext<MXPProtocol> context,
        Func<MxpVersion, ValueTask>? callback)
    {
        context.Plugin.OnMxpVersion(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback run when the peer asks what this side supports. See
    /// <see cref="MXPProtocol.OnMxpSupportRequested"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Receives what was asked about; empty means everything</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> OnMxpSupportRequested(
        this PluginConfigurationContext<MXPProtocol> context,
        Func<IReadOnlyList<string>, ValueTask>? callback)
    {
        context.Plugin.OnMxpSupportRequested(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback run when the peer asks for a version. See
    /// <see cref="MXPProtocol.OnMxpVersionRequested"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Answers with <see cref="MXPProtocol.SendVersionAsync"/></param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> OnMxpVersionRequested(
        this PluginConfigurationContext<MXPProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnMxpVersionRequested(callback);
        return context;
    }

    /// <summary>
    /// Asks the peer what it supports as soon as MXP mode starts. See
    /// <see cref="MXPProtocol.QuerySupportOnStart"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="queries">What to ask about; none asks for everything</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> QuerySupportOnStart(
        this PluginConfigurationContext<MXPProtocol> context,
        params string[] queries)
    {
        context.Plugin.QuerySupportOnStart(queries);
        return context;
    }

    /// <summary>
    /// Decodes MXP character entities in the server's lines once MXP mode starts, for a host that
    /// shows text without rendering MXP. See <see cref="MXPProtocol.DecodeEntities"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> DecodeEntities(
        this PluginConfigurationContext<MXPProtocol> context)
    {
        context.Plugin.DecodeEntities();
        return context;
    }

    /// <summary>
    /// Sets the callback run when MSP is agreed. See <see cref="MSPProtocol.OnMSPEnabled"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle MSP activation</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSPProtocol> OnMSPEnabled(
        this PluginConfigurationContext<MSPProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnMSPEnabled(callback);
        return context;
    }

    /// <summary>
    /// Sets the callback run when an agreed MSP is withdrawn. See <see cref="MSPProtocol.OnMSPDisabled"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle MSP being turned off</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MSPProtocol> OnMSPDisabled(
        this PluginConfigurationContext<MSPProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnMSPDisabled(callback);
        return context;
    }

    /// <summary>
    /// Sets the MXP enabled callback in a fluent manner.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle MXP activation</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MXPProtocol> OnMXPEnabled(
        this PluginConfigurationContext<MXPProtocol> context,
        Func<ValueTask>? callback)
    {
        context.Plugin.OnMXPEnabled(callback);
        return context;
    }

    /// <summary>
    /// Enables the idle keep-alive from inside a plugin configuration chain.
    /// See <see cref="TelnetInterpreterBuilder.WithKeepAlive"/>.
    /// </summary>
    /// <typeparam name="T">The plugin type currently being configured</typeparam>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="interval">
    /// How long the connection may stay silent before a keep-alive is sent, for example
    /// <c>TimeSpan.FromSeconds(30)</c>. Defaults to
    /// <see cref="Interpreters.TelnetInterpreter.DefaultKeepAliveInterval"/> (30 seconds). Must be between
    /// <see cref="Interpreters.TelnetInterpreter.MinimumKeepAliveInterval"/> (1 second) and
    /// <see cref="Interpreters.TelnetInterpreter.MaximumKeepAliveInterval"/> (24 hours).
    /// </param>
    /// <param name="sendAsync">Optional replacement for the default <c>IAC NOP</c> send</param>
    /// <returns>The builder for continued chaining</returns>
    /// <exception cref="ArgumentOutOfRangeException">The interval is outside the accepted range.</exception>
    public static TelnetInterpreterBuilder WithKeepAlive<T>(
        this PluginConfigurationContext<T> context,
        TimeSpan? interval = null,
        Func<Interpreters.TelnetInterpreter, System.Threading.CancellationToken, ValueTask>? sendAsync = null)
        where T : Plugins.ITelnetProtocolPlugin
    {
        TelnetInterpreterBuilder builder = context;
        return builder.WithKeepAlive(interval, sendAsync);
    }

    /// <summary>
    /// Registers the handler for one MCP message name in a fluent manner.
    /// See <see cref="MudClientProtocol.OnMessage"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="name">The message name, matched case-insensitively as MCP matches it</param>
    /// <param name="handler">Called once per complete message</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MudClientProtocol> OnMcpMessage(
        this PluginConfigurationContext<MudClientProtocol> context,
        string name,
        Func<Models.McpMessage, ValueTask> handler)
    {
        context.Plugin.OnMessage(name, handler);
        return context;
    }

    /// <summary>
    /// Declares a package this side speaks in a fluent manner.
    /// See <see cref="MudClientProtocol.Supports"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="package">The package name</param>
    /// <param name="minimum">The lowest version this side can speak</param>
    /// <param name="maximum">The highest version this side can speak</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MudClientProtocol> SupportsMcpPackage(
        this PluginConfigurationContext<MudClientProtocol> context,
        string package,
        Models.McpVersion minimum,
        Models.McpVersion maximum)
    {
        context.Plugin.Supports(package, minimum, maximum);
        return context;
    }

    /// <summary>
    /// Sets the callback that runs when the peer finishes its package list, in a fluent manner.
    /// See <see cref="MudClientProtocol.OnNegotiationComplete"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle the agreed package set</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MudClientProtocol> OnMcpNegotiationComplete(
        this PluginConfigurationContext<MudClientProtocol> context,
        Func<IReadOnlyDictionary<string, Models.McpVersion>, ValueTask>? callback)
    {
        context.Plugin.OnNegotiationComplete(callback);
        return context;
    }

    /// <summary>
    /// Stops this client answering a server's offer of MCP, in a fluent manner. The offer is still
    /// taken out of the stream. See <see cref="MudClientProtocol.AnswersOffers"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MudClientProtocol> WithoutAnsweringMcpOffers(
        this PluginConfigurationContext<MudClientProtocol> context)
    {
        context.Plugin.WithoutAnsweringOffers();
        return context;
    }

    /// <summary>
    /// Sets the callback that reports a server's offer of MCP, in a fluent manner.
    /// See <see cref="MudClientProtocol.OnOffered"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">Receives the lowest and highest versions the peer offered</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MudClientProtocol> OnMcpOffered(
        this PluginConfigurationContext<MudClientProtocol> context,
        Func<Models.McpVersion, Models.McpVersion, ValueTask>? callback)
    {
        context.Plugin.OnOffered(callback);
        return context;
    }

    /// <summary>
    /// Declares a cord type this side accepts, in a fluent manner.
    /// See <see cref="McpCordProtocol.SupportsCordType"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="type">The cord type, matched case-insensitively</param>
    /// <param name="onOpened">Called with the new cord when the peer opens one of this type</param>
    /// <returns>The configuration context for continued chaining</returns>
    public static PluginConfigurationContext<McpCordProtocol> SupportsCordType(
        this PluginConfigurationContext<McpCordProtocol> context,
        string type,
        Func<McpCord, ValueTask> onOpened)
    {
        context.Plugin.SupportsCordType(type, onOpened);
        return context;
    }

    /// <summary>
    /// Sets the callback invoked when CHARSET negotiation settles on an encoding, in a fluent
    /// manner (RFC 2066). The argument is the encoding the connection now reads and writes in.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="callback">The callback to handle the new encoding</param>
    /// <returns>The plugin configuration context for continued chaining</returns>
    public static PluginConfigurationContext<CharsetProtocol> OnCharsetChange(
        this PluginConfigurationContext<CharsetProtocol> context,
        Func<System.Text.Encoding, ValueTask>? callback)
    {
        context.Plugin.OnCharsetChange(callback);
        return context;
    }

    /// <summary>
    /// Sets how far a peer's MCCP stream may expand before it is refused, in a fluent manner.
    /// See <see cref="MCCPProtocol.WithMaxExpansionRatio"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="ratio">The cumulative output-to-input ratio allowed (default 200:1)</param>
    /// <returns>The plugin configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MCCPProtocol> WithMaxExpansionRatio(
        this PluginConfigurationContext<MCCPProtocol> context,
        int ratio)
    {
        context.Plugin.WithMaxExpansionRatio(ratio);
        return context;
    }

    /// <summary>
    /// Sets how much a peer's MCCP stream may inflate before the expansion ratio is judged, in a fluent manner.
    /// See <see cref="MCCPProtocol.WithExpansionRatioFloor"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="bytes">Inflated bytes before the ratio applies (default one mebibyte)</param>
    /// <returns>The plugin configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MCCPProtocol> WithExpansionRatioFloor(
        this PluginConfigurationContext<MCCPProtocol> context,
        long bytes)
    {
        context.Plugin.WithExpansionRatioFloor(bytes);
        return context;
    }

    /// <summary>
    /// Sets the most this side will inflate from the peer over the connection, in a fluent manner.
    /// See <see cref="MCCPProtocol.WithMaxInflatedBytes"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="bytes">The total, in bytes (default no limit)</param>
    /// <returns>The plugin configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MCCPProtocol> WithMaxInflatedBytes(
        this PluginConfigurationContext<MCCPProtocol> context,
        long bytes)
    {
        context.Plugin.WithMaxInflatedBytes(bytes);
        return context;
    }

    /// <summary>
    /// Sets how hard this side compresses what it sends, in a fluent manner.
    /// See <see cref="MCCPProtocol.WithCompressionLevel"/>.
    /// </summary>
    /// <param name="context">The plugin configuration context</param>
    /// <param name="level">The zlib level to deflate with (default <see cref="System.IO.Compression.CompressionLevel.Optimal"/>)</param>
    /// <returns>The plugin configuration context for continued chaining</returns>
    public static PluginConfigurationContext<MCCPProtocol> WithCompressionLevel(
        this PluginConfigurationContext<MCCPProtocol> context,
        System.IO.Compression.CompressionLevel level)
    {
        context.Plugin.WithCompressionLevel(level);
        return context;
    }
}
