using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>GeckoFE Help: "GeckoFE.Help.exe [section]". A second start switches the open window to that section.</summary>
internal static class HelpProgram
{
	private const string InstanceName = "GeckoFE-Help";

	private static readonly IntPtr HwndBroadcast = new IntPtr(0xFFFF);

	/// <summary>Sent to the open window with the section's index.</summary>
	public static readonly int ShowSection = RegisterWindowMessage(InstanceName + "-ShowSection");

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int RegisterWindowMessage(string name);

	[DllImport("user32.dll")]
	private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

	[STAThread]
	private static int Main(string[] args)
	{
		UiStartup.Run();
		string section = args.Length > 0 ? args[0] : "";
		using Mutex instance = new Mutex(initiallyOwned: true, InstanceName, out bool first);
		if (!first)
		{
			PostMessage(HwndBroadcast, ShowSection, new IntPtr(HelpContent.IndexOf(section)), IntPtr.Zero);
			return 0;
		}
		try
		{
			Application.Run(new HelpForm(section));
			return 0;
		}
		catch (Exception ex)
		{
			Log.Error("Help", "GeckoFE Help could not start.", ex);
			MessageBox.Show("GeckoFE Help could not start: " + ex.GetBaseException().Message, "GeckoFE Help", MessageBoxButtons.OK, MessageBoxIcon.Error);
			return 1;
		}
	}
}
