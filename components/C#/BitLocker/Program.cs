using System;
using System.Windows.Forms;

namespace GeckoFE;

internal static class BitLockerProgram
{
	[STAThread]
	private static int Main(string[] args)
	{
		UiStartup.Run();
		if ((args.Length == 2 || args.Length == 3) && args[0] == "--preview")
		{
			using BitLockerForm preview = new BitLockerForm(preview: true);
			preview.RenderPreview(args[1], args.Length == 3 ? args[2] : null);
			return 0;
		}
		if (!WindowsPE.IsRunning())
		{
			MessageBox.Show("BitLocker Unlock runs only in Windows PE under Disk Tool. Use the separate disposable-fixture tests on the build host.", "BitLocker Unlock");
			return 10;
		}
		try
		{
			Application.Run(new BitLockerForm());
			return 0;
		}
		catch (Exception ex)
		{
			Log.Error("BitLocker", "BitLocker Unlock could not start.", ex);
			MessageBox.Show("BitLocker Unlock could not start: " + ex.GetBaseException().Message, "BitLocker Unlock", MessageBoxButtons.OK, MessageBoxIcon.Error);
			return 1;
		}
	}
}
