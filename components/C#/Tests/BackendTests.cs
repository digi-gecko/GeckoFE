using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using static GeckoFE.Tests.TestRunner;

namespace GeckoFE.Tests;

/// <summary>
/// Disk Imager against the real geckoimager (file-test mode) and against this executable acting
/// as a scripted fake backend (protocol fixture), which exercises the physical-mode safety protocol.
/// </summary>
internal static class BackendTests
{
	public const string FixtureVariable = "GECKOFE_TEST_PROTOCOL_FIXTURE";

	private const string ExpectOptionsVariable = "GECKOFE_TEST_EXPECT_OPTIONS";

	private static string root;

	private static string backend;

	/// <summary>This test program's executable (the apphost, not GeckoFE.Tests.dll), run as the scripted fake backend.</summary>
	private static string Self => Environment.ProcessPath;

	public static void Run(string geckoimager, string workRoot)
	{
		backend = geckoimager;
		root = workRoot;
		Test("RAW real backend, exact bytes and Unicode metadata", () => RoundTrip("RAW"));
		Test("E01 real backend, three source hashes and report layout", () => RoundTrip("E01"));
		Test("Real backend re-reads the source when asked and reports a match", SourceRecheck);
		Test("Real backend verifies existing E01 and RAW images against their records", VerifyExisting);
		Test("Existing output retained", Collision);
		Test("Pre-cancelled acquisition creates no output", PreCancelled);
		Test("Real backend cancel still writes an INTERRUPTED report", CancelRealBackend);
		Test("Missing backend fails explicitly", () => MustFail(() => GoAcquisition.Run(Request(), CancellationToken.None, () => { }, (n, t, p) => { }, Path.Combine(root, "missing.exe"), true), "backend is missing"));
		Test("Synthetic mode requires explicit opt-in", () => MustFail(() => GoAcquisition.Run(Request(), CancellationToken.None, () => { }, (n, t, p) => { }, backend), "explicitly enabled"));
		Test("All E01 compression modes and segment settings reach the real backend", E01Options);
		Test("UI defaults and busy-state policy", UiPolicy);
		Test("Controller approvals and normal terminal result", () => Fixture("success", fail: false));
		Test("Recovery remains a distinct non-source-matched outcome", () => Fixture("recovery", fail: false, policy: "recovery"));
		foreach (string mode in new[] { "bad-protocol", "unknown", "no-result", "bad-progress", "bad-hash", "bad-size", "bad-flags", "bad-range", "partial-path", "late-event", "failure-exit", "hang-after-result" })
		{
			Test("Fail closed: " + mode, () => Fixture(mode, fail: true));
		}
		Test("A failed guard is answered, and reported as a safety stop with the report path", GuardFailureIsSafetyStop);
		Test("A safety stop whose report went to the fallback folder names that report", RemovedDestinationNamesFallbackReport);
		Test("A failed guard fails the acquisition even if the backend claims success", () => Fixture("success", fail: true, rejectGuard: true));
		Test("Cancel reaches the child; a later guard request is not answered", CancelActive);
		Test("Workflow rejects inventory changes before backend startup", WorkflowProtection);
		Test("Workflow sends the approved inventory to geckoimager and checks the lease at every guard", () => Workflow());
		Test("Workflow forwards selected E01 options", () => Workflow("E01", "best", 2L << 30, true));
		Test("Workflow forwards segmented E01 options", () => Workflow("E01", "fast", 1L << 30, false));
		Test("RAW ignores retained E01 selections", () => Workflow("RAW", "best", 2L << 30, true));
	}

	private static BackendRequest Request(string format = "RAW")
	{
		string path = Path.Combine(root, "source.bin");
		if (!File.Exists(path))
		{
			byte[] bytes = new byte[1048576 + 512];
			new Random(42).NextBytes(bytes);
			File.WriteAllBytes(path, bytes);
		}
		return new BackendRequest
		{
			sourceMode = "file-test", sourcePath = path,
			source = new BackendDevice { size = new FileInfo(path).Length, sectorSize = 512 },
			outputRoot = root, imageName = "image-" + Guid.NewGuid().ToString("N"),
			format = format, sessionId = "synthetic-session", caseNumber = "CASE-42",
			evidenceNumber = "ITEM-1", uniqueDescription = "Unicode: é Ω 漢",
			examiner = "Test examiner", notes = "Synthetic integration fixture - not evidence"
		};
	}

