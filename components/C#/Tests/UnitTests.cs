using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static GeckoFE.Tests.TestRunner;

namespace GeckoFE.Tests;

/// <summary>Pure-logic checks that need no disks, display or backend.</summary>
internal static class UnitTests
{
	public static void Run()
	{
		Test("Roles derive from approved access state only", Roles);
		Test("Clock shows UK time with GMT/BST", ClockText);
		Test("Battery warning re-arms only above the low threshold", BatteryWarnings);
		Test("Driver load results: summary line and one block per driver", DriverResultsLayout);
		Test("Load driver refuses an INF whose .sys or .cat files are missing", DriverPackageFiles);
		Test("GeckoFE.log hardware report has every section", HardwareReportSections);
		Test("Disk Imager completion window: final status and hashes compared", CompletionSummary);
		Test("Disk session keeps new disks offline and read-only", SessionProtectsNewDisks);
		Test("FTK Imager session accepts only offline read-only arrivals", SessionAllowsProtectedArrivalsForTools);
		Test("Disk session allows only the boot media to be removed", SessionAllowsBootMediaRemoval);
		Test("Disk session follows the boot media through a USB hub", SessionFollowsBootMediaThroughHub);
		Test("Disk session never takes a stick with the boot media's serial for the boot media", SessionDoesNotTrustBootMediaTwin);
		Test("Disk session explains identical sticks connected at startup", SessionExplainsTwinAtStartup);
		Test("Failed re-protection after a failed mount is reported", SessionReportsUnprotectedDisk);
		Test("TPM type comes only from known vendors, and is never guessed", TpmTypes);
		Test("Help has a complete page for every application", HelpPages);
		Test("Every file a program starts or reads is checked for in the bundle", LinkedFilesInBundle);
		Test("Windows unlock needs a read-only mount and keeps the recovery password out of errors", WindowsUnlock);
		Test("Image names follow Windows rules", ImageNames);
		Test("DisplaySetup /list output is read by the display dialog", DisplayChoicesJson);
		Test("INF search finds nested drivers and reads class, version and provider", InfSearchFinds);
		Test("A controller left without the image's storage driver at start-up is matched to it", StartupDriverMatch);
		Test("The build record shows the image and any additions", BuildRecordSummary);
		Test("Screenshots go to writable destinations and are logged with their SHA-256", Screenshots);
		Test("BitLocker wire preserves physical identity and distinguishes decrypted stream size", BitLockerWire);
		Test("BitLocker UI keeps keys and imaging unavailable before unlock", BitLockerUi);
		Test("BitLocker replies must match the selected volume and valid key shapes", BitLockerReplies);
		Test("BitLocker uses its dedicated embedded and desktop icon", BitLockerIcon);
		Test("BitLocker status wraps at the narrowest window", BitLockerStatusWraps);
	}

	private static void BitLockerStatusWraps()
	{
		using BitLockerForm form = new BitLockerForm(preview: true) { Opacity = 0, ShowInTaskbar = false };
		System.Collections.Generic.IEnumerable<System.Windows.Forms.Control> All(System.Windows.Forms.Control parent) =>
			parent.Controls.Cast<System.Windows.Forms.Control>().SelectMany(c => new[] { c }.Concat(All(c)));
		form.Show();
		form.Width = form.MinimumSize.Width;
		System.Windows.Forms.Label status = All(form).OfType<System.Windows.Forms.Label>().Single(l => l.Text.StartsWith("Refresh to read"));
		int oneLine = status.Height;
		status.Text = string.Concat(Enumerable.Repeat("A long status message that must wrap to the window. ", 12));
		System.Windows.Forms.Application.DoEvents();
		System.Windows.Forms.Control area = status.Parent.Parent;
		Check(status.Right <= area.ClientSize.Width, "A long status runs past the window: " + status.Right + " of " + area.ClientSize.Width);
		Check(status.Height >= oneLine * 2, "A long status did not wrap");
	}

	private static void BitLockerIcon()
	{
		using System.IO.Stream stream = typeof(BitLockerForm).Assembly.GetManifestResourceStream("app.ico");
		Check(stream != null, "BitLocker window icon resource missing.");
		using System.Drawing.Icon icon = new System.Drawing.Icon(stream, 48, 48);
		Check(icon.Width == 48 && icon.Height == 48, "BitLocker icon cannot be loaded at desktop size.");
		Shortcut shortcut = Shortcut.All().Single(s => s.Target == Paths.BitLockerUnlock);
		Check(shortcut.Icon == System.IO.Path.Combine(Paths.AppIcons, "BitLockerUnlock.ico"), "BitLocker shortcut still uses a different tool's icon.");
	}

	private static void BitLockerReplies()
	{
		UnlockRequest q = new UnlockRequest
		{
			op = "unlock", partition = 1, source = new Disk { Size = 1L << 20, SectorSize = 512 },
			fingerprint = new string('a',64), credential = new UnlockCredential { type = "password" }
		};
		UnlockReply reply = new UnlockReply
		{
			partitions = new[] { new BitLockerPartition { number = 1, offset = 512, size = 4096,
				info = new BitLockerVolumeInfo { size = 4096, sectorSize = 512, method = 0x8002, fingerprint = q.fingerprint } } },
			vmk = new string('0',64), fvek = new string('0',32), recovery = new[] { string.Join("-", Enumerable.Repeat("000011",8)) }
		};
		BitLockerBackend.ValidateReply(q,reply);
		reply.partitions[0].number = 2;
		MustFail(() => BitLockerBackend.ValidateReply(q,reply), "does not match");
		reply.partitions[0].number = 1;
		reply.fvek = "not-hex";
		MustFail(() => BitLockerBackend.ValidateReply(q,reply), "key structure");
		reply.fvek = new string('0',32);
		reply.recovery[0] = string.Join("-", Enumerable.Repeat("999999",8));
		MustFail(() => BitLockerBackend.ValidateReply(q,reply), "recovery-password");
		q.op = "scan";
		MustFail(() => BitLockerBackend.ValidateReply(q,reply), "unexpectedly returned key");
	}

	private static void BitLockerWire()
	{
		BackendRequest q = new BackendRequest
		{
			source = new BackendDevice { size = 10L << 30, sectorSize = 512 },
			bitLocker = new BitLockerSource { offset = 1L << 20, size = 9L << 30, fingerprint = new string('a',64), fvek = "synthetic-not-a-real-key" }
		};
		string json = Json.Serialize(q);
		Check(q.StreamSize == 9L << 30 && q.source.size == 10L << 30, "Physical and decrypted sizes were confused.");
		Check(!json.Contains("StreamSize", StringComparison.OrdinalIgnoreCase) && json.Contains("bitLocker") && json.Contains("synthetic-not-a-real-key"),
			"Derived size leaked into the strict wire protocol or the stdin-only key field was lost.");
		UnlockReply reply = new UnlockReply { vmk = "synthetic", fvek = "synthetic", recovery = new[] { "synthetic" } };
		reply.Clear();
		Check(reply.vmk == null && reply.fvek == null && reply.recovery == null, "Forget did not clear retained key references.");
	}

