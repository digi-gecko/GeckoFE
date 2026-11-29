namespace GeckoFE;

// Wire types for geckoimager's line-delimited JSON protocol (components\Go\imager).
// Field names match the Go JSON tags; the serializer matches names case-insensitively.

public sealed class BackendDevice
{
	public int number;
	public string identity;
	public string model;
	public string serial;
	public long size;
	public int sectorSize;

	public static BackendDevice From(Disk disk)
	{
		return new BackendDevice { number = disk.Number, identity = disk.Identity, model = disk.Model, serial = disk.Serial, size = disk.Size, sectorSize = disk.SectorSize };
	}
}

public sealed class BackendRequest
{
	public BitLockerSource bitLocker;
	[System.Text.Json.Serialization.JsonIgnore]
	public long StreamSize => bitLocker?.size ?? source.size;
	public int protocol = 1;
	public string sourceMode = "physical";
	public string sourcePath;
	public BackendDevice source;
	public BackendDevice destination;
	public int bootDisk;
	/// <summary>Every approved disk and the access it must keep; geckoimager checks it at every guard.</summary>
	public System.Collections.Generic.List<DiskExpectation> inventory;
	public string outputRoot;
	public string imageName;
	public string format;
	public string readPolicy = "strict";
	public string compression = "balanced";
	public long segmentSize = AcquisitionOptions.DefaultSegmentSize;
	public bool singleFile;
	public string sessionId;
	public string caseNumber;
	public string evidenceNumber;
	public string uniqueDescription;
	public string examiner;
	public string notes;
	/// <summary>Where geckoimager writes the final report if the output directory cannot be reached.</summary>
	public string fallbackReportDir;
	/// <summary>Re-read the source after verification and compare its hashes.</summary>
	public bool verifySource;
	/// <summary>"verify" checks the image at <see cref="imagePath"/> instead of acquiring (see <see cref="GoVerification"/>).</summary>
	public string mode;
	public string imagePath;
}

public sealed class BackendSourceChecks
{
	public string hiddenAreas;
	public bool hiddenFound;
	public string health;
	public string healthDetails;
}

/// <summary>geckoimager's result for mode "verify".</summary>
public sealed class BackendVerification
{
	public string image;
	public string format;
	public long bytes;
	public int sectorSize;
	public BackendHashes computed;
	public BackendHashes stored;
	public bool? storedMatch;
	public string report;
	public BackendHashes reportHashes;
	public bool? reportMatch;
	public ulong substitutedSectors;
	public System.Collections.Generic.Dictionary<string, string> metadata;
	public bool verified;
	public string error;
}

public sealed class BackendHashes
{
	public string MD5;
	public string SHA1;
	public string SHA256;
}

public sealed class RecoveredRange
{
	public ulong Start;
	public ulong Count;
}

public sealed class BackendResult
{
	public string state;
	public string started;
	public string ended;
	public long bytes;
	public long expectedBytes;
	public BackendHashes streamHashes;
	public BackendHashes imageHashes;
	public RecoveredRange[] recovery;
	public long? readErrorAt;
	public long readErrorLength;
	public bool verified;
	public bool sourceMatched;
	public string reportPath;
	public string fallbackReport;
	public string[] files;
	public BackendSourceChecks sourceChecks;
	public string sourceRecheck;
	public BackendHashes recheckHashes;
	public string error;
}

/// <summary>geckoimager process exit codes (cmd\geckoimager\main.go).</summary>
public static class BackendExit
{
	public const int Verified = 0;
	public const int Failed = 1;
	public const int Interrupted = 2;
	public const int Recovered = 3;
	public const int SafetyStopped = 4;
}