	private static string Sha(HashAlgorithm algorithm, byte[] data)
	{
		using (algorithm)
		{
			return Hex.Of(algorithm.ComputeHash(data));
		}
	}

	private static void RoundTrip(string format)
	{
		BackendRequest q = Request(format);
		int progress = 0;
		BackendResult result = GoAcquisition.Run(q, CancellationToken.None, () => { }, (n, total, phase) => progress++, backend, true);
		Check(result.verified && result.sourceMatched && result.bytes == q.source.size && progress >= 3, "Incomplete result");
		byte[] source = File.ReadAllBytes(q.sourcePath);
		Check(result.imageHashes.MD5 == Sha(MD5.Create(), source), "MD5 differs");
		Check(result.imageHashes.SHA1 == Sha(SHA1.Create(), source), "SHA1 differs");
		Check(result.imageHashes.SHA256 == Sha(SHA256.Create(), source), "SHA256 differs");
		if (format == "RAW")
		{
			Check(source.SequenceEqual(File.ReadAllBytes(result.files[0])), "RAW bytes differ");
		}
		string report = File.ReadAllText(result.reportPath);
		Check(report.Contains(q.uniqueDescription), "Unicode metadata changed in protocol");
		Check(report.StartsWith("GeckoFE Imager - Acquisition Report\r\n===================================\r\n"), "Incorrect report title");
		Check(report.Contains("Session ID:              synthetic-session\r\n\r\nCase Details\r\n------------\r\nCase Number:"), "Incorrect report layout");
		Check(report.Contains("Read-back:               MATCH - image re-read from the destination disk"), "Read-back line missing");
		if (format == "E01")
		{
			Check(report.Contains("Maximum Segment Size:    8589934592"), "Incorrect segment default");
		}
	}

	private static void SourceRecheck()
	{
		BackendRequest q = Request("E01");
		q.verifySource = true;
		bool rehashed = false;
		BackendResult result = GoAcquisition.Run(q, CancellationToken.None, () => { }, (n, total, phase) => rehashed |= phase == "Rehashing", backend, true);
		Check(result.verified && rehashed && result.sourceRecheck.StartsWith("MATCH") && result.recheckHashes.SHA256 == result.streamHashes.SHA256, "Source not re-read: " + result.sourceRecheck);
		Check(File.ReadAllText(result.reportPath).Contains("Source Re-read:          MATCH"), "Re-read missing from the report");
	}

	private static void VerifyExisting()
	{
		foreach (string format in new[] { "E01", "RAW" })
		{
			BackendRequest q = Request(format);
			BackendResult acquired = GoAcquisition.Run(q, CancellationToken.None, () => { }, (n, t, p) => { }, backend, true);
			long last = 0;
			BackendVerification v = GoVerification.Run(acquired.files[0], CancellationToken.None, (done, total) => last = done, backend);
			Check(v.verified && v.reportMatch == true && v.computed.SHA256 == acquired.streamHashes.SHA256 && last == q.source.size, format + " image not verified: " + v.error);
			Check(format == "RAW" ? v.storedMatch == null : v.storedMatch == true && v.metadata["c"] == "CASE-42", format + " stored hashes or metadata wrong");
			string text = GoVerification.Describe(v);
			Check(text.Contains("VERIFIED - every recorded hash matches") && text.Contains(acquired.streamHashes.SHA256), "Verification text: " + text);
			// A report whose hashes differ fails verification.
			File.WriteAllText(acquired.reportPath, File.ReadAllText(acquired.reportPath).Replace(acquired.streamHashes.SHA256, new string('0', 64)));
			v = GoVerification.Run(acquired.files[0], CancellationToken.None, (done, total) => { }, backend);
			Check(!v.verified && v.reportMatch == false && GoVerification.Describe(v).Contains("DIFFERENT - the image does not match its acquisition report"), format + " mismatch not reported");
		}
	}

	private static void Collision()
	{
		BackendRequest q = Request();
		string directory = Path.Combine(root, q.imageName);
		Directory.CreateDirectory(directory);
		string marker = Path.Combine(directory, "keep");
		File.WriteAllText(marker, "unchanged");
		MustFail(() => GoAcquisition.Run(q, CancellationToken.None, () => { }, (n, t, p) => { }, backend, true), "create new acquisition directory");
		Check(File.ReadAllText(marker) == "unchanged", "Collision changed existing output");
	}

