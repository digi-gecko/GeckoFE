using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using static GeckoFE.Tests.TestRunner;

namespace GeckoFE.Tests;

/// <summary>GeckoFE Builder logic: the build output parser, the WIM version reader and GeckoFE Builder's extras\ folder.</summary>
internal static class BuilderTests
{
	private static string root;

	public static void Run(string testRoot)
	{
		root = testRoot;
		Test("Builder reads the build script's steps and published outputs", ParsesSuccess);
		Test("Builder reads the build script's failure and log path", ParsesFailure);
		Test("Builder wizard: optional pages can be skipped, Build needs a build before Next", WizardPages);
		Test("Builder reads the Windows PE version from a WIM's metadata", ReadsWimVersion);
		Test("Builder recognises GeckoFE Builder, reads its qualified versions and refuses a source tree", OpensBuilderFolder);
		Test("Builder adds only drivers the build would accept, and removes them", ManagesDrivers);
		Test("Driver downloads: .zip and .cab are unpacked, an .exe is never run", DriverDownloads);
		Test("Builder replaces and restores FTK Imager in the extras folder", ManagesFtk);
		Test("Builder flags builder paths the build cannot use", UnsafePaths);
		Test("Cancel recognises its mount in dism /Get-MountedWimInfo", MountListing);
		Test("Write to USB offers only USB disks that hold neither Windows nor GeckoFE Builder", UsbEligibility);
		Test("Write to USB partitions within the FAT32 limit", UsbDiskPartScript);
		Test("Write to USB copies the media and checks every file", UsbCopyVerified);
	}

