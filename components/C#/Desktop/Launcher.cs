using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static GeckoFE.ShellNative;

namespace GeckoFE;

/// <summary>
/// Starts programs from the shell and brings their first window to the front. Without Explorer,
/// Windows PE can leave a new window minimised or behind the desktop; FTK Imager starts through
/// Disk Tool, so the window is found by appearance rather than by process.
/// </summary>
internal static class Launcher
{
	private const int AsfwAny = -1;
	private static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(20);

	public static void Start(string target, string arguments, string workingDirectory)
	{
		HashSet<IntPtr> before = new HashSet<IntPtr>(WindowList.Current().Select(w => w.Handle));
		AllowSetForegroundWindow(AsfwAny);
		using Process process = Process.Start(new ProcessStartInfo(target, arguments ?? "") { WorkingDirectory = workingDirectory, UseShellExecute = false });
		int processId = process?.Id ?? 0;
		Task.Run(() => BringForward(before, processId));
	}

	private static void BringForward(HashSet<IntPtr> before, int processId)
	{
		Stopwatch waited = Stopwatch.StartNew();
		while (waited.Elapsed < WindowWait)
		{
			List<TaskWindow> added = WindowList.Current().Where(w => !before.Contains(w.Handle)).ToList();
			TaskWindow window = added.FirstOrDefault(w => OwnerProcess(w.Handle) == processId) ?? added.FirstOrDefault();
			if (window != null)
			{
				if (IsIconic(window.Handle))
				{
					ShowWindow(window.Handle, SwRestore);
				}
				SetForegroundWindow(window.Handle);
				return;
			}
			Thread.Sleep(150);
		}
	}

	private static int OwnerProcess(IntPtr window)
	{
		GetWindowThreadProcessId(window, out uint id);
		return (int)id;
	}
}