	private static void PreCancelled()
	{
		BackendRequest q = Request();
		using CancellationTokenSource cancel = new CancellationTokenSource();
		cancel.Cancel();
		MustFail(() => GoAcquisition.Run(q, cancel.Token, () => { }, (n, t, p) => { }, backend, true));
		Check(!Directory.Exists(Path.Combine(root, q.imageName)), "Cancelled request wrote output");
	}

	private static void CancelRealBackend()
	{
		BackendRequest q = Request();
		q.sourcePath = Path.Combine(root, "cancel-source.bin");
		q.source.size = 64L * 1024 * 1024;
		using (FileStream f = File.Create(q.sourcePath))
		{
			f.SetLength(q.source.size);
		}
		using CancellationTokenSource cancel = new CancellationTokenSource();
		MustFail(() => GoAcquisition.Run(q, cancel.Token, () => { }, (n, t, p) => cancel.Cancel(), backend, true), "Report: ");
		string directory = Path.Combine(q.outputRoot, q.imageName);
		Check(!File.Exists(Path.Combine(directory, q.imageName + ".raw")), "Cancelled acquisition was promoted");
		string report = Path.Combine(directory, q.imageName + ".txt");
		Check(File.Exists(report) && File.ReadAllText(report).Contains("INTERRUPTED - NOT VERIFIED"), "Cancelled acquisition has no INTERRUPTED report");
	}

	private static void E01Options()
	{
		foreach (string compression in AcquisitionOptions.Compressions)
		{
			foreach (bool single in new[] { false, true })
			{
				BackendRequest q = Request("E01");
				q.compression = compression;
				q.segmentSize = 256 * 1024;
				q.singleFile = single;
				BackendResult result = GoAcquisition.Run(q, CancellationToken.None, () => { }, (n, t, p) => { }, backend, true);
				Check(result.verified && result.sourceMatched && result.imageHashes.SHA256 == Hex.Sha256(File.ReadAllBytes(q.sourcePath)), "E01 options changed acquired data");
				Check(single ? result.files.Length == 1 : result.files.Length > 1, "Single-file/segmented selection ignored");
				if (!single)
				{
					Check(result.files.All(path => new FileInfo(path).Length <= q.segmentSize), "Maximum segment size exceeded");
				}
				string report = File.ReadAllText(result.reportPath);
				Check(report.Contains("Compression:             " + compression) &&
					report.Contains("Maximum Segment Size:    " + (single ? "Single file" : "262144 bytes")), "Selected options missing from report");
			}
		}
	}

	private static void UiPolicy()
	{
		using ImagerForm form = new ImagerForm(preview: true);
		Check(form.readPolicy.SelectedIndex == 0 && form.readPolicy.Items.Count == 2 && form.readPolicy.Enabled, "Read policy does not default to strict");
		Check(form.imageFormat.Items.Cast<string>().SequenceEqual(new[] { "E01", "RAW" }), "Format choices differ");
		Check(form.compression.Items.Cast<string>().SequenceEqual(new[] { "None", "Fast", "Balanced", "Best" }) && (string)form.compression.SelectedItem == "Balanced", "Compression choices/default differ");
		Check(form.segmentSize.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(new[] { "1 GiB", "2 GiB", "4 GiB", "8 GiB", "16 GiB", "32 GiB", "Single-file Flat E01" }) &&
			form.segmentSize.SelectedItem.ToString() == "8 GiB", "Segment choices/default differ");
		long[] bytes = { 1L << 30, 2L << 30, 4L << 30, 8L << 30, 16L << 30, 32L << 30, 0 };
		for (int i = 0; i < bytes.Length; i++)
		{
			ImagerForm.SegmentChoice choice = (ImagerForm.SegmentChoice)form.segmentSize.Items[i];
			Check(choice.Bytes == bytes[i] && choice.SingleFile == (i == 6), "Segment byte/single-file mapping differs");
		}
		form.compression.SelectedItem = "Best";
		form.segmentSize.SelectedIndex = 6;
		form.imageFormat.SelectedItem = "RAW";
		Check(!form.compression.Enabled && !form.segmentSize.Enabled && form.readPolicy.Enabled, "RAW permits E01-only settings");
		form.imageFormat.SelectedItem = "E01";
		Check(form.compression.Enabled && form.segmentSize.Enabled && (string)form.compression.SelectedItem == "Best" && form.segmentSize.SelectedIndex == 6, "Switching formats loses E01 settings");
		form.busy = true;
		form.UpdateButtons();
		Check(!form.readPolicy.Enabled && !form.imageFormat.Enabled && !form.compression.Enabled && !form.segmentSize.Enabled, "Busy acquisition permits option changes");
	}

