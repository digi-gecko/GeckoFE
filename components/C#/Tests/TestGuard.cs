using System.Collections.Generic;
using System.Linq;

namespace GeckoFE.Tests;

/// <summary>
/// The guard for test storages. The real rule is geckodisk's (components\Go\disk, tested there);
/// this double mirrors it so the C# tests can check which access each session approves.
/// </summary>
internal static class TestGuard
{
	public static void Verify(List<Disk> current, List<DiskExpectation> expected, bool allowArrivals = false)
	{
		foreach (Disk arrival in current.Where(d => !expected.Exists(e => e.Disk.Number == d.Number)))
		{
			Require.That(allowArrivals, "A disk was connected or disconnected. Press Refresh in Disk Tool, check the disks, then try again.");
			Require.That(arrival.NoMedia || (arrival.ReadOnly == true && arrival.Offline == true), "Disk " + arrival.Number + " was connected and is not offline and read-only.");
		}
		foreach (DiskExpectation e in expected)
		{
			Disk actual = current.Find(d => d.Number == e.Disk.Number);
			if (actual == null && e.Access == DiskAccess.Boot)
			{
				continue; // removed boot media
			}
			Require.That(actual != null, "Disk " + e.Disk.Number + " disappeared.");
			Require.SameDisk(e.Disk, actual);
			if (actual.NoMedia)
			{
				continue;
			}
			bool readOnly = actual.ReadOnly == true, offline = actual.Offline == true;
			string prefix = "Disk " + e.Disk.Number + ": ";
			switch (e.Access)
			{
			case DiskAccess.Any:
			case DiskAccess.Boot:
				break;
			case DiskAccess.ReadOnly:
				Require.That(readOnly, prefix + "read-only protection was removed. Refresh to restore it.");
				break;
			case DiskAccess.Protected:
				Require.That(readOnly, prefix + "read-only protection was removed. Refresh to restore it.");
				Require.That(offline, prefix + "went online unexpectedly. Refresh to restore it.");
				break;
			case DiskAccess.MountedReadOnly:
				Require.That(readOnly, prefix + "read-only protection was removed. Refresh to restore it.");
				Require.That(!offline, prefix + "went offline unexpectedly. Refresh before continuing.");
				break;
			case DiskAccess.Writable:
				Require.That(!readOnly && !offline, prefix + "the output disk is no longer writable and online.");
				break;
			default:
				throw new System.InvalidOperationException(prefix + "unknown access " + e.Access);
			}
		}
	}
}
