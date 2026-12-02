#nullable enable
using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TUnit.Core;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Interpreters;
using TelnetNegotiationCore.Models;

namespace TelnetNegotiationCore.UnitTests;

/// <summary>
/// RFC 854's Are You There (<c>IAC AYT</c>, 246). Read and dropped unless the application asks to answer it.
/// </summary>
public class AreYouThereTests : BaseTest
{
    private static readonly byte[] Ayt = [(byte)Trigger.IAC, 246];

    private static async Task<(TelnetInterpreter Interpreter, ConcurrentQueue<byte[]> Written, ConcurrentQueue<string> Lines)>
        ServerAsync(System.Func<TelnetInterpreterBuilder, TelnetInterpreterBuilder> configure)
    {
        var written = new ConcurrentQueue<byte[]>();
        var lines = new ConcurrentQueue<string>();
        var interpreter = await BuildAndWaitAsync(configure(new TelnetInterpreterBuilder()
            .UseMode(TelnetInterpreter.TelnetMode.Server)
            .UseLogger(logger)
            .OnSubmit((data, encoding, _) => { lines.Enqueue(encoding.GetString(data)); return ValueTask.CompletedTask; })
            .OnNegotiation(data => { written.Enqueue(data.ToArray()); return ValueTask.CompletedTask; })));
        written.Clear();
        return (interpreter, written, lines);
    }

    [Test]
    public async Task ByDefaultNothingIsSentAndTheTextIsUntouched()
    {
        var (interpreter, written, lines) = await ServerAsync(b => b);

        await InterpretAndWaitAsync(interpreter, [(byte)'a', .. Ayt, (byte)'b', (byte)'\n']);
        await PollUntilAsync(() => !lines.IsEmpty);

        await Assert.That(written).IsEmpty();
        await Assert.That(lines.Single()).IsEqualTo("ab");
        await interpreter.DisposeAsync();
    }

    [Test]
    public async Task AnswerAreYouThereSendsALine()
    {
        var (interpreter, written, _) = await ServerAsync(b => b.AnswerAreYouThere());

        await InterpretAndWaitAsync(interpreter, Ayt);
        await PollUntilAsync(() => !written.IsEmpty);

        await Assert.That(Encoding.ASCII.GetString(written.Single())).IsEqualTo("[Yes]\r\n");
        await interpreter.DisposeAsync();
    }

    [Test]
    public async Task OnAreYouThereIsCalledOncePerAyt()
    {
        var calls = 0;
        var (interpreter, _, lines) = await ServerAsync(b => b.OnAreYouThere(_ => { calls++; return ValueTask.CompletedTask; }));

        await InterpretAndWaitAsync(interpreter, [.. Ayt, (byte)'x', .. Ayt, (byte)'\n']);
        await PollUntilAsync(() => !lines.IsEmpty);

        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(lines.Single()).IsEqualTo("x");
        await interpreter.DisposeAsync();
    }
}