	private static void WithFixture(string mode, Action body)
	{
		Environment.SetEnvironmentVariable(FixtureVariable, mode);
		try
		{
			body();
		}
		finally
		{
			Environment.SetEnvironmentVariable(FixtureVariable, null);
		}
	}

	private static BackendRequest PhysicalRequest(string policy = "strict")
	{
		BackendRequest q = Request();
		q.sourceMode = "physical";
		q.readPolicy = policy;
		return q;
	}

	private static void Fixture(string mode, bool fail, string policy = "strict", bool rejectGuard = false)
	{
		BackendRequest q = PhysicalRequest(mode == "bad-range" ? "recovery" : policy);
		int checks = 0;
		WithFixture(mode, () =>
		{
			Action run = () =>
			{
				BackendResult r = GoAcquisition.Run(q, CancellationToken.None, () =>
				{
					checks++;
					if (rejectGuard && checks == 3)
					{
						throw new InvalidOperationException("synthetic inventory rejection");
					}
				}, (n, t, p) => { }, Self);
				Check(r.sourceMatched == (mode != "recovery"), "Recovery source-match flag changed");
			};
			if (fail)
			{
				MustFail(run, mode == "bad-range" ? "invalid recovered sector ranges" : rejectGuard ? "disk safety check" : null);
			}
			else
			{
				run();
			}
		});
		Check(checks >= 2, "Controller guard was not invoked");
	}

	private static void GuardFailureIsSafetyStop()
	{
		int checks = 0;
		WithFixture("safety", () => MustFail(() => GoAcquisition.Run(PhysicalRequest(), CancellationToken.None, () =>
		{
			if (++checks == 3)
			{
				throw new InvalidOperationException("synthetic protection loss");
			}
		}, (n, t, p) => { }, Self), "Acquisition stopped by a disk safety check: synthetic protection loss Report: "));
	}

	private static void RemovedDestinationNamesFallbackReport()
	{
		int checks = 0;
		WithFixture("safety-fallback", () => MustFail(() => GoAcquisition.Run(PhysicalRequest(), CancellationToken.None, () =>
		{
			if (++checks == 3)
			{
				throw new InvalidOperationException("synthetic destination removal");
			}
		}, (n, t, p) => { }, Self), "the report was saved to X:\\Windows\\Temp\\GeckoFE Reports\\fixture.txt on the boot drive"));
	}

	private static void CancelActive()
	{
		using CancellationTokenSource cancel = new CancellationTokenSource();
		int checks = 0;
		WithFixture("cancel", () => MustFail(() => GoAcquisition.Run(PhysicalRequest(), cancel.Token, () => checks++, (n, t, p) => cancel.Cancel(), Self), "Acquisition interrupted"));
		Check(checks == 2, "The guard sent after cancel must not be answered (" + checks + " checks)");
	}

	private sealed class InventoryStorage : IStorage
	{
		private readonly List<Disk> disks;
		public int Verifies;
		public InventoryStorage(List<Disk> disks) { this.disks = disks; }
		public List<Disk> List() => disks.Select(Json.Clone).ToList();
		public Disk Get(int number) => Json.Clone(disks.Find(d => d.Number == number));
		public int BootDisk() => 0;
		public int[] Extents(string path) => new[] { 2 };
		public Disk Change(Disk d, bool? offline, bool? readOnly) => throw new InvalidOperationException("Unexpected mutation");
		public List<string> AssignLetters(Disk d) => throw new InvalidOperationException("Unexpected mutation");
		public void Verify(List<DiskExpectation> expected, bool allowArrivals = false) { Verifies++; TestGuard.Verify(List(), expected, allowArrivals); }
	}

	private static AccessSnapshot Snapshot(out Disk source)
	{
		source = new Disk { Number = 1, Identity = "source", Size = 4096, SectorSize = 512, ReadOnly = true, Offline = false };
		Disk destination = new Disk { Number = 2, Identity = "destination", Size = 1000000000, SectorSize = 512, ReadOnly = false, Offline = false };
		Disk boot = new Disk { Number = 0, Identity = "boot", Size = 1000000, SectorSize = 512, ReadOnly = false, Offline = false };
		return new AccessSnapshot { BootNumber = 0, Disks = new List<Disk> { boot, source, destination } };
	}

