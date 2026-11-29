using System;
using System.IO;

namespace GeckoFE.Tests;

internal static class Program
{
	/// <summary>Usage: GeckoFE.Tests.exe &lt;path-to-geckoimager.exe&gt; &lt;path-to-geckodisk.exe&gt;. Exit code 0 when every check passes.</summary>
	[STAThread]
	private static int Main(string[] args)
	{
		string fixture = Environment.GetEnvironmentVariable(BackendTests.FixtureVariable);
		if (!string.IsNullOrEmpty(fixture))
		{
			return BackendTests.ProtocolFixture(fixture);
		}
		if (args.Length != 2 || !File.Exists(args[0]) || !File.Exists(args[1]))
		{
			Console.Error.WriteLine("Usage: GeckoFE.Tests.exe <geckoimager.exe> <geckodisk.exe>");
			return 1;
		}
		string root = TestRunner.NewDirectory(Path.GetTempPath(), "GeckoFE-tests");
		try
		{
			UnitTests.Run();
			BuilderTests.Run(root);
			BackendTests.Run(Path.GetFullPath(args[0]), root);
			DiskServiceTests.Run(Path.GetFullPath(args[1]));
			Console.WriteLine(TestRunner.Passed + " checks passed.");
			return 0;
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("FAIL " + ex);
			return 1;
		}
		finally
		{
			// Only this run's uniquely named fixture directory.
			Directory.Delete(root, recursive: true);
		}
	}
}
