using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace GeckoFE;

/// <summary>The outcome shown to the examiner; the full record is geckoimager's report file.</summary>
public sealed class AcquisitionResult
{
	public bool SourceMatched;

	public string ImagePath;

	public string ReportPath;

	/// <summary>The source re-read's outcome ("MATCH - ...", "DIFFERENT - ..."), or null when not requested.</summary>
	public string SourceRecheck;

	/// <summary>What the source reported before it was read (hidden areas, health), or null.</summary>
	public BackendSourceChecks SourceChecks;

	/// <summary>Hashes of the data as it was read from the source.</summary>
	public BackendHashes AcquisitionHashes;

	/// <summary>Hashes of the finished image, re-read from the destination disk.</summary>
	public BackendHashes VerificationHashes;

	public long Bytes;

	/// <summary>geckoimager's start and end times (ISO 8601), for the duration shown.</summary>
	public string Started, Ended;

	/// <summary>Every image file written (more than one for a segmented E01).</summary>
	public string[] Files;
}

/// <summary>Validates an acquisition against the approved disk state and runs geckoimager under continuous checks.</summary>
public static class FlatWorkflow
{
	/// <param name="managerCheck">Disk Tool's lease check, called before starting and at every backend safety request.</param>
	public static AcquisitionResult Run(IStorage storage, AccessSnapshot snapshot, int sourceNumber, AcquisitionOptions options,
		CancellationToken cancel, System.Action<long, long, string> progress, System.Action managerCheck, BitLockerSource bitLocker = null)
	{
		options.Validate();
		Require.That(File.Exists(GoAcquisition.ExecutablePath), "geckoimager.exe is missing. Rebuild and deploy the acquisition backend.");
		managerCheck();
		AcquisitionSession session = new AcquisitionSession(storage, Json.Clone(snapshot));
		session.SelectDestination(options.Root);
		DriveInfo drive = new DriveInfo(options.Root);
		Disk source = session.Preflight(sourceNumber, options.Format, drive.AvailableFreeSpace, drive.DriveFormat, bitLocker?.size);
		if (bitLocker != null)
		{
			Require.That(bitLocker.offset >= 0 && bitLocker.size > 0 && bitLocker.offset <= source.Size - bitLocker.size &&
				bitLocker.size % source.SectorSize == 0 && options.ReadPolicy == "strict",
				"BitLocker acquisition requires valid partition geometry and Strict reads.");
		}
		string directory = Path.Combine(options.Root, options.ImageName);
		Require.That(!Directory.Exists(directory) && !File.Exists(directory), "An output folder or file with this image name already exists. Choose another name.");
		cancel.ThrowIfCancellationRequested();
		bool e01 = options.Format == AcquisitionFormat.E01;
		// geckoimager checks the disks itself at every guard (inventory, source protection, destination
		// mapping); each guard request it sends also confirms Disk Tool's lease here.
		BackendResult result = GoAcquisition.Run(new BackendRequest
		{
			bitLocker = bitLocker,
			sourcePath = @"\\.\PhysicalDrive" + source.Number,
			source = BackendDevice.From(source),
			destination = BackendDevice.From(session.Destination),
			bootDisk = session.BootNumber,
			inventory = session.Inventory(),
			outputRoot = Path.GetFullPath(options.Root),
			imageName = options.ImageName,
			format = e01 ? "E01" : "RAW",
			readPolicy = options.ReadPolicy,
			compression = e01 ? options.Compression : "none",
			segmentSize = e01 ? options.SegmentSize : AcquisitionOptions.DefaultSegmentSize,
			singleFile = e01 && options.SingleFile,
			sessionId = session.Id,
			caseNumber = options.CaseNumber,
			evidenceNumber = options.EvidenceNumber,
			uniqueDescription = options.UniqueDescription,
			examiner = options.Examiner,
			notes = options.Notes,
			fallbackReportDir = Paths.FallbackReports,
			verifySource = options.VerifySource
		}, cancel, managerCheck, (bytes, total, phase) => progress(bytes, total, "Disk " + source.Number + " - " + phase));
		return new AcquisitionResult
		{
			SourceMatched = result.sourceMatched, ImagePath = result.files[0], ReportPath = result.reportPath,
			SourceRecheck = result.sourceRecheck, SourceChecks = result.sourceChecks,
			AcquisitionHashes = result.streamHashes, VerificationHashes = result.imageHashes, Bytes = result.bytes,
			Started = result.started, Ended = result.ended, Files = result.files
		};
	}
}
