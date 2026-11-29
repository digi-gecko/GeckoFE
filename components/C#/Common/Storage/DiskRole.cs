namespace GeckoFE;

public enum DiskRole
{
	Unassigned,
	Evidence,
	Destination,
	Boot
}

/// <summary>
/// Disk Imager's view of a disk, derived only from the access state Disk Tool approved:
/// read-only disks are evidence and online writable disks are destinations.
/// </summary>
public static class DiskRoles
{
	public static DiskRole Of(Disk disk, int bootNumber)
	{
		if (disk.Number == bootNumber)
		{
			return DiskRole.Boot;
		}
		if (disk.NoMedia)
		{
			return DiskRole.Unassigned;
		}
		if (disk.ReadOnly == true)
		{
			return DiskRole.Evidence;
		}
		return disk.ReadOnly == false && disk.Offline == false ? DiskRole.Destination : DiskRole.Unassigned;
	}
}
