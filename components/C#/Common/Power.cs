using System;
using System.Runtime.InteropServices;

namespace GeckoFE;

/// <summary>Keeps the machine and display awake for the duration of an operation.</summary>
public static class Power
{
	private const uint EsContinuous = 0x80000000;
	private const uint EsSystemRequired = 0x1;
	private const uint EsDisplayRequired = 0x2;

	[DllImport("kernel32.dll")]
	private static extern uint SetThreadExecutionState(uint flags);

	private sealed class Hold : IDisposable
	{
		public void Dispose()
		{
			SetThreadExecutionState(EsContinuous);
		}
	}

	public static IDisposable PreventSleep()
	{
		// SetThreadExecutionState does not set a last-error code; zero is its only failure signal.
		Require.That(SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired) != 0,
			"Cannot prevent system sleep during the active operation.");
		return new Hold();
	}
}
