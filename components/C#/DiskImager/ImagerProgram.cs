using System;
using System.Windows.Forms;

namespace GeckoFE;

internal static class ImagerProgram
{
	/// <summary>"--preview file.png" renders the window with synthetic values for documentation.</summary>
	[STAThread]
	private static int Main(string[] args)
	{
		UiStartup.Run();
		if (args.Length == 2 && args[0] == "--preview")
		{
			using ImagerForm form = new ImagerForm(preview: true);
			form.RenderPreview(args[1]);
			return 0;
		}
		if (!WindowsPE.IsRunning())
		{
			MessageBox.Show("Disk Imager runs only in Windows PE.", "Disk Imager");
			return 10;
		}
		Application.Run(new ImagerForm());
		return 0;
	}
}