	private static void DriverDownloads()
	{
		string source = NewDirectory(root, "download");
		string package = Directory.CreateDirectory(Path.Combine(source, "Vendor", "RAID")).FullName;
		File.WriteAllText(Path.Combine(package, "raid.inf"), "[Version]\r\nClass=SCSIAdapter\r\nCatalogFile=raid.cat\r\n");
		File.WriteAllText(Path.Combine(package, "raid.cat"), "catalogue");
		string zip = Path.Combine(root, "driver.zip");
		System.IO.Compression.ZipFile.CreateFromDirectory(source, zip);
		string unpacked = DriverArchive.Unpack(zip, System.Threading.CancellationToken.None);
		Check(unpacked.StartsWith(DriverArchive.Root, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(unpacked) == "driver" &&
			File.Exists(Path.Combine(unpacked, "Vendor", "RAID", "raid.inf")) && File.Exists(Path.Combine(unpacked, "Vendor", "RAID", "raid.cat")), "A .zip was not unpacked with its folders");
		Check(InfSearch.Find(unpacked, 100, System.Threading.CancellationToken.None).Files.Count == 1, "The unpacked .zip's INF was not found");
		// A .cab, made with Windows' own makecab, unpacks with expand.exe.
		string cab = Path.Combine(root, "driver.cab");
		using (System.Diagnostics.Process make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
			Path.Combine(Environment.SystemDirectory, "makecab.exe"), "\"" + Path.Combine(package, "raid.inf") + "\" \"" + cab + "\"") { UseShellExecute = false, CreateNoWindow = true }))
		{
			make.WaitForExit();
		}
		string fromCab = DriverArchive.Unpack(cab, System.Threading.CancellationToken.None);
		Check(File.Exists(Path.Combine(fromCab, "raid.inf")), "A .cab was not unpacked");
		Check(DriverArchive.CanUnpack("a.ZIP") && DriverArchive.CanUnpack("a.msi") && !DriverArchive.CanUnpack("a.exe") && !DriverArchive.CanUnpack("a.7z"), "Wrong file types accepted");
		Check(DriverArchive.IsInstaller(@"C:\Downloads\Dell-RAID.EXE"), "A vendor .exe was not recognised");
		string advice = DriverArchive.ExeAdvice(@"C:\Downloads\Dell-RAID.exe");
		Check(advice.Contains("Dell-RAID.exe /s /e=") && advice.Contains("/EXTRACT=YES") && advice.Contains("-extract") && advice.Contains("/e /f "), "The .exe advice lacks a vendor command");
		File.WriteAllText(Path.Combine(root, "setup.exe"), "MZ");
		MustFail(() => DriverArchive.Unpack(Path.Combine(root, "setup.exe"), System.Threading.CancellationToken.None), "Only .zip, .cab and .msi");
		DriverArchive.CleanUp();
		Check(!Directory.Exists(DriverArchive.Root), "Unpacked downloads were not removed");
		// One Browse... for both: a folder, "Use this folder" inside a folder, an .inf (its folder), or a download.
		Check(InfPicker.ResolveBrowse(package) == (package, null), "A folder was not taken as the folder");
		Check(InfPicker.ResolveBrowse(Path.Combine(package, InfPicker.UseThisFolder)) == (package, null), "\"Use this folder\" did not choose the folder shown");
		Check(InfPicker.ResolveBrowse(Path.Combine(package, "raid.inf")) == (package, null), "An .inf did not choose its folder");
		Check(InfPicker.ResolveBrowse(zip) == (null, zip), "A download was not taken as a file");
		Check(InfPicker.ResolveBrowse(Path.Combine(package, "missing.zip")) == (null, null), "A missing file was accepted");
		string downloadsFolder = Path.Combine(Path.GetTempPath(), "GeckoFE-hint-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(downloadsFolder);
		try
		{
			Check(InfPicker.DownloadsHint(downloadsFolder) == "", "A folder without downloads gave a hint");
			foreach (string name in new[] { "x64.zip", "realtek.cab", "surface.msi", "sp1.exe", "notes.txt" })
			{
				File.WriteAllText(Path.Combine(downloadsFolder, name), "x");
			}
			string hint = InfPicker.DownloadsHint(downloadsFolder);
			Check(hint.Contains("this folder has 4:") && hint.Contains("realtek.cab, sp1.exe, surface.msi and 1 more") && !hint.Contains("notes.txt") &&
				hint.Contains("press Browse... and choose it"), "The downloads hint was wrong: " + hint);
		}
		finally
		{
			Directory.Delete(downloadsFolder, true);
		}
		string elsewhere = Path.Combine(Path.GetTempPath(), "Documents", InfPicker.UseThisFolder + ".zip");
		Check(InfPicker.BrowsePath(InfPicker.UseThisFolder, package, elsewhere) == package, "\"Use this folder\" did not choose the folder the dialog showed");
		Check(InfPicker.BrowsePath(InfPicker.UseThisFolder + ".zip", package, null) == package, "\"Use this folder\" with an added extension did not choose the folder shown");
		Check(InfPicker.BrowsePath("x64.zip", package, zip) == zip, "A chosen download was not used");
		Check(InfPicker.BrowsePath("raid.inf", package, null) == Path.Combine(package, "raid.inf"), "A typed name was not taken in the folder shown");
	}

