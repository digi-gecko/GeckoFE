using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// WinForms start-up for every GeckoFE program. It is separate from <see cref="Ui"/> on purpose:
/// Ui measures the system DPI when first used, which is only correct once the process is DPI aware.
/// </summary>
public static class UiStartup
{
	/// <summary>Makes the process system-DPI aware, so windows scale to the DPI DisplaySetup set. Call first in Main.</summary>
	public static void Run()
	{
		Application.SetHighDpiMode(HighDpiMode.SystemAware);
		Application.EnableVisualStyles();
		Application.SetCompatibleTextRenderingDefault(false);
	}
}
