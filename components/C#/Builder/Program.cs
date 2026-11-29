using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace GeckoFE;

internal static class Program
{
	internal const string MissingFilesMessage = "Files are missing, so GeckoFE cannot be built. Re-download the latest distribution from GitHub.";

	/// <summary>
	/// Runs from the root of GeckoFE Builder (Publish-GeckoFE.ps1). "--builder folder" names another builder,
	/// for testing from a development build.
	/// </summary>
	[STAThread]
	private static int Main(string[] args)
	{
		UiStartup.Run();
		// PowerShell writes its console output in the OEM code page, which .NET has only through this provider.
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		string root = args.Length == 2 && args[0] == "--builder" ? args[1] : AppContext.BaseDirectory;
		BuilderFolder builder;
		try
		{
			builder = BuilderFolder.Open(root);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
			MessageBox.Show("GeckoFE Builder could not be read: " + ex.Message + "\n\nUnzip GeckoFE Builder again and run it from there.", "GeckoFE Builder",
				MessageBoxButtons.OK, MessageBoxIcon.Error);
			return 1;
		}
		if (builder == null)
		{
			MessageBox.Show(MissingFilesMessage + "\n\nGeckoFE Builder must be run from inside the GeckoFE Builder folder, with its engine folder " +
				"(the build script, app-bundle and components) beside it.", "GeckoFE Builder", MessageBoxButtons.OK, MessageBoxIcon.Error);
			return 1;
		}
		// Every GeckoFE Builder file must be present before anything else; the build checks each one's hash later.
		List<string> missing;
		try
		{
			missing = builder.MissingFiles();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
			missing = new List<string> { ex.Message };
		}
		if (missing.Count > 0)
		{
			MessageBox.Show(MissingFilesMessage + "\n\nMissing (" + missing.Count + "):\n" + string.Join("\n", missing.Take(10)) +
				(missing.Count > 10 ? "\n... and " + (missing.Count - 10) + " more." : ""), "GeckoFE Builder", MessageBoxButtons.OK, MessageBoxIcon.Error);
			return 1;
		}
		string unsafeCharacters = Prerequisites.UnsafePathCharacters(builder.Root);
		if (unsafeCharacters != null)
		{
			MessageBox.Show("The GeckoFE Builder folder path contains " + unsafeCharacters + ", which the build cannot use.\n\n" + builder.Root +
				"\n\nMove the GeckoFE Builder folder to a simpler path such as C:\\GeckoFE Builder, then start it again.", "GeckoFE Builder", MessageBoxButtons.OK, MessageBoxIcon.Error);
			return 1;
		}
		string logs = Path.Combine(builder.Engine, "build", "logs");
		Directory.CreateDirectory(logs);
		Log.FilePath = Path.Combine(logs, "GeckoFE-Builder.log");
		Log.Info("Builder", "GeckoFE Builder started in " + builder.Root + " (GeckoFE " + builder.Version + ").");
		Application.Run(new BuilderForm(builder));
		return 0;
	}
}
