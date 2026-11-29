using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace GeckoFE;

/// <summary>A disk as Windows' storage WMI (MSFT_Disk) reports it.</summary>
internal sealed class UsbDisk
{
	public int Number { get; init; }

	public string Model { get; init; } = "";

	public string Serial { get; init; } = "";

	public long Size { get; init; }

	/// <summary>MSFT_Disk.BusType: 7 is USB.</summary>
	public int BusType { get; init; }

	public bool IsBoot { get; init; }

	public bool IsSystem { get; init; }

	public bool IsReadOnly { get; init; }

	public string Description => "Disk " + Number + ": " + (Model == "" ? "USB disk" : Model) + ", " + UsbWriter.FormatSize(Size) +
		(Serial == "" ? "" : ", serial " + Serial);

	public override string ToString() => Description;
}

/// <summary>The USB disk's partition table.</summary>
internal enum UsbLayout
{
	/// <summary>GPT: UEFI computers only, including stricter firmware such as Microsoft Surface.</summary>
	Gpt,

	/// <summary>MBR with an active partition and bootsect's boot code: UEFI and legacy BIOS computers.</summary>
	Mbr
}

/// <summary>
/// Writes built GeckoFE media to a USB disk: one FAT32 partition on GPT (UEFI) or MBR (UEFI and
/// BIOS, with bootsect's boot code), the media files copied and each one's SHA-256 compared.
/// Only USB disks that hold neither Windows nor the builder are offered.
/// </summary>
internal static class UsbWriter
{
	public const int UsbBus = 7;

	/// <summary>Windows will not format a FAT32 volume larger than this, so bigger disks get a partition of this size.</summary>
	public const long Fat32Limit = 32L << 30;

	/// <summary>Disks smaller than this cannot hold the media.</summary>
	public const long MinimumSize = 1L << 30;

	public const string Label = "GECKOFE";

