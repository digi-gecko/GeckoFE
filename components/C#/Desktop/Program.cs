using System;
using System.Threading;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// The GeckoFE desktop shell. Disk Tool starts it once disk protection is in place and
/// restarts it whenever it exits, which is how a display change is applied.
/// </summary>
internal static class Program
{
	[STAThread]
	private static int Main()
	{
		using Mutex instance = new Mutex(initiallyOwned: true, "GeckoFE-Desktop", out bool primary);
		if (!primary)
		{
			return 0;
		}
		UiStartup.Run();
		Application.ThreadException += (s, e) => Log.Error("Desktop", "Unhandled desktop error.", e.Exception);
		try
		{
			using DesktopForm desktop = new DesktopForm();
			using TaskbarForm taskbar = new TaskbarForm();
			desktop.Show();
			Application.Run(taskbar);
			return 0;
		}
		catch (Exception ex)
		{
			Log.Error("Desktop", "The desktop shell stopped.", ex);
			return 1;
		}
	}
}
