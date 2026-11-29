using System.Collections.Generic;

namespace GeckoFE;

/// <summary>The disk inventory and access state Disk Tool has approved.</summary>
public sealed class AccessSnapshot
{
	public int BootNumber;

	public List<Disk> Disks = new List<Disk>();
}