	/// <summary>Every disk Windows' storage WMI reports.</summary>
	public static List<UsbDisk> Disks()
	{
		List<UsbDisk> disks = new List<UsbDisk>();
		using ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
			"SELECT Number, FriendlyName, SerialNumber, Size, BusType, IsBoot, IsSystem, IsReadOnly FROM MSFT_Disk");
		using ManagementObjectCollection results = searcher.Get();
		foreach (ManagementObject disk in results)
		{
			using (disk)
			{
				disks.Add(new UsbDisk
				{
					Number = Convert.ToInt32(disk["Number"], CultureInfo.InvariantCulture),
					Model = Convert.ToString(disk["FriendlyName"], CultureInfo.InvariantCulture)?.Trim() ?? "",
					Serial = Printable(Convert.ToString(disk["SerialNumber"], CultureInfo.InvariantCulture)),
					Size = Convert.ToInt64(disk["Size"], CultureInfo.InvariantCulture),
					BusType = Convert.ToInt32(disk["BusType"], CultureInfo.InvariantCulture),
					IsBoot = disk["IsBoot"] is true,
					IsSystem = disk["IsSystem"] is true,
					IsReadOnly = disk["IsReadOnly"] is true
				});
			}
		}
		return disks;
	}

	/// <summary>
	/// The disks that may be written: USB, not holding Windows (boot or system), not the disk the
	/// builder is on, writable and big enough for the media.
	/// </summary>
	public static List<UsbDisk> Eligible(IEnumerable<UsbDisk> disks, int? builderDisk, long mediaBytes) =>
		disks.Where(d => d.BusType == UsbBus && !d.IsBoot && !d.IsSystem && !d.IsReadOnly && d.Number != builderDisk &&
			d.Size >= Math.Max(MinimumSize, mediaBytes + (64L << 20))).OrderBy(d => d.Number).ToList();

	/// <summary>The disk number holding a path's drive, or null.</summary>
	public static int? DiskOf(string path)
	{
		char letter = char.ToUpperInvariant(Path.GetPathRoot(Path.GetFullPath(path))[0]);
		using ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
			"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '" + letter + "'");
		using ManagementObjectCollection results = searcher.Get();
		foreach (ManagementObject partition in results)
		{
			using (partition)
			{
				return Convert.ToInt32(partition["DiskNumber"], CultureInfo.InvariantCulture);
			}
		}
		return null;
	}

	/// <summary>The DiskPart script that erases the disk's partition table.</summary>
	public static string CleanScript(int disk) => new StringBuilder()
		.AppendLine("select disk " + disk)
		.AppendLine("clean")
		.AppendLine("exit")
		.ToString();

	/// <summary>
	/// The DiskPart script that creates the one partition the media goes on. <c>clean</c> can leave
	/// a disk already GPT (or MBR), and DiskPart refuses to convert a disk to the style it already
	/// has ("The disk you specified is not MBR formatted"), so it converts only when
	/// <paramref name="currentStyle"/> differs.
	/// </summary>
	public static string PartitionScript(int disk, long size, UsbLayout layout, UsbLayout? currentStyle)
	{
		StringBuilder script = new StringBuilder()
			.AppendLine("rescan")
			.AppendLine("select disk " + disk);
		if (currentStyle != layout)
		{
			script.AppendLine(layout == UsbLayout.Gpt ? "convert gpt" : "convert mbr");
		}
		// Leave the rest of a large disk unallocated: FAT32 cannot be formatted beyond 32 GB.
		script.AppendLine(size > Fat32Limit ? "create partition primary size=" + (Fat32Limit >> 20) : "create partition primary");
		return script.AppendLine("exit").ToString();
	}

	/// <summary>
	/// The DiskPart script that formats the media partition and gives it a letter. It runs separately
	/// because on USB disks the new partition's volume often does not exist yet (format then fails
	/// with "There is no volume selected"); it rescans first, and is retried if the volume was not ready.
	/// </summary>
	public static string FormatScript(int disk, int partition, UsbLayout layout)
	{
		StringBuilder script = new StringBuilder()
			.AppendLine("rescan")
			.AppendLine("select disk " + disk)
			.AppendLine("select partition " + partition);
		if (layout == UsbLayout.Mbr)
		{
			script.AppendLine("active"); // BIOS boots the active partition
		}
		return script
			.AppendLine("format fs=fat32 quick label=\"" + Label + "\"")
			.AppendLine("assign")
			.AppendLine("exit")
			.ToString();
	}

	/// <summary>The disk's partition style (MSFT_Disk PartitionStyle: 1 MBR, 2 GPT), or null when uninitialised.</summary>
	private static UsbLayout? PartitionStyle(int disk)
	{
		using ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
			"SELECT PartitionStyle FROM MSFT_Disk WHERE Number = " + disk);
		using ManagementObjectCollection results = searcher.Get();
		foreach (ManagementObject found in results)
		{
			using (found)
			{
				int style = Convert.ToInt32(found["PartitionStyle"], CultureInfo.InvariantCulture);
				Log.Info("Builder", "Disk " + disk + " partition style after clean: " + style + " (0 raw, 1 MBR, 2 GPT).");
				return style switch { 1 => UsbLayout.Mbr, 2 => UsbLayout.Gpt, _ => null };
			}
		}
		return null;
	}

	/// <summary>
	/// The number of the partition the media goes on: the largest on the disk. On GPT, DiskPart may
	/// also create a small Microsoft Reserved partition, so the media partition is not always 1.
	/// </summary>
	private static int MediaPartition(int disk)
	{
		for (int attempt = 0; ; attempt++)
		{
			using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
				"SELECT PartitionNumber, Size FROM MSFT_Partition WHERE DiskNumber = " + disk))
			using (ManagementObjectCollection results = searcher.Get())
			{
				(int number, long size) largest = (0, 0);
				foreach (ManagementObject partition in results)
				{
					using (partition)
					{
						long size = Convert.ToInt64(partition["Size"], CultureInfo.InvariantCulture);
						if (size > largest.size)
						{
							largest = (Convert.ToInt32(partition["PartitionNumber"], CultureInfo.InvariantCulture), size);
						}
					}
				}
				if (largest.number > 0)
				{
					return largest.number;
				}
			}
			Require.That(attempt < 20, "The new USB partition was not found. Remove and reinsert the disk, then try again.");
			Thread.Sleep(500);
		}
	}

	/// <summary>The total size of the media's files; fails if a file is too big for FAT32.</summary>
	public static long MediaBytes(string media)
	{
		long total = 0;
		foreach (FileInfo file in new DirectoryInfo(media).EnumerateFiles("*", SearchOption.AllDirectories))
		{
			Require.That(file.Length < 4L << 30, "The media holds a file too large for a FAT32 USB disk: " + file.FullName);
			total += file.Length;
		}
		return total;
	}

	/// <summary>
	/// Copies every file under <paramref name="source"/> to <paramref name="target"/>, then reads
	/// both back and compares their SHA-256. Reports (bytes done, bytes total, file) as it goes.
	/// </summary>
	public static int CopyVerified(string source, string target, Action<long, long, string> progress, CancellationToken cancel)
	{
		FileInfo[] files = new DirectoryInfo(source).GetFiles("*", SearchOption.AllDirectories);
		long total = files.Sum(f => f.Length) * 2;
		long done = 0;
		byte[] buffer = new byte[4 << 20];
		foreach (FileInfo file in files)
		{
			cancel.ThrowIfCancellationRequested();
			string relative = file.FullName.Substring(source.TrimEnd('\\').Length + 1);
			string destination = Path.Combine(target, relative);
			Directory.CreateDirectory(Path.GetDirectoryName(destination));
			using (FileStream input = file.OpenRead())
			using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough))
			{
				int read;
				while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
				{
					cancel.ThrowIfCancellationRequested();
					output.Write(buffer, 0, read);
					done += read;
					progress(done, total, "Copying " + relative);
				}
			}
		}
		foreach (FileInfo file in files)
		{
			cancel.ThrowIfCancellationRequested();
			string relative = file.FullName.Substring(source.TrimEnd('\\').Length + 1);
			progress(done, total, "Verifying " + relative);
			Require.That(Sha256(file.FullName) == Sha256(Path.Combine(target, relative)),
				"The copy of " + relative + " on the USB disk does not match the media. The disk may be faulty; try another.");
			done += file.Length;
			progress(done, total, "Verifying " + relative);
		}
		return files.Length;
	}

	/// <summary>
	/// Erases <paramref name="disk"/> and writes the media to it. The disk is checked again first
	/// (same number, serial and size), so a USB disk swapped since it was chosen is never erased.
	/// </summary>
	public static string Write(UsbDisk disk, string media, UsbLayout layout, string bootsect, Action<long, long, string> progress, Action<string> step, CancellationToken cancel)
	{
		UsbDisk now = Disks().SingleOrDefault(d => d.Number == disk.Number);
		Require.That(now != null && now.Serial == disk.Serial && now.Size == disk.Size && now.BusType == UsbBus && !now.IsBoot && !now.IsSystem,
			"The USB disk changed since it was chosen. Refresh the list and choose it again.");
		long mediaBytes = MediaBytes(media);

		step("Erasing disk " + disk.Number + " and creating a " + layout.ToString().ToUpperInvariant() + " partition...");
		DiskPart(CleanScript(disk.Number));
		UsbLayout? style = PartitionStyle(disk.Number);
		try
		{
			DiskPart(PartitionScript(disk.Number, disk.Size, layout, style));
		}
		catch (InvalidOperationException ex)
		{
			// Storage WMI can report the style from before the clean; try the other choice once.
			Log.Error("Builder", "Creating the partition failed; retrying with the conversion " + (style == layout ? "added" : "skipped") + ".", ex);
			DiskPart(PartitionScript(disk.Number, disk.Size, layout, style == layout ? null : layout));
		}
		int partition = MediaPartition(disk.Number);
		step("Formatting partition " + partition + " as FAT32...");
		for (int attempt = 1; ; attempt++)
		{
			try
			{
				DiskPart(FormatScript(disk.Number, partition, layout));
				break;
			}
			catch (InvalidOperationException ex) when (attempt < 3)
			{
				// The partition exists but its volume was not ready to format: give Windows a moment.
				Log.Error("Builder", "DiskPart format failed; retrying.", ex);
				step("Waiting for Windows to finish creating the partition, then formatting it (attempt " + (attempt + 1) + ")...");
				Thread.Sleep(3000);
			}
		}

		string root = null;
		for (int attempt = 0; attempt < 30 && root == null; attempt++)
		{
			root = Volume(disk.Number);
			if (root == null)
			{
				Thread.Sleep(500);
			}
		}
		Require.That(root != null, "The new USB partition did not get a drive letter. Remove and reinsert the disk, then try again.");
		Require.That(new DriveInfo(root).AvailableFreeSpace > mediaBytes, "The new USB partition is too small for the media.");

		step("Copying the media to " + root + " and checking every file...");
		int files = CopyVerified(media, root, progress, cancel);

		if (layout == UsbLayout.Mbr)
		{
			if (bootsect != null && File.Exists(bootsect))
			{
				step("Making the disk bootable on BIOS computers...");
				Run(bootsect, "/nt60 " + root.TrimEnd('\\') + " /force /mbr", "bootsect");
			}
			else
			{
				step("bootsect.exe was not found in the ADK: the disk boots on UEFI computers only.");
			}
		}
		Log.Info("Builder", "Wrote " + files + " media files to " + disk.Description + " (" + root + ").");
		return root;
	}

	/// <summary>The drive root of the first lettered partition on a disk, or null.</summary>
	private static string Volume(int disk)
	{
		using ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
			"SELECT DriveLetter FROM MSFT_Partition WHERE DiskNumber = " + disk);
		using ManagementObjectCollection results = searcher.Get();
		foreach (ManagementObject partition in results)
		{
			using (partition)
			{
				if (partition["DriveLetter"] is char letter && letter != '\0')
				{
					return letter + ":\\";
				}
			}
		}
		return null;
	}

	private static void DiskPart(string commands)
	{
		string script = Path.Combine(Path.GetTempPath(), "GeckoFE-usb-" + Guid.NewGuid().ToString("N") + ".txt");
		File.WriteAllText(script, commands, Encoding.ASCII);
		try
		{
			Run(Path.Combine(Environment.SystemDirectory, "diskpart.exe"), "/s \"" + script + "\"", "DiskPart");
		}
		finally
		{
			File.Delete(script);
		}
	}

	private static void Run(string program, string arguments, string name)
	{
		using Process process = Process.Start(new ProcessStartInfo(program, arguments)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		});
		string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
		process.WaitForExit();
		Log.Info("Builder", name + " " + arguments + ": exit " + process.ExitCode + Environment.NewLine + output);
		Require.That(process.ExitCode == 0, name + " failed (exit code " + process.ExitCode + "). Details are in the Builder log." +
			Environment.NewLine + string.Join(Environment.NewLine, output.Split('\n').Select(l => l.Trim()).Where(l => l != "").TakeLast(4)));
	}

	private static string Sha256(string path)
	{
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4 << 20, FileOptions.SequentialScan);
		return Convert.ToHexString(SHA256.HashData(stream));
	}

	/// <summary>Device text without the control characters some USB bridges put in serial numbers.</summary>
	public static string Printable(string text) =>
		new string((text ?? "").Where(c => !char.IsControl(c) && c != '�').ToArray()).Trim();

	public static string FormatSize(long bytes) =>
		bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture) + " GB" : (bytes >> 20) + " MB";
}