	private static void WorkflowProtection()
	{
		AccessSnapshot displayed = Snapshot(out Disk source);
		AccessSnapshot changed = Json.Clone(displayed);
		changed.Disks[1].Identity = "replaced";
		MustFail(() => Require.Unchanged(displayed, changed, new[] { 1, 2 }), "identity");
		AcquisitionSession session = new AcquisitionSession(new InventoryStorage(displayed.Disks), Json.Clone(displayed));
		source.ReadOnly = false;
		MustFail(() => session.CheckAll(), "protection");
	}

	private static void Workflow(string format = "RAW", string compression = "balanced", long segmentBytes = AcquisitionOptions.DefaultSegmentSize, bool singleFile = false)
	{
		string executable = GoAcquisition.ExecutablePath;
		Check(!File.Exists(executable), "Test output unexpectedly contains geckoimager.exe; refusing to overwrite it");
		File.Copy(Self, executable);
		bool e01 = format == "E01";
		Environment.SetEnvironmentVariable(ExpectOptionsVariable, Json.Serialize(new BackendRequest
		{
			format = format, compression = e01 ? compression : "none", segmentSize = e01 ? segmentBytes : AcquisitionOptions.DefaultSegmentSize, singleFile = e01 && singleFile,
			inventory = new List<DiskExpectation>
			{
				new DiskExpectation { Disk = new Disk { Number = 0 }, Access = DiskAccess.Boot },
				new DiskExpectation { Disk = new Disk { Number = 1 }, Access = DiskAccess.ReadOnly },
				new DiskExpectation { Disk = new Disk { Number = 2 }, Access = DiskAccess.Writable }
			}
		}));
		try
		{
			AccessSnapshot snapshot = Snapshot(out Disk source);
			InventoryStorage storage = new InventoryStorage(snapshot.Disks);
			int leaseChecks = 0;
			AcquisitionOptions options = new AcquisitionOptions
			{
				Root = root, ImageName = "workflow-" + Guid.NewGuid().ToString("N"), CaseNumber = "case", EvidenceNumber = "evidence",
				UniqueDescription = "Synthetic fixture", Examiner = "tester", Format = e01 ? AcquisitionFormat.E01 : AcquisitionFormat.Raw,
				Compression = compression, SegmentSize = segmentBytes, SingleFile = singleFile
			};
			WithFixture("success", () =>
			{
				AcquisitionResult result = FlatWorkflow.Run(storage, snapshot, 1, options, CancellationToken.None, (n, t, phase) => { }, () => leaseChecks++);
				Check(result.SourceMatched && File.Exists(result.ReportPath), "Workflow failed to map the verified result");
			});
			Check(storage.Verifies >= 1 && leaseChecks >= 2, "Missing controller checks (" + storage.Verifies + " inventory, " + leaseChecks + " lease)");
		}
		finally
		{
			Environment.SetEnvironmentVariable(ExpectOptionsVariable, null);
			File.Delete(executable);
		}
	}

