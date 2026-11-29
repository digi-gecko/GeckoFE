using System;
using System.Collections.Generic;
using System.Linq;

namespace GeckoFE;

public enum AcquisitionFormat
{
	Raw,
	E01
}

/// <summary>
/// One acquisition's copy of the disk state Disk Tool approved, re-verified against the
/// hardware before and throughout the acquisition. Disk Imager never changes disk access.
/// </summary>
public sealed class AcquisitionSession
{
	private readonly IStorage storage;

	public AcquisitionSession(IStorage storage, AccessSnapshot snapshot)
	{
		this.storage = storage ?? throw new ArgumentNullException(nameof(storage));
		Require.That(snapshot != null && snapshot.Disks != null, "Disk Tool's snapshot is incomplete.");
		if (snapshot.Disks.Exists(d => d.Number == snapshot.BootNumber))
		{
			BootNumber = storage.BootDisk();
			Require.That(snapshot.BootNumber == BootNumber, "Disk Tool's boot identity does not match.");
		}
		else
		{
			// The boot media was removed (WinPE runs from RAM), so it can no longer be identified here;
			// Disk Tool checked its identity while it was present.
			BootNumber = snapshot.BootNumber;
		}
		Disks = snapshot.Disks;
		foreach (Disk disk in Disks)
		{
			Require.That(disk.Known, "Disk Tool's snapshot contains an unknown disk.");
			if (disk.Number == BootNumber || disk.NoMedia)
			{
				continue;
			}
			Disk actual = Current(disk);
			Require.That(actual.Offline == disk.Offline && actual.ReadOnly == disk.ReadOnly, "Disk access changed since Disk Tool's snapshot.");
			Require.That(RoleOf(disk) != DiskRole.Unassigned, "Disk " + disk.Number + " has an access state Disk Tool does not approve.");
		}
		CheckAll();
	}

	public string Id { get; } = Guid.NewGuid().ToString("N");

	public int BootNumber { get; }

	public List<Disk> Disks { get; }

	public Disk Destination { get; private set; }

	public DiskRole RoleOf(Disk disk) => DiskRoles.Of(disk, BootNumber);

	public Disk Current(Disk expected)
	{
		Disk actual = storage.Get(expected.Number);
		Require.SameDisk(expected, actual);
		return actual;
	}

	/// <summary>Fails unless the inventory, identities and every disk's role-defining access are unchanged.</summary>
	public void CheckAll()
	{
		storage.Verify(Inventory());
	}

	/// <summary>Every approved disk and the access its role needs; geckoimager checks the same list at every guard.</summary>
	public List<DiskExpectation> Inventory()
	{
		return Disks.Select(d => new DiskExpectation
		{
			Disk = d,
			Access = RoleOf(d) switch { DiskRole.Destination => DiskAccess.Writable, DiskRole.Evidence => DiskAccess.ReadOnly, DiskRole.Boot => DiskAccess.Boot, _ => DiskAccess.Any }
		}).ToList();
	}

	/// <summary>Selects the destination disk that holds the output volume.</summary>
	public void SelectDestination(string root)
	{
		int[] extents = storage.Extents(root);
		Require.That(extents.Length == 1, "Output must be on one physical disk.");
		Destination = Disks.Find(d => d.Number == extents[0] && RoleOf(d) == DiskRole.Destination);
		Require.That(Destination != null, "Mount the output disk read/write in Disk Tool first.");
		CheckDestination(root);
	}

	public void CheckDestination(string root)
	{
		Require.That(Destination != null, "Mount an output disk read/write in Disk Tool first.");
		Disk actual = Current(Destination);
		Require.That(actual.ReadOnly == false && actual.Offline == false, "Destination is not writable and online.");
		int[] extents = storage.Extents(root);
		Require.That(extents.Length == 1 && extents[0] == Destination.Number && extents[0] != BootNumber, "Output volume is not exclusively on the designated destination.");
	}

	/// <summary>Confirms the source is protected and the destination filesystem has room for the image.</summary>
	public Disk Preflight(int sourceNumber, AcquisitionFormat format, long freeSpace, string fileSystem, long? streamSize = null)
	{
		Disk source = Disks.Find(d => d.Number == sourceNumber && RoleOf(d) == DiskRole.Evidence && !d.NoMedia);
		Require.That(source != null, "The selected source must be read-only and separate from output and boot media.");
		Require.That((source.SectorSize == 512 || source.SectorSize == 4096) && source.Size % source.SectorSize == 0,
			"Acquisition requires a 512- or 4096-byte logical sector size and a source size that is an exact number of sectors.");
		Require.That(Current(source).ReadOnly == true, "Source protection is not confirmed.");
		Require.That(fileSystem == "NTFS" || fileSystem == "exFAT", "Use an NTFS or exFAT destination. FAT32 and network destinations are unsupported.");
		long bytes = streamSize ?? source.Size;
		Require.That(bytes > 0 && bytes <= source.Size && bytes % source.SectorSize == 0, "Invalid acquisition stream size.");
		long reserve = 64L * 1024 * 1024;
		if (format == AcquisitionFormat.E01)
		{
			// One 4-byte table entry (plus mirror and headers) per 32 KiB chunk (geckoimager's E01
			// chunk size, whatever the sector size), rounded generously.
			const long chunk = 32 * 1024;
			long chunks = bytes / chunk + (bytes % chunk != 0 ? 1 : 0);
			reserve += chunks * 64;
		}
		Require.That(freeSpace >= bytes && freeSpace - bytes >= reserve,
			"Insufficient destination space (image size plus " + (format == AcquisitionFormat.E01 ? "estimated E01 metadata and 64 MiB reserve" : "64 MiB reserve") + " required).");
		return source;
	}
}
