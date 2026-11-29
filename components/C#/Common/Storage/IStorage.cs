using System.Collections.Generic;

namespace GeckoFE;

/// <summary>Disk inventory and access control; <see cref="DiskService"/> is the real implementation.</summary>
public interface IStorage
{
	/// <summary>Inspects every physical disk. Fast: no filesystem probes, WMI or boot-media search.</summary>
	List<Disk> List();

	Disk Get(int number);

	/// <summary>Sets the offline and/or read-only attributes and waits until they are confirmed.</summary>
	Disk Change(Disk expected, bool? offline, bool? readOnly);

	/// <summary>Physical disk numbers holding the volume mounted at a drive root such as "D:\".</summary>
	int[] Extents(string root);

	/// <summary>Identifies the GeckoFE boot disk; throws when it cannot be identified unambiguously.</summary>
	int BootDisk();

	/// <summary>
	/// Gives drive letters to the eligible data volumes on an online disk. Returns a note for each
	/// letter given on a read-only disk to a partition marked "no drive letter", for the log.
	/// </summary>
	List<string> AssignLetters(Disk expected);

	/// <summary>
	/// The guard: throws unless the inventory is exactly these disks, each in the access approved for it.
	/// With <paramref name="allowArrivals"/>, a newly connected disk is also accepted while it is offline and read-only.
	/// </summary>
	void Verify(List<DiskExpectation> expected, bool allowArrivals = false);
}
