using System.Text.Json.Serialization;

namespace GeckoFE;

/// <summary>One physical disk as inspected through its \\.\PhysicalDriveN handle.</summary>
public sealed class Disk
{
	public int Number;

	public string Model = "";

	public string Serial = "";

	public string Bus = "";

	/// <summary>A hash of the device-ID descriptor, or of model and serial when no descriptor exists.</summary>
	public string Identity = "";

	/// <summary>Why inspection failed; empty when the disk was inspected successfully.</summary>
	public string Error = "";

	public long Size;

	public int SectorSize;

	public bool? Offline;

	public bool? ReadOnly;

	/// <summary>A card reader or similar device with no medium inserted.</summary>
	public bool NoMedia;

	/// <summary>Drive roots of volumes that have extents on this disk.</summary>
	public string[] Volumes = new string[0];

	[JsonIgnore]
	public bool Known => Error == "" && Identity != "" &&
		(NoMedia || (Size > 0 && SectorSize > 0 && Offline.HasValue && ReadOnly.HasValue));

	[JsonIgnore]
	public bool Removable => Bus == "USB" || Bus == "SD" || Bus == "MMC";

	[JsonIgnore]
	public string Description => "Disk " + Number + " | " + Model + " | serial " + (Serial == "" ? "unavailable" : Serial) + " | " + Identity;

	[JsonIgnore]
	public string AccessText => NoMedia ? "No media" : !Known ? "Unknown"
		: (ReadOnly == true ? "Read-only" : "Read/write") + (Offline == true ? " / offline" : " / mounted");

	[JsonIgnore]
	public string CapacityText => Size > 0 || NoMedia ? (Size / 1073741824.0).ToString("N1") + " GiB" : "Unknown";
}