	private static void BitLockerUi()
	{
		using BitLockerForm form = new BitLockerForm(preview: true);
		System.Collections.Generic.IEnumerable<System.Windows.Forms.Control> All(System.Windows.Forms.Control parent) =>
			parent.Controls.Cast<System.Windows.Forms.Control>().SelectMany(c => new[] { c }.Concat(All(c)));
		System.Windows.Forms.Control[] controls = All(form).ToArray();
		Check(controls.OfType<System.Windows.Forms.ComboBox>().Any(c => c.Items.Count == 6), "Credential types missing.");
		Check(controls.OfType<System.Windows.Forms.TextBox>().Single().UseSystemPasswordChar, "Credential input is unmasked.");
		foreach (string name in new[] { "Unlock", "Image partition...", "Show keys...", "Export keys..." })
		{
			Check(!controls.OfType<System.Windows.Forms.Button>().Single(b => b.Text == name).Enabled, "An unlock-dependent action is enabled: " + name);
		}
		Check(controls.OfType<System.Windows.Forms.Label>().Any(l => l.Text == "Recovery password:"), "The credential row does not name the recovery password.");
		Check(BitLockerForm.CredentialCaption("bek") == ".BEK file:" && BitLockerForm.CredentialCaption("fvek") == "FVEK (hex):", "Credential captions are wrong.");
		Check(BitLockerForm.Sentence("needs separate qualification") == "needs separate qualification." && BitLockerForm.Sentence("Refused.") == "Refused." && BitLockerForm.Sentence("Refused. (Detail: x.)") == "Refused. (Detail: x.)", "A refusal reason is not ended as a sentence.");
		System.Windows.Forms.Button KeyButton(string text) => controls.OfType<System.Windows.Forms.Button>().Single(b => b.Text == text);
		System.Windows.Forms.TableLayoutPanel keyRow = KeyButton("Show keys...").Parent as System.Windows.Forms.TableLayoutPanel;
		Check(keyRow != null && new[] { "Show keys...", "Export keys...", "Forget keys" }.Select((t, i) => keyRow.GetColumn(KeyButton(t)) == i && keyRow.GetRow(KeyButton(t)) == 0).All(ok => ok),
			"The key buttons are not fixed in the order Show keys, Export keys, Forget keys.");
		System.Windows.Forms.Button unlock = controls.OfType<System.Windows.Forms.Button>().Single(b => b.Text == "Unlock");
		Check(ReferenceEquals(form.AcceptButton, unlock), "Enter is not connected to Unlock.");
		System.Windows.Forms.ComboBox partitions = controls.OfType<System.Windows.Forms.ComboBox>().ElementAt(1);
		System.Windows.Forms.TextBox credential = controls.OfType<System.Windows.Forms.TextBox>().Single();
		partitions.Items.Add(new BitLockerPartition { number = 1, error = "Synthetic raw metadata read error" });
		partitions.SelectedIndex = 0;
		credential.Text = "synthetic-not-a-real-credential";
		Check(!unlock.Enabled && controls.OfType<System.Windows.Forms.Label>().Any(l => l.Text.Contains("Synthetic raw metadata read error")),
			"Invalid metadata was not explained or unsafe Unlock was enabled.");
		partitions.Items.Add(new BitLockerPartition { number = 2, info = new BitLockerVolumeInfo { method = 0x8002 } });
		partitions.SelectedIndex = 1;
		Check(unlock.Enabled, "Valid metadata and a credential do not enable Unlock.");
		credential.Clear();
		Check(!unlock.Enabled, "Empty credential still permits Unlock.");
		Check(controls.OfType<System.Windows.Forms.Button>().Single(b => b.Text == "Refresh disks").Enabled,
			"Metadata failure disabled Refresh.");
	}

