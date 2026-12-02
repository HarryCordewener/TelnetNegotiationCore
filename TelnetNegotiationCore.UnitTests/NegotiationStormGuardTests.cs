#nullable enable
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TUnit.Core;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Interpreters;
using TelnetNegotiationCore.Models;

namespace TelnetNegotiationCore.UnitTests;

/// <summary>
/// RFC 1143 refuses an unknown option every time it is asked for, so a peer can make this side write as much
/// as it sends. The guard stops answering once the peer passes a threshold in a window. Off by default.
/// </summary>
public class NegotiationStormGuardTests : BaseTest
{
    // Unassigned, so nothing claims it and every DO is refused.
    private const byte UnknownOption = 137;

    private static byte[] Flood(int count) =>
        Enumerable.Range(0, count)
            .SelectMany(_ => new[] { (byte)Trigger.IAC, (byte)Trigger.DO, UnknownOption })
            .ToArray();

    private static async Task<(TelnetInterpreter Interpreter, ConcurrentQueue<byte[]> Written, CapturingLogger Log)>
        ServerAsync(Func<TelnetInterpreterBuilder, TelnetInterpreterBuilder> configure)
    {
        var written = new ConcurrentQueue<byte[]>();
        var log = new CapturingLogger(logger);
        var interpreter = await BuildAndWaitAsync(configure(new TelnetInterpreterBuilder()
            .UseMode(TelnetInterpreter.TelnetMode.Server)
            .UseLogger(log)
            .OnSubmit(NoOpSubmitCallback)
            .OnNegotiation(data => { written.Enqueue(data.ToArray()); return ValueTask.CompletedTask; })));
        written.Clear();
        return (interpreter, written, log);
    }

    private static int Refusals(ConcurrentQueue<byte[]> written) =>
        written.Count(w => w.Length == 3 && w[0] == (byte)Trigger.IAC && w[1] == (byte)Trigger.WONT && w[2] == UnknownOption);

    [Test]
    public async Task WithoutTheGuardEveryRequestIsRefused()
    {
        var (interpreter, written, _) = await ServerAsync(b => b);

        await InterpretAndWaitAsync(interpreter, Flood(300));

        await Assert.That(Refusals(written)).IsEqualTo(300);
        await Assert.That(interpreter.SuppressedNegotiationAnswers).IsEqualTo(0);
        await interpreter.DisposeAsync();
    }

    [Test]
    public async Task PastTheThresholdNothingIsAnswered()
    {
        var (interpreter, written, log) = await ServerAsync(b => b.WithNegotiationStormGuard(10, TimeSpan.FromMinutes(5)));

        await InterpretAndWaitAsync(interpreter, Flood(50));

        await Assert.That(Refusals(written)).IsEqualTo(10);
        await Assert.That(interpreter.SuppressedNegotiationAnswers).IsEqualTo(40);
        await Assert.That(log.Entries(LogLevel.Warning).Count(e => e.Contains("negotiation commands"))).IsEqualTo(1);
        await interpreter.DisposeAsync();
    }

    [Test]
    public async Task OrdinaryOutputStillGoesOutDuringAStorm()
    {
        var (interpreter, written, _) = await ServerAsync(b => b.WithNegotiationStormGuard(1, TimeSpan.FromMinutes(5)));

        await InterpretAndWaitAsync(interpreter, Flood(5));
        await interpreter.SendAsync("still here"u8.ToArray());

        await Assert.That(written.Any(w => w.Length > 3)).IsTrue();
        await interpreter.DisposeAsync();
    }

    [Test]
    public async Task AnswersResumeInTheNextWindow()
    {
        long now = 0;
        var guard = new NegotiationStormGuard(2, TimeSpan.FromSeconds(1), () => now);

        await Assert.That(guard.NoteInbound(out _)).IsFalse();
        await Assert.That(guard.NoteInbound(out _)).IsFalse();
        await Assert.That(guard.NoteInbound(out var began)).IsTrue();
        await Assert.That(began).IsTrue();
        await Assert.That(guard.NoteInbound(out began)).IsTrue();
        await Assert.That(began).IsFalse();

        now += System.Diagnostics.Stopwatch.Frequency;     // one second later
        await Assert.That(guard.NoteInbound(out _)).IsFalse();
    }

    [Test]
    public async Task AnInterpreterAnswersAgainOnceTheWindowEnds()
    {
        var (interpreter, written, _) = await ServerAsync(b => b.WithNegotiationStormGuard(10, TimeSpan.FromMilliseconds(300)));

        await InterpretAndWaitAsync(interpreter, Flood(50));
        await Assert.That(Refusals(written)).IsEqualTo(10);

        await Task.Delay(TimeSpan.FromMilliseconds(600));
        await InterpretAndWaitAsync(interpreter, Flood(1));

        await Assert.That(Refusals(written)).IsEqualTo(11);
        await Assert.That(interpreter.SuppressedNegotiationAnswers).IsEqualTo(40);
        await interpreter.DisposeAsync();
    }

    [Test]
    public async Task TheSettingsAreChecked()
    {
        await Assert.That(() => new TelnetInterpreterBuilder().WithNegotiationStormGuard(0)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new TelnetInterpreterBuilder().WithNegotiationStormGuard(10, TimeSpan.Zero)).Throws<ArgumentOutOfRangeException>();
    }
}
