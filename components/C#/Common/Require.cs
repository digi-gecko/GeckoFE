using System;
using System.Collections.Generic;
using System.Linq;

namespace GeckoFE;

/// <summary>Precondition checks that stop an operation with a user-facing message.</summary>
public static class Require
{
	public static void That(bool condition, string message)
	{
		if (!condition)
		{
			throw new InvalidOperationException(message);
		}
	}

	/// <summary>Fails if any of the given disks changed between the displayed snapshot and the lease snapshot.</summary>
	public static void Unchanged(AccessSnapshot displayed, AccessSnapshot current, IEnumerable<int> numbers)
	{
		That(displayed != null && current != null && displayed.BootNumber == current.BootNumber, "A disk was connected or disconnected. Press Refresh in Disk Tool, check the disks, then try again.");
		foreach (int number in numbers.Distinct())
		{
			Disk before = displayed.Disks.Find(d => d.Number == number);
			Disk after = current.Disks.Find(d => d.Number == number);
			That(before != null && after != null, "A selected disk disappeared. Refresh before acquisition.");
			SameDisk(before, after);
			That(before.ReadOnly == after.ReadOnly && before.Offline == after.Offline, "Selected disk access changed. Refresh before acquisition.");
		}
	}

	/// <summary>Fails unless <paramref name="actual"/> is the same physical device as <paramref name="expected"/>.</summary>
	public static void SameDisk(Disk expected, Disk actual)
	{
		That(actual != null && actual.Known && expected.Identity != "" && expected.Number == actual.Number &&
			expected.Identity == actual.Identity && expected.Size == actual.Size && expected.SectorSize == actual.SectorSize,
			"Disk identity or status changed. Refresh and check the device: " + expected.Description);
	}
}
