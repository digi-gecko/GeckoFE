using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace GeckoFE;

/// <summary>
/// Unpacks a driver download (.zip, .cab or .msi) into a temporary folder so its INF files can be
/// searched and added like a folder's. Nothing is run from the download: a .zip is read by .NET,
/// a .cab by Windows' expand.exe and an .msi by an administrative extract (msiexec /a), which
/// copies its files without installing them. A vendor .exe is never run (see <see cref="ExeAdvice"/>).
/// </summary>
public static class DriverArchive
{
	/// <summary>The file types that can be unpacked, for the open dialog and the checks.</summary>
	public static readonly string[] Extensions = { ".zip", ".cab", ".msi" };

	/// <summary>Where downloads are unpacked; removed by <see cref="CleanUp"/>.</summary>
	public static string Root => Path.Combine(Path.GetTempPath(), "GeckoFE-DriverArchives");

	/// <summary>True for a file type <see cref="Unpack"/> accepts.</summary>
	public static bool CanUnpack(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

	/// <summary>True for a vendor installer, which GeckoFE does not run.</summary>
	public static bool IsInstaller(string path) => string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Unpacks <paramref name="archive"/> into a new folder under <see cref="Root"/> named after it,
	/// and returns that folder. Fails if nothing was unpacked.
	/// </summary>
	public static string Unpack(string archive, CancellationToken token)
	{
		archive = Path.GetFullPath(archive);
		Require.That(File.Exists(archive), "File not found: " + archive);
		Require.That(CanUnpack(archive), "Only .zip, .cab and .msi files can be unpacked: " + archive);
		string name = Path.GetFileNameWithoutExtension(archive);
		string target = Path.Combine(Root, Guid.NewGuid().ToString("N").Substring(0, 8), name);
		Directory.CreateDirectory(target);
		switch (Path.GetExtension(archive).ToLowerInvariant())
		{
			case ".zip":
				// Refuses entries that would land outside the target folder.
				ZipFile.ExtractToDirectory(archive, target);
				break;
			case ".cab":
				// -R keeps the stored file name even for a one-file .cab (without it expand names that file after the .cab).
				Run(Path.Combine(Environment.SystemDirectory, "expand.exe"), "-R \"" + archive + "\" -F:* \"" + target + "\"", token);
				break;
			case ".msi":
				// An administrative extract copies the package's files; it installs nothing.
				Run(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "/a \"" + archive + "\" /qn TARGETDIR=\"" + target + "\"", token);
				break;
		}
		token.ThrowIfCancellationRequested();
		Require.That(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Any(), "Nothing could be unpacked from " + Path.GetFileName(archive) + ".");
		return target;
	}

	/// <summary>Removes every unpacked download; best effort (a file still in use stays until the next clean-up).</summary>
	public static void CleanUp()
	{
		try
		{
			if (Directory.Exists(Root))
			{
				Directory.Delete(Root, recursive: true);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Log.Info("Driver", "Unpacked driver downloads not all removed: " + ex.Message);
		}
	}

	/// <summary>Why a vendor .exe is not run, and the extract commands of the common vendors.</summary>
	public static string ExeAdvice(string exe)
	{
		string file = Path.GetFileName(exe);
		return file + " is a vendor installer. GeckoFE Builder does not run installers: it would run the vendor's program " +
			"with administrator rights on this computer, and some install the driver here instead of unpacking it." + Environment.NewLine + Environment.NewLine +
			"Unpack it yourself, then press Browse... and choose the unpacked folder. Open a Command Prompt in the folder " +
			"with the .exe and run the command for its vendor:" + Environment.NewLine + Environment.NewLine +
			"Dell:  " + file + " /s /e=C:\\Drivers\\Unpacked" + Environment.NewLine +
			"HP:  " + file + " /e /f C:\\Drivers\\Unpacked /s" + Environment.NewLine +
			"Intel:  " + file + " -extract C:\\Drivers\\Unpacked  (older packages: -a -p C:\\Drivers\\Unpacked)" + Environment.NewLine +
			"Lenovo:  " + file + " /VERYSILENT /DIR=C:\\Drivers\\Unpacked /EXTRACT=YES" + Environment.NewLine + Environment.NewLine +
			"For other vendors, look on the download page for an extract option, or download the driver as a .zip, .cab or .msi instead.";
	}

	private static void Run(string program, string arguments, CancellationToken token)
	{
		using Process process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true })
			?? throw new InvalidOperationException("Could not start " + Path.GetFileName(program) + ".");
		while (!process.WaitForExit(200))
		{
			if (token.IsCancellationRequested)
			{
				try { process.Kill(); } catch (InvalidOperationException) { }
				token.ThrowIfCancellationRequested();
			}
		}
		Require.That(process.ExitCode == 0, Path.GetFileName(program) + " could not unpack the file (exit code " + process.ExitCode + ").");
	}
}