	/// <summary>The scripted fake backend; runs when <see cref="FixtureVariable"/> names a mode.</summary>
	public static int ProtocolFixture(string mode)
	{
		// Like geckoimager, ignore the byte-order mark .NET writes when the parent console uses UTF-8.
		BackendRequest q = Json.Deserialize<BackendRequest>((Console.ReadLine() ?? "").TrimStart('﻿'));
		string expectedJson = Environment.GetEnvironmentVariable(ExpectOptionsVariable);
		if (expectedJson != null)
		{
			BackendRequest expected = Json.Deserialize<BackendRequest>(expectedJson);
			if (q.format != expected.format || q.compression != expected.compression || q.segmentSize != expected.segmentSize || q.singleFile != expected.singleFile ||
				q.inventory == null || !q.inventory.Select(e => e.Disk.Number + e.Access).SequenceEqual(expected.inventory.Select(e => e.Disk.Number + e.Access)))
			{
				Console.WriteLine("{\"protocol\":1,\"type\":\"error\",\"error\":\"Workflow options do not match selection\"}");
				return BackendExit.Failed;
			}
		}
		Console.WriteLine(Json.Serialize(new { protocol = 1, type = "guard", id = 1 }));
		if (Console.ReadLine() == null)
		{
			return BackendExit.Failed;
		}
		switch (mode)
		{
		case "bad-protocol": Console.WriteLine("{\"protocol\":99,\"type\":\"progress\"}"); return BackendExit.Failed;
		case "unknown": Console.WriteLine("{\"protocol\":1,\"type\":\"unexpected\"}"); return BackendExit.Failed;
		case "no-result": return BackendExit.Verified;
		case "bad-progress": Console.WriteLine(Json.Serialize(new { protocol = 1, type = "progress", phase = "Acquiring", bytes = 0, total = q.source.size + 1 })); return BackendExit.Failed;
		}
		Console.WriteLine(Json.Serialize(new { protocol = 1, type = "progress", phase = "Acquiring", bytes = 0, total = q.source.size }));
		string directory = Path.Combine(q.outputRoot, q.imageName);
		Directory.CreateDirectory(directory);
		string report = Path.Combine(directory, q.imageName + ".txt");
		File.WriteAllText(report, "Synthetic protocol fixture only");
		if (mode == "cancel")
		{
			// The client cancels on progress; a guard sent now must be left unanswered.
			Console.WriteLine(Json.Serialize(new { protocol = 1, type = "guard", id = 2 }));
			string command = Console.ReadLine();
			if (command == null || !command.Contains("cancel"))
			{
				return BackendExit.Failed;
			}
			Console.WriteLine(Json.Serialize(new { protocol = 1, type = "result", result = new BackendResult { state = "Interrupted", error = "synthetic cancellation", reportPath = report }, error = "synthetic cancellation" }));
			return BackendExit.Interrupted;
		}
		Console.WriteLine(Json.Serialize(new { protocol = 1, type = "guard", id = 2 }));
		if (Console.ReadLine() == null)
		{
			return BackendExit.Failed;
		}
		Console.WriteLine(Json.Serialize(new { protocol = 1, type = "guard", id = 3 }));
		string answer = Console.ReadLine();
		if (answer == null)
		{
			return BackendExit.Failed;
		}
		if (mode == "safety" || mode == "safety-fallback")
		{
			if (!answer.Contains("\"ok\":false"))
			{
				return BackendExit.Failed;
			}
			string fallback = mode == "safety-fallback" ? "X:\\Windows\\Temp\\GeckoFE Reports\\fixture.txt" : null;
			Console.WriteLine(Json.Serialize(new { protocol = 1, type = "result", result = new BackendResult { state = "SafetyStop", error = "controller rejected disk safety check", reportPath = report, fallbackReport = fallback }, error = "controller rejected disk safety check" }));
			return BackendExit.SafetyStopped;
		}
		string image = Path.Combine(directory, q.imageName + (mode == "partial-path" ? ".partial.raw" : q.format == "E01" ? ".E01" : ".raw"));
		File.WriteAllText(image, "Synthetic protocol fixture only");
		BackendHashes hashes = new BackendHashes { MD5 = new string('a', 32), SHA1 = new string('b', 40), SHA256 = new string('c', 64) };
		bool recovered = mode == "recovery" || mode == "bad-range";
		BackendResult result = new BackendResult
		{
			state = recovered ? "AcquiredWithReadErrors" : "CompletedAndVerified", verified = true,
			sourceMatched = !recovered, bytes = q.source.size, expectedBytes = q.source.size,
			streamHashes = hashes, imageHashes = hashes, reportPath = report, files = new[] { image },
			recovery = recovered ? new[] { new RecoveredRange { Start = 0, Count = mode == "bad-range" ? ulong.MaxValue : 1 } } : new RecoveredRange[0]
		};
		if (mode == "bad-hash") result.imageHashes = new BackendHashes { MD5 = "wrong" };
		if (mode == "bad-size") result.bytes--;
		if (mode == "bad-flags") result.sourceMatched = false;
		Console.WriteLine(Json.Serialize(new { protocol = 1, type = "result", result }));
		if (mode == "hang-after-result") Thread.Sleep(TimeSpan.FromMinutes(5));
		if (mode == "late-event") Console.WriteLine("{\"protocol\":1,\"type\":\"progress\"}");
		return mode == "failure-exit" ? BackendExit.Failed : recovered ? BackendExit.Recovered : BackendExit.Verified;
	}
}
