using System;
using System.Threading;
using System.Windows.Forms;

namespace GeckoFE;

internal static class Program
{
	/// <summary>
	/// The first instance runs the session. Later instances forward their command-line request
	/// (from desktop shortcuts) to it over the pipe and exit:
	/// no arguments shows the Disk Tool window, "--launch ftk" runs FTK Imager, "--shutdown" shuts down.
	/// "--preview file.png [width height]" renders the window with synthetic disks for documentation.
	/// </summary>
	[STAThread]
	private static int Main(string[] args)
	{
		UiStartup.Run();
		if (args.Length >= 2 && args[0] == "--preview")
		{
			using ManagerForm form = new ManagerForm(preview: true);
			form.RenderPreview(args[1], args.Length == 4 ? new System.Drawing.Size(int.Parse(args[2]), int.Parse(args[3])) : null);
			return 0;
		}
		using Mutex instance = new Mutex(initiallyOwned: true, IpcProtocol.PipeName, out bool primary);
		if (!primary)
		{
			return Forward(args);
		}
		if (!WindowsPE.IsRunning())
		{
			MessageBox.Show("Disk Tool runs only in Windows PE. No disk settings were changed.", "Disk Tool");
			return 10;
		}
		StartupWarning.Show();
		try
		{
			using BatteryMonitor battery = new BatteryMonitor();
			battery.Start();
			Application.Run(new ManagerForm());
			return 0;
		}
		catch (Exception ex)
		{
			Log.Error("Manager", "Disk Tool stopped unexpectedly.", ex);
			MessageBox.Show(ex.Message, "GeckoFE startup failed");
			return 10;
		}
	}

	private static int Forward(string[] args)
	{
		string command =
			args.Length == 2 && args[0] == "--launch" ? args[1] :
			args.Length == 1 && args[0] == "--shutdown" ? IpcProtocol.Shutdown :
			IpcProtocol.ShowManager;
		try
		{
			ManagerConnection.Call(command);
			return 0;
		}
		catch (Exception ex)
		{
			Log.Error("Manager", "Request '" + command + "' to the running manager failed.", ex);
			MessageBox.Show(ex.Message, "GeckoFE");
			return 10;
		}
	}
}