	private static void MountListing()
	{
		// As reported after the failed cancel of 26/10/2026.
		string info = "Deployment Image Servicing and Management tool\r\nVersion: 10.0.26100.9549\r\n\r\nMounted images:\r\n\r\n" +
			"Mount Dir : C:\\Users\\x\\Downloads\\GeckoFE Builder\\build\\clean-20261026-132712\\mount\r\n" +
			"Image File : C:\\Users\\x\\Downloads\\GeckoFE Builder\\build\\clean-20261026-132712\\media\\sources\\boot.wim\r\n" +
			"Image Index : 1\r\nMounted Read/Write : Yes\r\nStatus : Invalid\r\n\r\nThe operation completed successfully.\r\n";
		Check(BuildRunner.MountListed(info, @"C:\Users\x\Downloads\GeckoFE Builder\build\clean-20261026-132712\mount"), "The mount was not recognised");
		Check(!BuildRunner.MountListed(info, @"C:\Users\x\Downloads\GeckoFE Builder\build\clean-20261026-140000\mount"), "Another build's mount was taken for this one");
		Check(!BuildRunner.MountListed("No mounted images found.\r\n", @"C:\a\mount"), "An empty listing reported a mount");
		// The hive DISM left loaded after the cancel of 26/10/2026, beside the system's own.
		string mount = @"C:\Users\x\Downloads\GeckoFE Builder\build\clean-20261026-132712\mount";
		string dismHive = "{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/Users/x/Downloads/GeckoFE Builder/build/clean-20261026-132712/mount/Windows/system32/config/SOFTWARE";
		string[] found = BuildRunner.HivesUnder(mount, new[]
		{
			(@"\REGISTRY\MACHINE\SOFTWARE", @"\Device\HarddiskVolume3\Windows\System32\config\SOFTWARE"),
			(@"\REGISTRY\MACHINE\" + dismHive, @"\Device\HarddiskVolume3\Users\x\Downloads\GeckoFE Builder\build\clean-20261026-132712\mount\Windows\System32\config\SOFTWARE"),
			(@"\REGISTRY\MACHINE\GeckoFE_0123", @"\Device\HarddiskVolume3\Users\x\Downloads\GeckoFE Builder\build\clean-20261026-132712\mount\Windows\System32\config\SYSTEM"),
			(@"\REGISTRY\USER\S-1-5-21-1", @"\Device\HarddiskVolume3\Users\x\NTUSER.DAT"),
			(@"\REGISTRY\MACHINE\OTHER", @"\Device\HarddiskVolume3\Users\x\Downloads\GeckoFE Builder\build\clean-20261026-132712\mount2\X")
		});
		Check(found.SequenceEqual(new[] { dismHive, "GeckoFE_0123" }), "Hives under the mount: " + string.Join(", ", found));
	}

	private static void UsbEligibility()
	{
		UsbDisk Disk(int number, int bus = UsbWriter.UsbBus, long size = 16L << 30, bool boot = false, bool system = false, bool readOnly = false) =>
			new UsbDisk { Number = number, BusType = bus, Size = size, IsBoot = boot, IsSystem = system, IsReadOnly = readOnly, Model = "Disk" + number };
		UsbDisk[] disks =
		{
			Disk(0, bus: 17),            // NVMe internal disk
			Disk(1),                     // a USB stick: offered
			Disk(2, system: true),       // Windows To Go style USB: never
			Disk(3),                     // the USB disk the builder is on: never
			Disk(4, size: 512L << 20),   // too small
			Disk(5, readOnly: true),     // write-protected
			Disk(6, boot: true),
			Disk(7, size: 64L << 30)     // a large USB disk: offered
		};
		List<UsbDisk> eligible = UsbWriter.Eligible(disks, builderDisk: 3, mediaBytes: 700L << 20);
		Check(eligible.Select(d => d.Number).SequenceEqual(new[] { 1, 7 }), "Wrong disks offered: " + string.Join(",", eligible.Select(d => d.Number)));
		Check(UsbWriter.Eligible(new[] { Disk(1, size: 1L << 30) }, null, 1000L << 20).Count == 0, "A disk too small for the media was offered");
	}

	private static void UsbDiskPartScript()
	{
		Check(UsbWriter.CleanScript(4) == "select disk 4\r\nclean\r\nexit\r\n", "Clean script");
		string gpt = UsbWriter.PartitionScript(4, 16L << 30, UsbLayout.Gpt, null);
		Check(gpt == "rescan\r\nselect disk 4\r\nconvert gpt\r\ncreate partition primary\r\nexit\r\n", "GPT partition script: " + gpt);
		Check(!UsbWriter.PartitionScript(4, 16L << 30, UsbLayout.Gpt, UsbLayout.Gpt).Contains("convert"), "A disk already GPT after clean was converted again");
		Check(UsbWriter.PartitionScript(4, 16L << 30, UsbLayout.Gpt, UsbLayout.Mbr).Contains("convert gpt\r\n"), "An MBR disk was not converted to GPT");
		Check(UsbWriter.PartitionScript(4, 16L << 30, UsbLayout.Mbr, null).Contains("convert mbr\r\n"), "MBR was not used when chosen");
		Check(!UsbWriter.PartitionScript(4, 16L << 30, UsbLayout.Mbr, UsbLayout.Mbr).Contains("convert"), "A disk already MBR after clean was converted again");
		string format = UsbWriter.FormatScript(4, 2, UsbLayout.Gpt);
		Check(format == "rescan\r\nselect disk 4\r\nselect partition 2\r\nformat fs=fat32 quick label=\"GECKOFE\"\r\nassign\r\nexit\r\n", "GPT format script: " + format);
		Check(UsbWriter.FormatScript(4, 1, UsbLayout.Mbr).Contains("select partition 1\r\nactive\r\nformat"), "The MBR partition was not made active");
		Check(UsbWriter.Printable("0000000005\u0001\u0002 ") == "0000000005", "Control characters kept in a serial number");
		Check(UsbWriter.PartitionScript(9, 128L << 30, UsbLayout.Gpt, null).Contains("create partition primary size=32768\r\n"), "A large disk was not limited to 32 GB");
	}

	private static void UsbCopyVerified()
	{
		string media = NewDirectory(root, "media");
		Directory.CreateDirectory(Path.Combine(media, "sources"));
		Directory.CreateDirectory(Path.Combine(media, "EFI", "Boot"));
		File.WriteAllBytes(Path.Combine(media, "sources", "boot.wim"), Enumerable.Range(0, 5 << 20).Select(i => (byte)i).ToArray());
		File.WriteAllText(Path.Combine(media, "EFI", "Boot", "bootx64.efi"), "efi");
		File.WriteAllText(Path.Combine(media, "bootmgr"), "bootmgr");
		Check(UsbWriter.MediaBytes(media) == (5 << 20) + 3 + 7, "Media size wrong");
		string usb = NewDirectory(root, "usb");
		long last = -1, total = 0;
		int files = UsbWriter.CopyVerified(media, usb, (done, all, file) => { last = done; total = all; }, System.Threading.CancellationToken.None);
		Check(files == 3 && last == total && File.ReadAllText(Path.Combine(usb, "EFI", "Boot", "bootx64.efi")) == "efi" &&
			new FileInfo(Path.Combine(usb, "sources", "boot.wim")).Length == 5 << 20, "Media not copied completely");
		string again = NewDirectory(root, "usb");
		using System.Threading.CancellationTokenSource cancel = new System.Threading.CancellationTokenSource();
		cancel.Cancel();
		MustFail(() => UsbWriter.CopyVerified(media, again, (d, a, f) => { }, cancel.Token));
	}

	private static void ParsesSuccess()
	{
		BuildOutput output = new BuildOutput();
		foreach (string line in new[]
		{
			@"GeckoFE x64 build - log: C:\GeckoFE Builder\build\logs\GeckoFE-x64-build-1.log",
			"[1/5] Preflight checks",
			"      414 pinned inputs verified; ADK 10.1.26100.9457, WinPE 10.0.26100.1; 1 extra driver package (12 s)",
			"[2/5] Verifying the prebuilt application bundle",
			"      GeckoFE 1.0 for x64; 249 files match bundle.json; .NET 10.0.13 (3 s)",
			"[3/5] Creating a fresh ADK workspace",
			"WARNING: something on stderr",
			"",
			"Build complete in 14:02.",
			@"  Media:   C:\GeckoFE Builder\media",
			@"  ISO:     C:\GeckoFE Builder\GeckoFE_x64.iso",
			"  SHA-256: ABC123",
			"  Additions: 1 extra driver package (recorded in GeckoFE-Build.json on the media).",
			"  Boot-test the image on the intended hardware before forensic use."
		})
		{
			output.Read(line);
		}
		Check(output.LogPath == @"C:\GeckoFE Builder\build\logs\GeckoFE-x64-build-1.log", "Log path not read");
		Check(output.Steps.Count == 3 && output.Steps[0].Total == 5 && output.Steps[1].Title == "Verifying the prebuilt application bundle", "Steps not read");
		Check(output.Steps[0].Result.StartsWith("414 pinned inputs") && output.Steps[2].Result == null, "Step results not read");
		Check(output.Completed && output.Media == @"C:\GeckoFE Builder\media" && output.Iso == @"C:\GeckoFE Builder\GeckoFE_x64.iso" && output.IsoSha256 == "ABC123", "Published outputs not read");
		Check(output.Additions.StartsWith("1 extra driver") && output.Error == null, "Additions line not read");
		var rows = ResultBlock.BuildDetails(TimeSpan.FromSeconds(842), output);
		Check(rows.Count == 5 && rows[0] == ("Time taken:", "14m 2s") && rows[3] == ("ISO SHA-256:", "ABC123") && rows[4].Label == "Additions:",
			"The build result's details are wrong");
		var usb = ResultBlock.UsbDetails(TimeSpan.FromSeconds(95), "Disk 3: Kingston DataTraveler (57.8 GiB)", @"E:\", "GPT");
		Check(usb.Count == 5 && usb[0] == ("Time taken:", "1m 35s") && usb[2] == ("Drive:", @"E:\") && usb[3] == ("Partition scheme:", "GPT"),
			"The USB result's details are wrong");
		using (System.Windows.Forms.Form form = new System.Windows.Forms.Form())
		{
			using System.Windows.Forms.Control block = ResultBlock.Create(form, "BUILD COMPLETE", true, rows, ResultBlock.Reminder);
			Check(block.Controls.Count == 5, "The result block is missing a part");
		}
	}

	private static void WizardPages()
	{
		BuilderFolder builder = BuilderFolder.Open(NewBuilderFolder());
		using BuilderForm wizard = new BuilderForm(builder);
		Check(BuilderForm.StepNames.Length == 5 && BuilderForm.StepNames[0] == "Prerequisites" && BuilderForm.StepNames[4] == "Write to USB", "The wizard does not have the five steps");
		List<Check> prerequisites = Prerequisites.Run(builder);
		Check(prerequisites.Single(c => c.Name == "Administrator rights").NeedsRestart && prerequisites.Count(c => c.NeedsRestart) == 1,
			"Only administrator rights should need the Builder reopened (no recheck button)");
		Check(Prerequisites.Recheck(builder, Prerequisites.FreeSpaceName).Name == "Free disk space (minimum 15 GB required)", "Recheck does not re-run the one prerequisite");
		Check(Prerequisites.FreeSpaceDetail(672L << 30, "C:\\") == "672 GB available" &&
			Prerequisites.FreeSpaceDetail(9L << 30, "C:\\") == "9 GB available on C:\\. Free some space or move GeckoFE Builder to another drive.", "Free disk space wording");
		Check(Prerequisites.DriveFormatDetail("NTFS", "C:\\") == "C:\\ is NTFS." && !Prerequisites.DriveFormatSupported("exFAT") &&
			Prerequisites.DriveFormatDetail("exFAT", "G:\\") == "G:\\ is exFAT. Windows can only build the image on an NTFS drive: move GeckoFE Builder to a folder on C: or another NTFS drive.",
			"NTFS drive wording, and exFAT refused (copype's DISM mount cannot be read there)");
		Check(prerequisites.Any(c => c.Name == Prerequisites.DriveFormatName), "The NTFS drive prerequisite is missing");
		Check(prerequisites.All(c => c.Name != "GeckoFE Builder" && c.Name != "Segoe UI font"), "Builder files and fonts are no longer prerequisites");
		// BuilderFolder files are checked at start-up: every pinned input (not FTK Imager's translations or Defender scripts) and every bundle file.
		Check(builder.MissingFiles().Count == 0, "A complete fixture builder reported missing files");
		string builderRoot = NewBuilderFolder();
		File.WriteAllText(Path.Combine(builderRoot, "engine", "components", "build", "clean-inputs.json"),
			"{\"Schema\":1,\"Files\":[{\"Path\":\"fonts\\\\OpenSans-Regular.ttf\",\"SHA256\":\"0\"},{\"Path\":\"FTK Imager\\\\langs\\\\de.lng\",\"SHA256\":\"0\"},{\"Path\":\"FTK Imager\\\\Defender_Exclusion\\\\DefenderExclusions_Bulk_REMOVE.ps1\",\"SHA256\":\"0\"},{\"Path\":\"FTK Imager\\\\FTK Imager.exe\",\"SHA256\":\"0\"}]}");
		File.WriteAllText(Path.Combine(builderRoot, "engine", "app-bundle", "bundle.json"), "{\"Schema\":1,\"Version\":\"1.0\",\"Files\":[{\"Path\":\"DiskTool.exe\",\"SHA256\":\"0\"}]}");
		List<string> missing = BuilderFolder.Open(builderRoot).MissingFiles();
		Check(missing.Count == 2 && missing.Contains(@"engine\components\fonts\OpenSans-Regular.ttf") && missing.Contains(@"engine\app-bundle\DiskTool.exe"),
			"Missing builder files not found exactly: " + string.Join(", ", missing));
		Check(wizard.CanLeave(1) && wizard.CanLeave(2), "Next is locked on an optional page");
		Check(wizard.CanLeave(3) == builder.HasMedia, "Next on the Build page does not follow whether a build exists");
		Check(!builder.HasMedia && !wizard.CanLeave(3), "Next on the Build page is allowed with no build");
		Check(!wizard.CanLeave(4), "Next is offered after the last page");
	}

	private static void ParsesFailure()
	{
		BuildOutput output = new BuildOutput();
		foreach (string line in new[]
		{
			"GeckoFE x64 build - log: C:\\GeckoFE Builder\\build\\logs\\a.log",
			"[1/5] Preflight checks",
			"",
			"Build failed: Clean-build input hash differs: startup\\Startup.cmd.",
			"Full log: C:\\GeckoFE Builder\\build\\logs\\b.log"
		})
		{
			output.Read(line);
		}
		Check(!output.Completed && output.Error == "Clean-build input hash differs: startup\\Startup.cmd." && output.LogPath == "C:\\GeckoFE Builder\\build\\logs\\b.log",
			"Failure not read");
		Check(output.Steps.Single().Result == null, "An empty line was taken as a step result");
	}

	private static void ReadsWimVersion()
	{
		string xml = "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>26100</BUILD><SPBUILD>1</SPBUILD></VERSION></WINDOWS></IMAGE></WIM>";
		byte[] metadata = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
		byte[] header = new byte[0xD0];
		Encoding.ASCII.GetBytes("MSWIM\0\0\0").CopyTo(header, 0);
		BitConverter.GetBytes((long)metadata.Length).CopyTo(header, 0x48);
		header[0x4F] = 0x02; // a flags byte in the size field must be ignored
		BitConverter.GetBytes((long)header.Length).CopyTo(header, 0x50);
		string wim = Path.Combine(root, "fixture.wim");
		File.WriteAllBytes(wim, header.Concat(metadata).ToArray());
		Check(Prerequisites.WimVersion(wim) == "10.0.26100.1", "WIM version not read");
		File.WriteAllBytes(wim, new byte[0x100]);
		MustFail(() => Prerequisites.WimVersion(wim), "Not a WIM");
	}

	/// <summary>A minimal GeckoFE Builder: bundle.json, the build script and a standard FTK Imager.</summary>
	private static string NewBuilderFolder()
	{
		string builder = NewDirectory(root, "builder");
		Directory.CreateDirectory(Path.Combine(builder, "engine", "app-bundle"));
		File.WriteAllText(Path.Combine(builder, "engine", "app-bundle", "bundle.json"), "{\"Schema\":1,\"Version\":\"1.0\",\"Architecture\":\"x64\",\"DotNet\":\"10.0.13\",\"Files\":[]}");
		File.WriteAllText(Path.Combine(builder, "engine", "Build-GeckoFE.ps1"), "# fixture");
		Directory.CreateDirectory(Path.Combine(builder, "engine", "components", "build"));
		File.WriteAllText(Path.Combine(builder, "engine", "components", "build", "CleanImage.ps1"), "# fixture");
		File.WriteAllText(Path.Combine(builder, "engine", "components", "build", "clean-inputs.json"),
			"{\"Schema\":1,\"WindowsVersion\":\"10.0.26100.1\",\"AdkRelease\":\"10.1.26100.9457\",\"Files\":[]}");
		foreach (string name in BuilderFolder.FtkNames)
		{
			Directory.CreateDirectory(Path.Combine(builder, "engine", "components", name));
			File.WriteAllText(Path.Combine(builder, "engine", "components", name, "FTK Imager.exe"), "standard");
		}
		Directory.CreateDirectory(Path.Combine(builder, "extras", "drivers"));
		return builder;
	}

	private static void OpensBuilderFolder()
	{
		string path = NewBuilderFolder();
		BuilderFolder builder = BuilderFolder.Open(path + "\\");
		Check(builder != null && builder.Version == "1.0" && builder.DotNet == "10.0.13" && builder.Root == path && builder.Engine == Path.Combine(path, "engine") && builder.BuildScript == Path.Combine(path, "engine", "Build-GeckoFE.ps1"), "BuilderFolder not opened, or its engine folder is wrong");
		Check(builder.QualifiedWinPE == "10.0.26100.1" && builder.TestedAdk == "10.1.26100.9457", "Qualified versions not read from clean-inputs.json");
		Directory.CreateDirectory(Path.Combine(path, "engine", "components", "C#"));
		Check(BuilderFolder.Open(path) == null, "A source tree was taken for GeckoFE Builder");
		Check(BuilderFolder.Open(root) == null, "A folder without bundle.json was taken for GeckoFE Builder");
	}

	private static string NewDriver(string folder, string inf, bool catalogue = true, string architecture = "NTamd64")
	{
		Directory.CreateDirectory(folder);
		string path = Path.Combine(folder, inf);
		File.WriteAllText(path, "[Version]\r\nClass=SCSIAdapter\r\nProvider=Vendor\r\nCatalogFile=raid.cat\r\nDriverVer=01/01/2026,3.2.1\r\n[Manufacturer]\r\n%V%=Models," + architecture + "\r\n");
		if (catalogue)
		{
			File.WriteAllText(Path.Combine(folder, "raid.cat"), "catalogue");
		}
		File.WriteAllText(Path.Combine(folder, "raid.sys"), "driver");
		return path;
	}

	private static void ManagesDrivers()
	{
		BuilderFolder builder = BuilderFolder.Open(NewBuilderFolder());
		string downloads = NewDirectory(root, "downloads");
		MustFail(() => builder.AddDriver(NewDriver(Path.Combine(downloads, "nocat"), "raid.inf", catalogue: false)), "signature catalogue");
		MustFail(() => builder.AddDriver(NewDriver(Path.Combine(downloads, "arm"), "raid.inf", architecture: "NTarm64")), "64-bit");
		// A 32-bit driver whose INF names its catalogue as CatalogFile.NT (Realtek rt640x86.inf from a Catalog
		// .cab, 2026-11-26) is refused as 32-bit, not as missing its catalogue.
		string x86 = NewDriver(Path.Combine(downloads, "x86"), "rt640x86.inf", architecture: "NTx86.10.0");
		File.WriteAllText(x86, File.ReadAllText(x86).Replace("CatalogFile=", "CatalogFile.NT="));
		MustFail(() => builder.AddDriver(x86), "not 64-bit");
		// An x64 driver that names its catalogue as CatalogFile.NT is accepted.
		string nt = NewDriver(Path.Combine(downloads, "nt"), "net.inf");
		File.WriteAllText(nt, File.ReadAllText(nt).Replace("CatalogFile=", "CatalogFile.NT="));
		BuilderFolder.CheckDriver(nt);
		Check(BuilderFolder.Catalog64("[Version]\r\nCatalogFile.NTx86=a.cat\r\nCatalogFile.NTamd64=b.cat\r\n") == "b.cat" &&
			BuilderFolder.Catalog64("[Version]\r\nCatalogFile.NT=c.cat\r\n") == "c.cat" && BuilderFolder.Catalog64("[Version]\r\n") == null,
			"The x64 catalogue is CatalogFile.NTamd64, else CatalogFile.NT, else CatalogFile");
		string good = NewDriver(Path.Combine(downloads, "Vendor RAID"), "raid.inf");
		Directory.CreateDirectory(Path.Combine(downloads, "Vendor RAID", "x64"));
		File.WriteAllText(Path.Combine(downloads, "Vendor RAID", "x64", "extra.dll"), "nested");
		string first = builder.AddDriver(good);
		string second = builder.AddDriver(good);
		Check(Path.GetFileName(first) == "Vendor RAID" && Path.GetFileName(second) == "Vendor RAID (2)", "Package folders not named uniquely");
		Check(File.Exists(Path.Combine(first, "raid.cat")) && File.Exists(Path.Combine(first, "x64", "extra.dll")), "The whole package folder was not copied");
		MustFail(() => builder.AddDriver(Path.Combine(first, "raid.inf")), "already in the extras folder");
		var listed = builder.Drivers();
		InfInfo original = listed.SingleOrDefault(d => d.Relative == @"Vendor RAID\raid.inf");
		Check(listed.Count == 2 && original != null && original.Class == "SCSIAdapter" && original.Version == "3.2.1", "Extra drivers not listed");
		builder.RemoveDriver(original);
		Check(!Directory.Exists(first) && Directory.Exists(second) && builder.Drivers().Count == 1, "Driver package not removed");
	}

	private static void ManagesFtk()
	{
		BuilderFolder builder = BuilderFolder.Open(NewBuilderFolder());
		Check(builder.FtkImagers().All(f => f.ReplacementVersion == null && f.StandardVersion != "missing"), "Standard FTK Imager not found");
		string installed = NewDirectory(root, "ftk-install");
		MustFail(() => builder.SetFtk("FTK Imager", installed), "no FTK Imager.exe");
		// GeckoFE is 64-bit WinPE: a 32-bit FTK Imager (3.3.0.5 on 2026-11-25) cannot start there.
		File.WriteAllText(Path.Combine(installed, "FTK Imager.exe"), "not a program");
		MustFail(() => builder.SetFtk("FTK Imager", installed), "not a Windows program");
		File.WriteAllBytes(Path.Combine(installed, "FTK Imager.exe"), FakeProgram(0x014C, "x86"));
		MustFail(() => builder.SetFtk("FTK Imager", installed), "32-bit (x86)");
		Check(!Directory.Exists(Path.Combine(builder.Extras, "FTK Imager")), "A refused FTK Imager was copied");
		byte[] replacement = FakeProgram(BuilderFolder.MachineX64, "replacement");
		File.WriteAllBytes(Path.Combine(installed, "FTK Imager.exe"), replacement);
		Directory.CreateDirectory(Path.Combine(installed, "langs"));
		File.WriteAllText(Path.Combine(installed, "langs", "en.dll"), "lang");
		builder.SetFtk("FTK Imager", installed);
		Check(File.ReadAllBytes(Path.Combine(builder.Extras, "FTK Imager", "FTK Imager.exe")).SequenceEqual(replacement) && File.Exists(Path.Combine(builder.Extras, "FTK Imager", "langs", "en.dll")),
			"Replacement FTK Imager not copied");
		Check(builder.FtkImagers().Single().ReplacementVersion != null, "Replacement FTK Imager not reported");
		MustFail(() => builder.SetFtk("FTK Imager", Path.Combine(builder.Extras, "FTK Imager")), "outside the GeckoFE Builder folder");
		MustFail(() => builder.SetFtk("FTK Imager Bitlocker", installed), "Unknown FTK Imager copy");
		MustFail(() => builder.SetFtk("FTK Imager", Path.Combine(builder.Engine, "components", "FTK Imager")), "outside the GeckoFE Builder folder");
		builder.ClearFtk("FTK Imager");
		Check(!Directory.Exists(Path.Combine(builder.Extras, "FTK Imager")) && File.Exists(Path.Combine(installed, "FTK Imager.exe")), "Standard FTK Imager not restored, or the source was changed");
	}

	/// <summary>The smallest file with a Windows program header (MZ, PE) for <paramref name="machine"/>, then a marker.</summary>
	private static byte[] FakeProgram(ushort machine, string marker)
	{
		byte[] program = new byte[0x80 + marker.Length];
		program[0] = (byte)'M';
		program[1] = (byte)'Z';
		BitConverter.GetBytes(0x40).CopyTo(program, 0x3C);
		new byte[] { (byte)'P', (byte)'E', 0, 0 }.CopyTo(program, 0x40);
		BitConverter.GetBytes(machine).CopyTo(program, 0x44);
		System.Text.Encoding.ASCII.GetBytes(marker).CopyTo(program, 0x80);
		return program;
	}

	private static void UnsafePaths()
	{
		Check(Prerequisites.UnsafePathCharacters(@"C:\GeckoFE Builder") == null, "A plain path was flagged");
		Check(Prerequisites.UnsafePathCharacters(@"C:\Cases & Kits\100%") == "% &", "Unsafe characters not found");
	}
}
