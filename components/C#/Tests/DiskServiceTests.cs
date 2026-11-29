using System;
using System.IO;
using System.Linq;
using static GeckoFE.Tests.TestRunner;

namespace GeckoFE.Tests;

/// <summary>DiskService against the real geckodisk.exe, using only queries that need no elevation.</summary>
internal static class DiskServiceTests
{
	public static void Run(string geckodisk)
	{
		bool copied = !File.Exists(Paths.Geckodisk);
		if (copied)
		{
			File.Copy(geckodisk, Paths.Geckodisk);
		}
		try
		{
			using DiskService service = new DiskService();
			Test("geckodisk maps the system volume to a physical disk", () =>
				Check(service.Extents(Path.GetPathRoot(Environment.SystemDirectory)).Length >= 1, "No extents for the system volume"));
			Test("geckodisk errors reach the caller as sentences", () =>
				MustFail(() => service.Extents("not-a-root"), "Only local drive roots are supported."));
			Test("geckodisk is restarted after it exits", () =>
			{
				foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName("geckodisk")
					.Where(p => string.Equals(p.MainModule?.FileName, Paths.Geckodisk, StringComparison.OrdinalIgnoreCase)))
				{
					process.Kill();
					process.WaitForExit();
				}
				MustFail(() => service.Extents("not-a-root"));
				Check(service.Extents(Path.GetPathRoot(Environment.SystemDirectory)).Length >= 1, "No answer after restart");
			});
		}
		finally
		{
			if (copied)
			{
				File.Delete(Paths.Geckodisk);
			}
		}
	}
}
