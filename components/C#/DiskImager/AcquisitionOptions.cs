using System.Linq;

namespace GeckoFE;

/// <summary>What the examiner entered for one acquisition.</summary>
public sealed class AcquisitionOptions
{
	public const long DefaultSegmentSize = 8L * 1024 * 1024 * 1024;

	public const long MinimumSegmentSize = 128 * 1024;

	public const int MaximumFieldLength = 200;

	public const int MaximumNotesLength = 16000;

	public static readonly string[] Compressions = { "none", "fast", "balanced", "best" };

	/// <summary>Output volume root, for example "D:\".</summary>
	public string Root;

	public string ImageName;

	public string CaseNumber;

	public string EvidenceNumber;

	public string UniqueDescription;

	public string Examiner;

	public string Notes = "";

	public AcquisitionFormat Format = AcquisitionFormat.E01;

	/// <summary>"strict" stops on the first read error; "recovery" retries and zero-fills unreadable sectors.</summary>
	public string ReadPolicy = "strict";

	public string Compression = "balanced";

	public long SegmentSize = DefaultSegmentSize;

	public bool SingleFile;

	/// <summary>Re-read the whole source after the image is verified and compare its hashes (optional; doubles the time).</summary>
	public bool VerifySource;

	public void Validate()
	{
		Require.That(ReadPolicy == "strict" || ReadPolicy == "recovery", "Unsupported read policy.");
		Require.That(Compressions.Contains(Compression), "Unsupported compression level.");
		Require.That(SegmentSize >= MinimumSegmentSize, "Maximum segment size must be at least 128 KiB.");
		global::GeckoFE.ImageName.Validate(ImageName);
		string[] required = { CaseNumber, EvidenceNumber, UniqueDescription, Examiner };
		Require.That(required.All(value => !string.IsNullOrWhiteSpace(value)), "Case Number, Evidence Number, Unique Description, and Examiner are required.");
		Notes ??= "";
		Require.That(required.All(value => value.Length <= MaximumFieldLength) && Notes.Length <= MaximumNotesLength,
			"Metadata is too long (200 characters per required field; 16,000 for notes).");
		Require.That(required.Concat(new[] { Notes }).All(value => value.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0),
			"Use single-line metadata: E01 headers cannot store tabs or line breaks.");
	}
}
