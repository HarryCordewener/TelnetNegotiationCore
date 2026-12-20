using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using System;
using System.Text;
using System.Threading.Tasks;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Interpreters;

namespace TelnetNegotiationCore.UnitTests
{
	public class BaseTest
	{
		internal static readonly Microsoft.Extensions.Logging.ILogger logger;

		static BaseTest()
		{
			var log = new LoggerConfiguration()
				.Enrich.FromLogContext()
				.WriteTo.Console()
				.MinimumLevel.Debug()
				.CreateLogger();

			Log.Logger = log;

			var services = new ServiceCollection().AddLogging(x => x.AddSerilog());
			IServiceProvider serviceProvider = services.BuildServiceProvider();
			var factory = serviceProvider.GetRequiredService<ILoggerFactory>();
			logger = factory.CreateLogger(nameof(BaseTest));
		}

		/// <summary>
		/// A logger that discards everything, for tests that drive hundreds or thousands of streams.
		/// </summary>
		/// <remarks>
		/// <see cref="logger"/> writes to the console at <c>Debug</c>, which is exactly what is
		/// wanted for a test whose output a person reads after a failure. For a property-based test
		/// it is the dominant cost: each generated stream provokes a great many entries, and the
		/// console I/O to print them took longer than everything the test was actually measuring.
		/// </remarks>
		internal static readonly Microsoft.Extensions.Logging.ILogger silentLogger =
			Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

		/// <summary>
		/// Creates a no-op submit callback for tests that don't need to capture submitted data.
		/// </summary>
		protected static ValueTask NoOpSubmitCallback(byte[] data, Encoding encoding, TelnetInterpreter ti) => 
			ValueTask.CompletedTask;

		/// <summary>
		/// Builds the interpreter and waits for initialization to complete.
		/// </summary>
		protected static async Task<TelnetInterpreter> BuildAndWaitAsync(TelnetInterpreterBuilder builder)
		{
			var interpreter = await builder.BuildAsync();
			await Task.Delay(100);
			return interpreter;
		}

		/// <summary>
		/// Polls <paramref name="condition"/> until it is true or <paramref name="timeoutMs"/> elapses.
		/// Preferred over a fixed delay in tests that wait on background work: it returns as soon as
		/// the condition holds, so the timeout can be generous without slowing the suite down.
		/// </summary>
		/// <param name="condition">The condition to wait for</param>
		/// <param name="timeoutMs">Maximum time to wait, in milliseconds</param>
		/// <param name="pollIntervalMs">How often to re-evaluate the condition, in milliseconds</param>
		/// <returns>The final value of the condition</returns>
		protected static async Task<bool> PollUntilAsync(Func<bool> condition, int timeoutMs = 2000, int pollIntervalMs = 10)
		{
			var waitedMs = 0;
			while (!condition() && waitedMs < timeoutMs)
			{
				await Task.Delay(pollIntervalMs);
				waitedMs += pollIntervalMs;
			}
			return condition();
		}

		/// <summary>
		/// Interprets a byte array and waits for processing to complete.
		/// </summary>
		protected static async Task InterpretAndWaitAsync(TelnetInterpreter interpreter, byte[] data)
		{
			await interpreter.InterpretByteArrayAsync(data);
			await interpreter.WaitForProcessingAsync();
		}

		/// <summary>
		/// What follows the MCCP2 start marker in the same write: the zlib header and an empty stored block,
		/// so the peer has a stream to start in the read that brought the marker (SharpMUSH issue #3166).
		/// </summary>
		protected static readonly byte[] Mccp2StreamStart = [0x78, 0x9C, 0x00, 0x00, 0x00, 0xFF, 0xFF];

		/// <summary>The MCCP2 start marker (IAC SB MCCP2 IAC SE), followed by <see cref="Mccp2StreamStart"/>, as a server sends it.</summary>
		protected static readonly byte[] Mccp2MarkerAndStreamStart =
			[0xFF, 0xFA, 0x56, 0xFF, 0xF0, .. Mccp2StreamStart];

		/// <summary>
		/// Manually compares two byte arrays for equality.
		/// This is preferred over TUnit's IsEquivalentTo() for array comparisons because:
		/// - Provides clearer error messages showing the exact byte and index that differs
		/// - More reliable for byte-by-byte validation in protocol testing
		/// - Consistent behavior across different TUnit versions
		/// </summary>
		/// <param name="actual">The actual byte array to test (from test execution)</param>
		/// <param name="expected">The expected byte array (the correct value)</param>
		protected static async Task AssertByteArraysEqual(byte[] actual, byte[] expected)
		{
			// Handle null expected values (test expects no response)
			if (expected == null)
			{
				await Assert.That(actual).IsNull();
				return;
			}
			
			await Assert.That(actual).IsNotNull();
			await Assert.That(actual.Length).IsEqualTo(expected.Length);
			
			for (int i = 0; i < expected.Length; i++)
			{
				await Assert.That(actual[i]).IsEqualTo(expected[i]);
			}
		}
	}
}
