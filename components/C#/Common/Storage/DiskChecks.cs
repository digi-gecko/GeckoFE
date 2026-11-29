namespace GeckoFE;

/// <summary>
/// The background checks of one disk, as geckodisk reports them: encryption (BitLocker and others,
/// from each partition's first sector), hidden areas (HPA/DCO, by read-only ATA commands) and the
/// disk's own health report (SMART or the NVMe health log). Nothing is mounted or changed.
/// </summary>
public sealed class DiskChecks
{
	public static readonly DiskChecks Scanning = new DiskChecks
	{
		Encryption = "Scanning...", BitLocker = "Scanning...", Hidden = "Scanning...", Health = "Scanning..."
	};

	/// <summary>Every encryption found ("BitLocker", "LUKS (Linux encryption)", ...), "Possibly encrypted", "None" or "Unknown".</summary>
	public string Encryption { get; init; } = "";

	/// <summary>Whether BitLocker is present: "Yes", "No" or "Unknown".</summary>
	public string BitLocker { get; init; } = "";

	/// <summary>Per-partition findings, one per line.</summary>
	public string EncryptionDetails { get; init; } = "";

	/// <summary>Short form for the disk list: "None", "HPA", "DCO", "HPA+DCO", "Unknown" (a supported check could not be read) or "n/a".</summary>
	public string Hidden { get; init; } = "";

	/// <summary>True when an HPA or DCO hides sectors.</summary>
	public bool HiddenFound { get; init; }

	/// <summary>One line on the hidden areas, or why they could not be checked.</summary>
	public string HiddenDetails { get; init; } = "";

	/// <summary>"OK", "Warning", "Failing" or "Unavailable".</summary>
	public string Health { get; init; } = "";

	public string HealthDetails { get; init; } = "";

	/// <summary>True when the disk reports damage: imaging with the Retry read policy is advisable.</summary>
	public bool HealthConcern => Health == "Warning" || Health == "Failing";

	public string DetailText =>
		"Encryption: " + Encryption + (EncryptionDetails == "" ? "" : "\n" + EncryptionDetails) +
		"\nHidden areas (HPA/DCO): " + HiddenDetails +
		"\nHealth: " + Health + (HealthDetails == "" ? "" : "\n" + HealthDetails);
}