	private static void Screenshots()
	{
		Disk Volume(int number, bool? readOnly, bool? offline, params string[] volumes)
		{
			Disk d = TestDisk(number, readOnly, offline);
			d.Volumes = volumes;
			return d;
		}
		AccessSnapshot snapshot = new AccessSnapshot
		{
			BootNumber = 0,
			Disks = new List<Disk> { Volume(0, false, false, "E:\\"), Volume(1, true, false, "F:\\"), Volume(2, false, false, "D:\\", "G:\\"), Volume(3, false, true) }
		};
		Check(Screenshot.Destinations(snapshot).SequenceEqual(new[] { "D:\\", "G:\\" }), "Wrong screenshot destinations: " + string.Join(",", Screenshot.Destinations(snapshot)));
		// The choice names the disk, not just the letter (Q: does not exist, so it has no label).
		snapshot.Disks[2].Model = "Samsung Portable SSD T5";
		snapshot.Disks[2].Volumes = new[] { "Q:\\" };
		string shown = Screenshot.Describe(snapshot, "Q:\\");
		Check(shown.StartsWith("Q:\\") && shown.Contains("Samsung Portable SSD T5, "), "The screenshot choice does not name the disk: " + shown);
		string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shots-" + Guid.NewGuid().ToString("N"));
		try
		{
			using System.Drawing.Bitmap image = new System.Drawing.Bitmap(8, 8);
			string path = Screenshot.Save(image, folder, new DateTime(2026, 10, 26, 14, 2, 11, 123));
			string log = System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "screenshots.txt"));
			Check(System.IO.Path.GetFileName(path) == "Screenshot-20261026-140211-123.png" && log.Contains("26/10/2026 14:02:11") &&
				log.Contains("SHA-256 " + Hex.Sha256(System.IO.File.ReadAllBytes(path)).ToUpperInvariant()), "Screenshot not saved and logged: " + log);
		}
		finally
		{
			System.IO.Directory.Delete(folder, true);
		}
	}

	private static void BuildRecordSummary()
	{
		// As Build-GeckoFE.ps1 writes it (ConvertTo-Json of the ordered build record).
		BuildRecord added = BuildRecord.Parse(
			"{\"Schema\":1,\"GeckoFE\":\"1.0\",\"Architecture\":\"x64\",\"Built\":\"2026-10-26T14:02:11+00:00\",\"BuildComputer\":\"LAB-PC\",\"Adk\":\"10.1.26100.9457\"," +
			"\"AppBundle\":{\"Source\":\"prebuilt\",\"SHA256\":\"AB\"},\"Additions\":{\"Customised\":true," +
			"\"Drivers\":[{\"Inf\":\"drivers\\\\Dell RAID\\\\megasas.inf\",\"Class\":\"SCSIAdapter\",\"DriverVer\":\"01/02/2026,7.719.6.0\",\"SHA256\":\"CD\"}]," +
			"\"FtkImager\":{\"Folder\":\"C:\\\\GeckoFE Builder\\\\extras\\\\FTK Imager\",\"Version\":\"4.8.1.2\",\"SHA256\":\"EF\"},\"FtkImagerBitLocker\":null}}");
		Check(added.Summary() == "GeckoFE 1.0, built 2026-10-26 14:02 on LAB-PC (GeckoFE Builder)", "Build summary: " + added.Summary());
		Check(added.AdditionsSummary() == @"1 extra driver: drivers\Dell RAID\megasas.inf (SCSIAdapter, 7.719.6.0). replacement FTK Imager 4.8.1.2", "Additions summary: " + added.AdditionsSummary());
		BuildRecord standard = BuildRecord.Parse("{\"GeckoFE\":\"1.0\",\"Built\":\"x\",\"AppBundle\":{\"Source\":\"compiled\"},\"Additions\":{\"Customised\":false,\"Drivers\":[],\"FtkImager\":null}}");
		Check(!standard.HasAdditions && standard.AdditionsSummary().StartsWith("none") && !standard.Summary().Contains("GeckoFE Builder"), "Standard image shown as customised");
		Check(!standard.Summary().Contains("TRACE"), "A standard image was shown as a trace build");
		BuildRecord trace = BuildRecord.Parse("{\"GeckoFE\":\"1.0\",\"Built\":\"x\",\"TraceLoads\":true,\"AppBundle\":{\"Source\":\"compiled\"}}");
		Check(trace.TraceLoads && trace.Summary().Contains("TRACE BUILD") && trace.Summary().Contains("not for evidence"), "A trace build was not marked: " + trace.Summary());
		Check(BuildRecord.Load(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".json")) == null, "A missing record was not null");
	}

	private static void InfSearchFinds()
	{
		string root = NewDirectory(System.IO.Path.GetTempPath(), "inf-search");
		try
		{
			string vmd = System.IO.Path.Combine(root, "Intel", "VMD");
			System.IO.Directory.CreateDirectory(vmd);
			System.IO.File.WriteAllText(System.IO.Path.Combine(vmd, "iaStorVD.inf"),
				"; comment\r\n[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass = SCSIAdapter ; storage\r\nProvider=%INTEL%\r\nDriverVer = 08/25/2022, 19.5.1.1040\r\n" +
				"[Strings]\r\nINTEL = \"Intel; Corporation\"\r\n", Encoding.Unicode);
			System.IO.File.WriteAllText(System.IO.Path.Combine(root, "net.inf"), "[Version]\r\nClass=Net\r\nProvider=Realtek\r\n");
			System.IO.File.WriteAllText(System.IO.Path.Combine(root, "readme.txt"), "not a driver");
			(List<InfInfo> files, bool truncated) = InfSearch.Find(root, 100, System.Threading.CancellationToken.None);
			Check(!truncated && files.Select(f => f.Relative).SequenceEqual(new[] { @"Intel\VMD\iaStorVD.inf", "net.inf" }), "INF files not found in path order");
			InfInfo intel = files[0];
			Check(intel.Class == "SCSIAdapter" && intel.Version == "19.5.1.1040" && intel.Provider == "Intel; Corporation", "INF details not read: " + intel.Class + "|" + intel.Version + "|" + intel.Provider);
			Check(files[1].Version == "" && files[1].Provider == "Realtek", "Missing DriverVer is not blank");
			Check(InfSearch.Find(root, 1, System.Threading.CancellationToken.None).Truncated, "The result limit is not reported");
		}
		finally
		{
			System.IO.Directory.Delete(root, true);
		}
	}

	private static void DisplayChoicesJson()
	{
		// Captured from the Go DisplaySetup /list.
		DisplayChoices choices = Json.Deserialize<DisplayChoices>(
			"{\"Current\":\"2880x1800 @60Hz\",\"Sizes\":[\"2880x1800\",\"1920x1200\"],\"DpiSteps\":[100,125,150,175,200,225,250],\"DpiPercent\":175,\"DpiApplied\":true}");
		Check(choices.Current == "2880x1800 @60Hz" && choices.Sizes.SequenceEqual(new[] { "2880x1800", "1920x1200" }) &&
			choices.DpiSteps.Length == 7 && choices.DpiPercent == 175 && choices.DpiApplied, "DisplayChoices fields not read");
	}

	private static Disk TestDisk(int number, bool? readOnly, bool? offline) =>
		new Disk { Number = number, Identity = "id-" + number, Size = 1 << 20, SectorSize = 512, ReadOnly = readOnly, Offline = offline };

	private static void Roles()
	{
		Check(DiskRoles.Of(TestDisk(0, false, false), 0) == DiskRole.Boot, "Boot");
		Check(DiskRoles.Of(TestDisk(1, true, true), 0) == DiskRole.Evidence, "Offline read-only disks are evidence");
		Check(DiskRoles.Of(TestDisk(1, true, false), 0) == DiskRole.Evidence, "Mounted read-only disks are evidence");
		Check(DiskRoles.Of(TestDisk(2, false, false), 0) == DiskRole.Destination, "Online writable disks are destinations");
		Check(DiskRoles.Of(TestDisk(3, false, true), 0) == DiskRole.Unassigned, "Offline writable disks are not approved");
	}

	private static void ClockText()
	{
		TimeZoneInfo uk = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
		Check(Clock.Text(new DateTime(2026, 7, 1, 14, 5, 32), uk) == "14:05:32 BST" + Environment.NewLine + "01/07/2026", "Summer time");
		Check(Clock.Text(new DateTime(2026, 12, 24, 9, 0, 1), uk) == "09:00:01 GMT" + Environment.NewLine + "24/12/2026", "Winter time");
		Check(Clock.ZoneName(new DateTime(2026, 3, 29, 3, 0, 0), uk) == "BST", "After the March change");
		Check(Clock.ZoneName(new DateTime(2026, 10, 25, 3, 0, 0), uk) == "GMT", "After the October change");
	}

	private static void BatteryWarnings()
	{
		bool shown = false;
		Check(!BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(0, 0, 50), ref shown), "No warning at 50%");
		Check(BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(0, 0, 20), ref shown), "Warning at 20% on battery");
		Check(!BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(0, 0, 15), ref shown), "Only one warning while low");
		Check(!BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(1, 8, 18), ref shown), "No warning on AC");
		Check(!BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(0, 0, 19), ref shown), "Reconnecting AC alone does not re-arm");
		Check(!BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(1, 8, 25), ref shown) && BatteryMonitor.ShouldWarn(BatteryStatus.Interpret(0, 0, 20), ref shown), "Re-arms above 20%");
		Check(!BatteryStatus.Interpret(1, 128, 255).HasBattery && BatteryStatus.Interpret(1, 8, 50).Charging, "Battery flags");
		Check(BatteryMonitor.LowMessage(BatteryStatus.Interpret(0, 0, 16)).StartsWith("Battery remaining: 16%.") &&
			BatteryMonitor.LowMessage(BatteryStatus.Interpret(0, 0, 16)) != BatteryMonitor.LowMessage(BatteryStatus.Interpret(0, 0, 20)), "Low warning text follows the current reading");
		Check(BatteryMonitor.LowMessage(BatteryStatus.Interpret(1, 8, 16)).Contains("AC power is now connected") &&
			BatteryMonitor.DisconnectedMessage(BatteryStatus.Interpret(1, 8, 40)).StartsWith("AC power is now connected"), "Open warnings say when AC is connected");
	}

	/// <summary>The completion window: the report's final status, and acquisition and verification hashes compared.</summary>
	private static void CompletionSummary()
	{
		BackendHashes acquired = new BackendHashes { MD5 = "C1240DCE7EA157E03BED0DE87906F9A7", SHA1 = "a9111b6c6f5ed719ebb8905bc7cce4805fae6119", SHA256 = "ae18" };
		AcquisitionResult result = new AcquisitionResult
		{
			SourceMatched = true, AcquisitionHashes = acquired,
			VerificationHashes = new BackendHashes { MD5 = acquired.MD5.ToLowerInvariant(), SHA1 = acquired.SHA1, SHA256 = "ffff" },
			Started = "2026-11-15T14:33:47Z", Ended = "2026-11-15T14:51:17Z", Bytes = 41020260352, ImagePath = @"F:\CTU\CTU.E01", ReportPath = @"F:\CTU\CTU.txt"
		};
		Check(CompletionWindow.FinalStatus(result) == ("COMPLETED AND VERIFIED", true), "A clean acquisition is not COMPLETED AND VERIFIED");
		string text = CompletionWindow.FormatHashes(result);
		Check(text.Contains("MD5      c1240dce7ea157e03bed0de87906f9a7" + new string(' ', 32) + "   MATCH") && text.Contains("SHA-256  ffff" + new string(' ', 60) + "   DIFFERENT"), "Verification hashes are not compared:\n" + text);
		Check(CompletionWindow.Details(result, "Disk 1: Kingston").Contains("Time taken: 0h 17m 30s"), "The time taken is wrong");
		result.SourceRecheck = "DIFFERENT - the source changed";
		Check(CompletionWindow.FinalStatus(result) == ("COMPLETED AND VERIFIED - SOURCE RE-READ DID NOT MATCH", false), "A failed source re-read is not flagged");
		Check(CompletionWindow.Explanation(result).Contains("source changed") && CompletionWindow.Details(result, "x").Contains("Source re-read: DIFFERENT"), "A failed source re-read is not explained");
		result.SourceMatched = false;
		Check(CompletionWindow.FinalStatus(result) == ("ACQUIRED WITH READ ERRORS", false) && CompletionWindow.Explanation(result).Contains("NOT an exact copy"), "Read errors are not flagged and explained");
	}
	/// <summary>The hardware report GeckoFE.log carries in place of the old storage diagnostics script.</summary>
	private static void HardwareReportSections()
	{
		string report = HardwareReport.Build("test");
		foreach (string section in new[] { "Hardware report (test)", "Computer:", "Clock: local", "Power:", "Disks:", "Storage controllers and their drivers:", "Devices with problems:" })
		{
			Check(report.Contains(section), "The hardware report has '" + section + "':\n" + report);
		}
		Check(HardwareReport.Problem("28") == " (no driver installed)" && HardwareReport.Problem("999") == "", "Problem codes are explained");
		// Windows PE has no Win32_PnPSignedDriver: the controllers must be read from classes it has.
		Check(!report.Contains("Invalid class") && HardwareReport.Driver("") == "no driver bound" && !HardwareReport.Driver("stornvme").Contains("WinBuild"), "Controllers and drivers are read without Win32_PnPSignedDriver:\n" + report);
	}

	/// <summary>An INF copied without its .sys and .cat files must be refused before drvload runs.</summary>
	private static void DriverPackageFiles()
	{
		string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "GeckoFE-Inf-" + Guid.NewGuid().ToString("N"))).FullName;
		try
		{
			string inf = Path.Combine(folder, "raid.inf");
			File.WriteAllText(inf, "[Version]\r\nClass=SCSIAdapter\r\nCatalogFile.NTamd64=raid.cat ; signed\r\n[SourceDisksNames.amd64]\r\n1 = %Disk%,,,\\x64\r\n" +
				"[SourceDisksFiles.amd64]\r\nraid.sys = 1\r\nraidcoinst.dll = 1,sub\r\n[Manufacturer]\r\n%V%=Models,NTamd64\r\n");
			List<string> missing = InfSearch.MissingFiles(inf);
			Check(missing.SequenceEqual(new[] { "raid.cat", "raid.sys", "raidcoinst.dll" }), "Every missing file is named: " + string.Join(", ", missing));
			File.WriteAllText(Path.Combine(folder, "raid.cat"), "cat");
			Directory.CreateDirectory(Path.Combine(folder, "x64", "sub"));
			File.WriteAllText(Path.Combine(folder, "x64", "raid.sys"), "sys");
			File.WriteAllText(Path.Combine(folder, "x64", "sub", "raidcoinst.dll"), "dll");
			Check(InfSearch.MissingFiles(inf).Count == 0, "Files in the disk's folder and sub-folder are found");
			// A file Windows itself provides (as hidkmdf.sys is for the Surface Type Cover driver) is not required.
			File.Delete(Path.Combine(folder, "x64", "sub", "raidcoinst.dll"));
			Check(InfSearch.MissingFiles(inf).Count == 0, "A package with its driver file is complete even if another listed file is absent");
			// Inbox-style INFs (storufs.inf) name no catalogue.
			File.WriteAllText(inf, "[Version]\r\nClass=Net\r\n[Manufacturer]\r\n%V%=Models,NTamd64\r\n");
			Check(InfSearch.MissingFiles(inf).Count == 0, "An INF that names no catalogue or files is not refused");
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	private static void DriverResultsLayout()
	{
		DriverLoadResult loaded = new DriverLoadResult { Path = @"D:\Drivers\HP\iaStorVD.inf", Loaded = true, Message = "Loaded for this session.", Output = DriverLoader.Tidy("\r\nDrvLoad: Successfully loaded D:\\Drivers\\HP\\iaStorVD.inf.  \r\n\r\n") };
		DriverLoadResult failed = new DriverLoadResult { Path = @"E:\x\bad.inf", Message = "drvload reported an error (exit code 2).", Output = "DrvLoad: Failed to load E:\\x\\bad.inf" };
		Check(DriverResultsWindow.Summary(new[] { loaded }) == "The driver loaded." && DriverResultsWindow.Summary(new[] { loaded, loaded }) == "All 2 drivers loaded." &&
			DriverResultsWindow.Summary(new[] { failed }) == "The driver did not load." && DriverResultsWindow.Summary(new[] { loaded, failed, loaded }) == "1 of 3 drivers did not load.", "Driver result summary");
		string text = DriverResultsWindow.FormatResults(new[] { loaded, failed });
		string[] lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
		Check(lines[0] == "LOADED  iaStorVD.inf" && lines[1] == @"        D:\Drivers\HP\iaStorVD.inf" && lines[2] == "        Loaded for this session." &&
			lines[3] == @"        DrvLoad: Successfully loaded D:\Drivers\HP\iaStorVD.inf." && lines[4] == "" && lines[5] == "FAILED  bad.inf", "Driver results are stacked, one block per driver:\n" + text);
	}

	private sealed class FakeStorage : IStorage
	{
		public readonly List<Disk> Disks;
		public Func<Disk, bool?, bool?, Disk> OnChange;
		public int Changes;

		public FakeStorage(params Disk[] disks)
		{
			Disks = disks.ToList();
			OnChange = (disk, offline, readOnly) =>
			{
				Disk stored = Disks.Find(d => d.Number == disk.Number);
				stored.Offline = offline ?? stored.Offline;
				stored.ReadOnly = readOnly ?? stored.ReadOnly;
				return Json.Clone(stored);
			};
		}

		public List<Disk> List() => Disks.Select(Json.Clone).ToList();
		public Disk Get(int number) => Json.Clone(Disks.Find(d => d.Number == number));
		public Disk Change(Disk expected, bool? offline, bool? readOnly) { Changes++; return OnChange(expected, offline, readOnly); }
		public int[] Extents(string root) => new[] { 2 };
		public Func<int> OnBootDisk = () => 0;
		public int BootDisk() => OnBootDisk();
		public List<string> AssignLetters(Disk expected) => new List<string>();
		public void Verify(List<DiskExpectation> expected, bool allowArrivals = false) => TestGuard.Verify(List(), expected, allowArrivals);
	}

	private static void SessionProtectsNewDisks()
	{
		FakeStorage storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, false, false), TestDisk(2, true, true));
		DiskSession session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		Check(storage.Disks[1].ReadOnly == true && storage.Disks[1].Offline == true, "A writable new disk must be protected");
		Check(storage.Disks[0].ReadOnly == false, "The boot disk is never changed");
		session.CheckAll();
		session.MountAccess(session.Disks[2], writableAccess: false);
		Check(storage.Disks[2].ReadOnly == true && storage.Disks[2].Offline == false, "Mount read-only");
		session.Refresh(protectNew: true);
		session.CheckAll();
		storage.Disks[2].ReadOnly = false;
		MustFail(() => session.CheckAll(), "read-only protection was removed");
		MustFail(() => session.Snapshot(), "read-only protection was removed");
	}

	/// <summary>While FTK Imager is open, a disk may be connected if it arrives offline and read-only.</summary>
	private static void SessionAllowsProtectedArrivalsForTools()
	{
		FakeStorage storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, true, true));
		DiskSession session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		storage.Disks.Add(TestDisk(2, true, true));
		session.CheckAll(allowArrivals: true);
		MustFail(() => session.CheckAll(), "connected or disconnected");
		storage.Disks[2].Offline = false;
		MustFail(() => session.CheckAll(allowArrivals: true), "not offline and read-only");
		storage.Disks.RemoveAt(2);
		storage.Disks[1].ReadOnly = false;
		MustFail(() => session.CheckAll(allowArrivals: true), "read-only protection was removed");
		storage.Disks[1].ReadOnly = true;
		storage.Disks.RemoveAt(1);
		MustFail(() => session.CheckAll(allowArrivals: true), "disappeared");
	}
	private static void SessionAllowsBootMediaRemoval()
	{
		FakeStorage storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, true, true));
		DiskSession session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		storage.Disks.RemoveAt(0);
		session.CheckAll();
		session.Refresh(protectNew: true);
		session.CheckAll();
		Check(session.Snapshot().Disks.Count == 1, "The removed boot media is no longer listed");
		storage.Disks.RemoveAt(0);
		MustFail(() => session.CheckAll(), "disappeared");
		// A one-port computer: a new disk takes the boot disk's number. It is protected like any other disk.
		Disk stranger = TestDisk(0, false, false);
		stranger.Identity = "a different device";
		storage.Disks.Add(stranger);
		session.Refresh(protectNew: true);
		Check(session.BootNumber == DiskSession.NoBootDisk, "A new disk was treated as the boot disk");
		Check(storage.Disks[0].ReadOnly == true && storage.Disks[0].Offline == true, "A disk at the old boot number was left unprotected");
		session.CheckAll();
		Check(new AcquisitionSession(storage, session.Snapshot()).BootNumber == DiskSession.NoBootDisk, "The imager did not accept a session without boot media");
		// A disk with the boot disk's identity is the boot media only if it carries the boot tag.
		Disk twin = TestDisk(5, false, false);
		twin.Identity = "id-0";
		storage.Disks.Add(twin);
		storage.OnBootDisk = () => throw new InvalidOperationException("no tag");
		session.Refresh(protectNew: true);
		Check(twin.ReadOnly == true && twin.Offline == true && session.BootNumber == DiskSession.NoBootDisk, "A disk sharing the boot identity was trusted without the tag");
		storage.OnBootDisk = () => 5;
		session.Refresh(protectNew: true);
		Check(session.BootNumber == 5, "The returning boot media was not recognised");
	}

	/// <summary>Both identical sticks already connected at startup: the first check says why, not just "cannot be verified".</summary>
	private static void SessionExplainsTwinAtStartup()
	{
		const string duplicate = "Another connected disk reports the same hardware identity.";
		Disk boot = TestDisk(0, false, false);
		boot.Error = duplicate;
		Disk twin = TestDisk(2, false, false);
		twin.Identity = "id-0";
		twin.Error = duplicate;
		FakeStorage storage = new FakeStorage(boot, TestDisk(1, true, true), twin);
		DiskSession session = new DiskSession(storage);
		string message = "";
		try
		{
			session.Refresh(protectNew: true);
		}
		catch (InvalidOperationException ex)
		{
			message = ex.Message;
		}
		// A headline, the two sticks on their own lines, then the reason once.
		Check(message == "Tools remain locked until every disk can be identified.\n\n\u2022  Disk 0\n\u2022  Disk 2\n\nThese disks report the same hardware identity (often two identical USB sticks), so GeckoFE cannot tell them apart.\n\nDisconnect one of them and press Refresh.", "Identical sticks are explained once, one disk per line: " + message);
		storage.Disks.RemoveAt(2);
		storage.Disks[0].Error = "";
		session.Refresh(protectNew: true);
		Check(session.BootNumber == 0 && storage.Disks[0].ReadOnly == false, "The boot media was not recognised once the twin was removed");
	}

	/// <summary>A second stick of the boot media's model can report the same serial, so neither can be identified.</summary>
	private static void SessionDoesNotTrustBootMediaTwin()
	{
		const string duplicate = "Another connected disk reports the same hardware identity.";
		FakeStorage storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, true, true));
		DiskSession session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		Disk twin = TestDisk(2, false, false);
		twin.Identity = "id-0";
		twin.Error = duplicate;
		storage.Disks[0].Error = duplicate;
		storage.Disks.Add(twin);
		MustFail(() => session.Refresh(protectNew: true), "Tools remain locked");
		Check(session.BootNumber == DiskSession.NoBootDisk, "An unidentified disk kept the boot media's exemption");
		// The examiner removes the boot media: the twin is an ordinary disk unless it carries the boot tag.
		storage.Disks.RemoveAt(0);
		twin.Error = "";
		storage.OnBootDisk = () => throw new InvalidOperationException("no tag");
		session.Refresh(protectNew: true);
		Check(session.BootNumber == DiskSession.NoBootDisk && twin.ReadOnly == true && twin.Offline == true, "The twin was taken for the boot media");
		session.MountAccess(session.Disks.Find(d => d.Number == 2), writableAccess: false);
		session.Refresh(protectNew: true);
		Check(session.BootNumber == DiskSession.NoBootDisk, "The mounted twin was taken for the boot media");
		session.CheckAll();

		// Or the examiner removes the twin: the boot media is recognised again only by its tag.
		storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, true, true));
		session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		twin = TestDisk(2, false, false);
		twin.Identity = "id-0";
		twin.Error = duplicate;
		storage.Disks[0].Error = duplicate;
		storage.Disks.Add(twin);
		MustFail(() => session.Refresh(protectNew: true), "Tools remain locked");
		storage.Disks.RemoveAt(2);
		storage.Disks[0].Error = "";
		session.Refresh(protectNew: true);
		Check(session.BootNumber == 0 && storage.Disks[0].ReadOnly == false, "The boot media was not recognised after the twin was removed");
		session.CheckAll();
	}

	/// <summary>Plugging a disk into a USB hub can renumber its disks, or leave one briefly unreadable.</summary>
	private static void SessionFollowsBootMediaThroughHub()
	{
		FakeStorage storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, true, true));
		DiskSession session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		// The boot stick moves to number 2, and the new disk takes its old number.
		storage.Disks[0].Number = 2;
		Disk added = TestDisk(0, false, false);
		added.Identity = "new disk";
		storage.Disks.Add(added);
		session.Refresh(protectNew: true);
		Check(session.BootNumber == 2, "The boot media was not followed to its new number");
		Check(added.ReadOnly == true && added.Offline == true, "A disk at the old boot number was left unprotected");
		Check(storage.Disks[0].ReadOnly == false, "The boot media was changed");
		session.CheckAll();
		// The boot stick cannot be read for a moment: tools stay locked, then it recovers.
		storage.Disks[0].Error = "The device is not ready.";
		MustFail(() => session.Refresh(protectNew: true), "Tools remain locked");
		storage.Disks[0].Error = "";
		storage.OnBootDisk = () => 2;
		session.Refresh(protectNew: true);
		Check(session.BootNumber == 2 && storage.Disks[0].ReadOnly == false, "The boot media did not recover after a brief fault");
		session.CheckAll();
	}

	private static void SessionReportsUnprotectedDisk()
	{
		FakeStorage storage = new FakeStorage(TestDisk(0, false, false), TestDisk(1, true, true));
		DiskSession session = new DiskSession(storage);
		session.Refresh(protectNew: true);
		storage.OnChange = (disk, offline, readOnly) => throw new InvalidOperationException("synthetic attribute failure");
		MustFail(() => session.MountAccess(session.Disks[1], writableAccess: true), "Treat it as unprotected");
	}

	private static void TpmTypes()
	{
		// Without this file every type is Unknown, so a broken list must fail here, not in the field.
		Check(System.IO.File.Exists(System.IO.Path.Combine(Paths.ToolsDirectory, TpmInfo.VendorFile)), "tpm-vendors.json is not beside the programs");
		foreach (string discrete in new[] { "IFX", "NTC", "STM", "NSG", "ATML", "NTZ", "SNS", "NSM", "WEC" })
		{
			Check(TpmInfo.TypeOf(discrete) == "Discrete", discrete + " should be discrete");
		}
		foreach (string firmware in new[] { "INTC", "AMD", "MSFT" })
		{
			Check(TpmInfo.TypeOf(firmware) == "Firmware", firmware + " should be firmware");
		}
		foreach (string unknown in new[] { "ABCD", "QCOM", "SIM0", "" })
		{
			Check(TpmInfo.TypeOf(unknown) == "Unknown", "'" + unknown + "' was guessed as a known type");
		}
		string list = NewDirectory(System.IO.Path.GetTempPath(), "tpm-vendors");
		string damaged = System.IO.Path.Combine(list, "damaged.json");
		System.IO.File.WriteAllText(damaged, "{ not json");
		Check(TpmInfo.TypeOf("IFX", TpmInfo.LoadVendors(damaged)) == "Unknown", "A damaged vendor list was trusted");
		Check(TpmInfo.TypeOf("MSFT", TpmInfo.LoadVendors(System.IO.Path.Combine(list, "missing.json"))) == "Unknown", "A missing vendor list was not reported as unknown");
		Check(TpmInfo.DecodeManufacturerId(0x414D4400) == "AMD" && TpmInfo.DecodeManufacturerId(0x53544D20) == "STM", "Vendor IDs padded with a zero or space were not trimmed");
	}

	/// <summary>
	/// The FX706HM's VMD controller (from its GeckoFE.log) had no driver at start-up although the image's
	/// iaStorVD.inf lists it; StartupDrivers must find that INF for it, and nothing for other devices.
	/// </summary>
	private static void StartupDriverMatch()
	{
		string root = AppContext.BaseDirectory;
		while (root != null && !Directory.Exists(Path.Combine(root, "components", "drivers")))
		{
			root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
		}
		Check(root != null, "The repository (components\\drivers) was not found above the test program");
		string inf = Directory.GetFiles(Path.Combine(root, "components", "drivers"), "iaStorVD.inf", SearchOption.AllDirectories).Single();
		List<string> ids = StartupDrivers.PciIds(File.ReadAllText(inf));
		string[] expected = { @"PCI\VEN_8086&DEV_9A0B", @"PCI\VEN_8086&DEV_09AB", @"PCI\VEN_8086&DEV_467F", @"PCI\VEN_8086&DEV_A77F" };
		Check(ids.SequenceEqual(expected), "The VMD INF's IDs are read from its model lines: " + string.Join(", ", ids));
		Check(StartupDrivers.PciIds("[Strings]\r\nA = \"PCI\\VEN_8086&DEV_1234\"\r\nHKR, , x, 0, 1\r\n; m = s, PCI\\VEN_8086&DEV_5678\r\n").Count == 0,
			"Strings, registry lines and comments give no IDs");
		StartupDrivers.Device vmd = new StartupDrivers.Device("RAID Controller", @"PCI\VEN_8086&DEV_9A0B&SUBSYS_00008086&REV_00\3&11583659&0&70",
			new[] { @"PCI\VEN_8086&DEV_9A0B&SUBSYS_00008086&REV_00", @"PCI\VEN_8086&DEV_9A0B&SUBSYS_00008086", @"PCI\VEN_8086&DEV_9A0B&CC_010400", @"PCI\ven_8086&dev_9a0b", @"PCI\CC_0104" });
		StartupDrivers.Device ethernet = new StartupDrivers.Device("Ethernet Controller", @"PCI\VEN_10EC&DEV_8168&SUBSYS_208F1043&REV_15\01000000684CE00000",
			new[] { @"PCI\VEN_10EC&DEV_8168&SUBSYS_208F1043&REV_15", @"PCI\VEN_10EC&DEV_8168", @"PCI\CC_020000" });
		StartupDrivers.Device second = new StartupDrivers.Device("RAID Controller", @"PCI\VEN_8086&DEV_467F\1", new[] { @"PCI\VEN_8086&DEV_467F" });
		var matches = StartupDrivers.Match(new[] { ethernet, vmd, second }, new[] { new StartupDrivers.Package(inf, ids) });
		Check(matches.Count == 1 && matches[0].Device == vmd && matches[0].Inf == inf,
			"Only the VMD controller is matched, case-insensitively, and the INF is loaded once: " + string.Join("; ", matches.Select(m => m.Device.Name)));
		Check(StartupDrivers.Match(new[] { ethernet }, new[] { new StartupDrivers.Package(inf, ids) }).Count == 0, "A device the image has no storage driver for is left alone");
	}

	private static void LinkedFilesInBundle()
	{
		string root = AppContext.BaseDirectory;
		while (root != null && !File.Exists(Path.Combine(root, "components", "build", "CleanImage.ps1")))
		{
			root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
		}
		Check(root != null, "The repository (components\\build\\CleanImage.ps1) was not found above the test program");
		string Listed(string script, string variable)
		{
			System.Text.RegularExpressions.Match list = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(root, script)),
				@"\" + variable + @"\s*=\s*@\(([^)]*)\)");
			Check(list.Success, variable + " not found in " + script);
			return list.Groups[1].Value;
		}
		HashSet<string> bundled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (System.Text.RegularExpressions.Match name in System.Text.RegularExpressions.Regex.Matches(Listed(Path.Combine("components", "build", "CleanImage.ps1"), "$script:BundleTargets"), "'([^']+)'"))
		{
			bundled.Add(name.Groups[1].Value);
		}
		foreach (System.Text.RegularExpressions.Match icon in System.Text.RegularExpressions.Regex.Matches(Listed("Build-GeckoFE.ps1", "$requiredIcons"), "'([^']+)'"))
		{
			bundled.Add(Path.Combine("App Icons", icon.Groups[1].Value));
		}
		string tools = Paths.ToolsDirectory;
		List<string> linked = typeof(Paths).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
			.Where(p => p.PropertyType == typeof(string)).Select(p => (string)p.GetValue(null)).ToList();
		foreach (Shortcut shortcut in Shortcut.All().Append(Shortcut.ShutDown))
		{
			linked.Add(shortcut.Target);
			linked.Add(shortcut.Icon);
		}
		linked.Add(Path.Combine(tools, TpmInfo.VendorFile));
		linked.Add(GoAcquisition.ExecutablePath);
		foreach (string path in linked.Where(p => p.StartsWith(tools, StringComparison.OrdinalIgnoreCase)).Distinct())
		{
			string relative = path.Substring(tools.Length).TrimStart(Path.DirectorySeparatorChar);
			if (relative.Length == 0 || relative == "App Icons" || relative == "BootMedia.id")
			{
				continue; // the folders themselves, and the per-build tag the build writes
			}
			Check(bundled.Contains(relative), relative + " is started or read by a program but is not in $script:BundleTargets or $requiredIcons");
		}
	}

	private static void HelpPages()
	{
		IReadOnlyList<HelpSection> sections = HelpContent.Sections;
		Check(sections.Select(s => s.Id).Distinct().Count() == sections.Count, "Two Help sections share an ID");
		foreach (HelpSection section in sections.Where(s => s.Id != "about" && s.Id != "contact"))
		{
			foreach (string part in new[] { HelpContent.Description, HelpContent.Instructions, HelpContent.Troubleshooting })
			{
				Check(section.Blocks.Any(b => b.Heading == part && b.Lines.Length > 0), section.Title + " has no " + part);
			}
		}
		foreach (string id in new[] { HelpSections.DiskTool, HelpSections.DiskImager, HelpSections.BitLockerUnlock })
		{
			Check(sections[HelpContent.IndexOf(id)].Id == id, "The ? button opens a missing Help section: " + id);
		}
		Check(HelpContent.IndexOf("no such page") == 0 && HelpContent.IndexOf("") == 0 && HelpContent.IndexOf(null) == 0, "An unknown Help section did not open the first page");
		// The button must sit on top of content that fills the window, at the top right, at any size.
		using (System.Windows.Forms.Form form = new System.Windows.Forms.Form { Opacity = 0, ShowInTaskbar = false })
		{
			Ui.Prepare(form, "Test");
			form.Controls.Add(new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Fill });
			HelpAccess.Attach(form, HelpSections.DiskTool);
			form.Show();
			foreach (int width in new[] { form.ClientSize.Width, form.ClientSize.Width + 300 })
			{
				form.ClientSize = new System.Drawing.Size(width, form.ClientSize.Height);
				System.Windows.Forms.Control button = HelpAccess.Find(form);
				Check(form.Controls.GetChildIndex(button) == 0 && button.Visible && ((System.Windows.Forms.Button)button).Image != null, "The ? is hidden behind the window's content, or has no icon");
				Check(button.Right < form.ClientSize.Width && button.Left > form.ClientSize.Width / 2 && button.Top < 40, "The ? is not at the top right");
			}
		}
		// Every page must scroll far enough to show its last line, at the window's normal and narrowest size.
		using (HelpForm help = new HelpForm("manager") { Opacity = 0, ShowInTaskbar = false })
		{
			help.Show();
			foreach (int width in new[] { help.Width, help.MinimumSize.Width })
			{
				help.Width = width;
				for (int index = 0; index < sections.Count; index++)
				{
					help.ShowSection(index);
					System.Windows.Forms.Application.DoEvents();
					(System.Windows.Forms.Panel page, HelpPage content) = help.PageParts;
					page.PerformLayout();
					page.AutoScrollPosition = new System.Drawing.Point(0, 100000); // as far down as the user can scroll
					int reach = -page.AutoScrollPosition.Y + page.ClientSize.Height;
					int needed = content.HeightFor(content.Width);
					Check(needed > 0 && needed <= content.Height && content.Height <= reach + 1 && content.Width <= page.ClientSize.Width,
						sections[index].Title + " is cut off: page needs " + needed + ", has " + content.Height + ", scroll reaches " + reach + ", width " + content.Width + " of " + page.ClientSize.Width);
				}
			}
		}
		// HelpText.md mistakes name their line, and the markup parses as documented.
		IReadOnlyList<HelpSection> sample = HelpContent.Parse("# Page {#page}\n## Description\nOne\nline.\n\nTwo.\n## Instructions\n1. First\n  continued.\n2. `Load` it.\n> Warning: Careful.\n> More.\n## Table\n| A | Meaning |\n## Troubleshooting\n- **Lead:** Fix.\n");
		HelpBlock[] blocks = sample.Single().Blocks;
		Check(blocks[0].Lines.SequenceEqual(new[] { "One line.", "Two." }) && blocks[1].Kind == HelpKind.Steps && blocks[1].Lines[0] == "First continued." &&
			blocks[2].Kind == HelpKind.Warning && blocks[2].Lines.Length == 2 && blocks[3].Kind == HelpKind.Table && blocks[3].Lines[0] == "A\tMeaning" &&
			blocks[4].Heading == "Troubleshooting" && blocks[4].Kind == HelpKind.Bullets, "HelpText.md markup was not read as documented");
		MustFail(() => HelpContent.Parse("# Page {#page}\n## Description\n| only one cell |\n"), "HelpText.md line 3");
		MustFail(() => HelpContent.Parse("# Page without id\n"), "HelpText.md line 1");
		// Remove this check once the real contact details are in.
		Check(sections.Single(s => s.Id == "contact").Blocks.Any(b => b.Lines.Any(l => l.Contains("digi_gecko"))), "The Contact page has lost its contact details.");
	}

	private static void WindowsUnlock()
	{
		using (System.Windows.Forms.Label label = new System.Windows.Forms.Label())
		{
			Ui.ShowStatus(label, "Failed", problem: true);
			Check(label.ForeColor == Ui.Danger && !label.Font.Bold, "A problem is not plain red");
			Ui.ShowStatus(label, "Done");
			Check(label.ForeColor != Ui.Danger, "A normal status stayed red");
		}
		const string key = "111111-222222-333333-444444-555555-666666-777777-888888";
		Func<string[], (int, string)> real = ManageBde.Tool;
		try
		{
			string[] last = null;
			string status = "Lock Status:          Unlocked";
			ManageBde.Tool = arguments =>
			{
				if (arguments[0] == "-unlock")
				{
					last = arguments;
				}
				return (0, status);
			};
			Disk disk = TestDisk(3, true, false);
			disk.Volumes = new[] { "E:\\" };
			ManageBde.Unlock(disk, "e:\\", key);
			Check(last.SequenceEqual(new[] { "-unlock", "E:", "-recoverypassword", key }), "Wrong manage-bde arguments");
			foreach (Disk refused in new[] { TestDisk(3, false, false), TestDisk(3, true, true) })
			{
				refused.Volumes = disk.Volumes;
				MustFail(() => ManageBde.Unlock(refused, "E:", key), "choose Mount read only first");
			}
			MustFail(() => ManageBde.Unlock(disk, "F:", key), "not on the selected disk");
			MustFail(() => ManageBde.Unlock(disk, "E: -forceupgrade", key), "not a drive letter");
			MustFail(() => ManageBde.Unlock(disk, "E:", key + " -x"), "8 groups of 6 digits");
			status = "Lock Status:          Locked";
			MustFail(() => ManageBde.Unlock(disk, "E:", key), "did not report");
			ManageBde.Tool = arguments => (1, "Bad password " + key);
			try
			{
				ManageBde.Unlock(disk, "E:", key);
				Check(false, "A manage-bde failure was ignored");
			}
			catch (InvalidOperationException ex)
			{
				Check(ex.Message.Contains("[recovery password]") && !ex.Message.Contains(key), "The recovery password appeared in an error");
			}
			// A volume still in use (manage-bde's access denied) gets a plain message, not manage-bde's own text.
			Func<string, bool> present = ManageBde.VolumePresent;
			ManageBde.VolumePresent = letter => true;
			try
			{
				ManageBde.Tool = arguments => (unchecked((int)0x80070005), "ERROR: An error occurred (code 0x80070005): Access is denied. Add the \"-ForceDismount\" parameter");
				MustFail(() => ManageBde.Lock("E:"), "E: is still in use, so it was not locked. Close anything using it");
				ManageBde.Tool = arguments => (1, "ERROR: something else");
				MustFail(() => ManageBde.Lock("E:"), "E: could not be locked. Close anything using it");
				// Already locked (seen when a disk was unplugged): the drive is safe, so it counts as locked.
				ManageBde.Tool = arguments => (unchecked((int)0x80310000), "ERROR: The volume is already locked.");
				ManageBde.Lock("E:");
				// Gone (its disk dismounted or unplugged): nothing to lock, and manage-bde is not asked.
				ManageBde.VolumePresent = letter => false;
				ManageBde.Tool = arguments => throw new InvalidOperationException("manage-bde was run for a drive that is not there");
				ManageBde.Lock("E:");
			}
			finally
			{
				ManageBde.VolumePresent = present;
			}
		}
		finally
		{
			ManageBde.Tool = real;
		}
		try
		{
			// E: is not BitLocker, F: is locked and takes the second password, G: is locked with another key.
			System.Collections.Generic.List<string> tried = new System.Collections.Generic.List<string>();
			bool unlocked = false;
			ManageBde.Tool = arguments =>
			{
				if (arguments[0] == "-unlock")
				{
					tried.Add(arguments[1] + " " + arguments[3][0]);
					unlocked = arguments[1] == "F:" && arguments[3][0] == '2';
					return (unlocked ? 0 : 1, "failed");
				}
				return (0, arguments[1] == "E:" ? "Lock Status:  Unlocked" : arguments[1] == "F:" && !unlocked ? "Lock Status:  Locked" : arguments[1] == "F:" ? "Lock Status:  Unlocked" : "Lock Status:  Locked");
			};
			Disk many = TestDisk(3, true, false);
			many.Volumes = new[] { "E:\\", "F:\\", "G:\\" };
			Check(ManageBde.UnlockAny(many, new[] { key, key.Replace('1', '2') }) == "F:", "The locked volume was not found");
			Check(tried.SequenceEqual(new[] { "F: 1", "F: 2" }), "Volumes tried: " + string.Join(", ", tried));
			ManageBde.Tool = arguments => (0, "Lock Status:  Unlocked");
			MustFail(() => ManageBde.UnlockAny(many, new[] { key }), "may already be unlocked");
			MustFail(() => ManageBde.UnlockAny(TestDisk(3, false, false), new[] { key }), "choose Mount read only first");
			MustFail(() => ManageBde.UnlockAny(many, Array.Empty<string>()), "No recovery password");
		}
		finally
		{
			ManageBde.Tool = real;
		}
		Check(!BitLockerForm.CanMount(null) && !BitLockerForm.CanMount(new UnlockReply()) && !BitLockerForm.CanMount(new UnlockReply { recovery = Array.Empty<string>() }), "Mount read-only offered with no recovery password");
		Check(BitLockerForm.CanMount(new UnlockReply { recovery = new[] { key } }), "Mount read-only not offered with a recovery password");
		// Export keys opens on the writable destination (its drive must exist), else keeps the Desktop.
		string drive = System.IO.Path.GetPathRoot(Environment.SystemDirectory);
		Disk evidence = TestDisk(1, true, false);
		evidence.Volumes = new[] { "Q:\\" };
		Disk output = TestDisk(2, false, false);
		output.Volumes = new[] { drive };
		Check(BitLockerForm.DestinationFolder(new AccessSnapshot { BootNumber = 0, Disks = new List<Disk> { TestDisk(0, false, false), evidence, output } }) == drive, "Export keys does not open on the destination");
		Check(BitLockerForm.DestinationFolder(new AccessSnapshot { BootNumber = 0, Disks = new List<Disk> { TestDisk(0, false, false), evidence } }) == null && BitLockerForm.DestinationFolder(null) == null, "Export keys picked a non-destination folder");
		MustFail(() => ManageBde.Run(Paths.Cmd, new[] { "/c", "ping -n 6 127.0.0.1 >nul" }, 200), "did not finish");
		Check(ManageBde.Run(Paths.Cmd, new[] { "/c", "echo done" }, 20000).Output.Contains("done"), "A tool's output was not read");
	}

	private static void ImageNames()
	{
		foreach (string bad in new[] { "", "..", "CON", "con.txt", "LPT1", "disk.", "disk ", "a/b", "a\\b", "a:b", new string('x', 81) })
		{
			MustFail(() => ImageName.Validate(bad));
		}
		foreach (string good in new[] { "disk", "Evidence 01", "my.disk", "console", "LPT10" })
		{
			ImageName.Validate(good);
		}
	}
}
