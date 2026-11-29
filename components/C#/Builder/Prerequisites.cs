using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace GeckoFE;

internal enum CheckState
{
	Passed,
	Warning,
	Failed
}

/// <summary>One thing the computer needs before it can build, and how to put it right.</summary>
internal sealed class Check
{
	public string Name { get; init; }

	public CheckState State { get; init; }

	public string Detail { get; init; }

	/// <summary>A web page that helps fix a failed check, or null.</summary>
	public string Link { get; init; }

	/// <summary>True when only reopening the Builder can change the result (administrator rights), so it has no Resolved button.</summary>
	public bool NeedsRestart { get; init; }
}

/// <summary>
/// What a GeckoFE Builder build needs: administrator rights, the Windows ADK with its WinPE add-on (the
/// version GeckoFE is qualified against), disk space, the host font the image copies and a
/// complete builder. The build script checks all of these again, with every file's hash.
/// </summary>
internal static class Prerequisites
{
	public const string AdkPage = "https://learn.microsoft.com/windows-hardware/get-started/adk-install";

	/// <summary>Space a build needs: the workspace, the mounted image, the media and the ISO.</summary>
	public const long RequiredFreeBytes = 15L << 30;

	/// <summary>Shown as "Free disk space (minimum 15 GB required): 672 GB available".</summary>
	public static readonly string FreeSpaceName = "Free disk space (minimum " + (RequiredFreeBytes >> 30) + " GB required)";

	public static string FreeSpaceDetail(long free, string drive) =>
		(free >> 30) + " GB available" + (free >= RequiredFreeBytes ? "" : " on " + drive + ". Free some space or move GeckoFE Builder to another drive.");

	/// <summary>
	/// copype mounts boot.wim with DISM inside the workspace, which needs NTFS: on exFAT (seen on a
	/// tester's G: on 2026-11-24), FAT32 or ReFS the mount reports success but its files cannot be read.
	/// </summary>
	public const string DriveFormatName = "NTFS drive";

	public static bool DriveFormatSupported(string format) => string.Equals(format, "NTFS", StringComparison.OrdinalIgnoreCase);

	public static string DriveFormatDetail(string format, string drive) =>
		DriveFormatSupported(format) ? drive + " is NTFS."
			: drive + " is " + (string.IsNullOrEmpty(format) ? "not a readable drive" : format) +
			  ". Windows can only build the image on an NTFS drive: move GeckoFE Builder to a folder on C: or another NTFS drive.";

	public static List<Check> Run(BuilderFolder builder)
	{
		// The same versions the builder's build script enforces (clean-inputs.json).
		string qualifiedWinPE = builder.QualifiedWinPE;
		string testedAdk = builder.TestedAdk;
		List<Check> checks = new List<Check>();
		bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
		checks.Add(new Check
		{
			Name = "Administrator rights",
			State = admin ? CheckState.Passed : CheckState.Failed,
			Detail = admin ? "Running as administrator." : "Close GeckoFE Builder, then right-click it and choose Run as administrator.",
			NeedsRestart = true
		});

		string adk = AdkRoot();
		string deploymentTools = adk == null ? null : Path.Combine(adk, "Deployment Tools", "DandISetEnv.bat");
		bool tools = deploymentTools != null && File.Exists(deploymentTools);
		string toolsRelease = UninstallVersion("Windows Deployment Tools");
		checks.Add(new Check
		{
			Name = "Windows ADK Deployment Tools",
			State = tools ? (toolsRelease == testedAdk ? CheckState.Passed : CheckState.Warning) : CheckState.Failed,
			Detail = !tools ? "Not installed. Install the Windows ADK " + testedAdk + " and tick Deployment Tools."
				: toolsRelease == testedAdk ? "Version " + toolsRelease + "."
				: "Version " + (toolsRelease ?? "unknown") + "; GeckoFE is tested with " + testedAdk + ". The build checks the WinPE version below.",
			Link = tools ? null : AdkPage
		});

		string wim = adk == null ? null : Path.Combine(adk, "Windows Preinstallation Environment", "amd64", "en-us", "winpe.wim");
		string winpe = null;
		string wimError = null;
		if (wim != null && File.Exists(wim))
		{
			try
			{
				winpe = WimVersion(wim);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is InvalidDataException)
			{
				wimError = ex.Message;
			}
		}
		string addOnRelease = UninstallVersion("Windows Assessment and Deployment Kit Windows Preinstallation Environment Add-ons");
		checks.Add(new Check
		{
			Name = "Windows PE add-on",
			State = winpe == qualifiedWinPE ? CheckState.Passed : CheckState.Failed,
			Detail = winpe == qualifiedWinPE ? "Windows PE " + winpe + " (add-on " + (addOnRelease ?? "unknown") + ")."
				: winpe != null ? "Windows PE " + winpe + " is installed; GeckoFE needs " + qualifiedWinPE + ". Install the WinPE add-on " + testedAdk + "."
				: wimError != null ? "The Windows PE image could not be read: " + wimError
				: "Not installed. Install the Windows PE add-on " + testedAdk + " (after the ADK).",
			Link = winpe == qualifiedWinPE ? null : AdkPage
		});

		// The builder's own files and path are checked when the Builder starts (Program.Main).
		string root = Path.GetPathRoot(builder.Root);
		string format;
		try { format = new DriveInfo(root).DriveFormat; }
		catch (IOException) { format = null; }
		checks.Add(new Check
		{
			Name = DriveFormatName,
			State = DriveFormatSupported(format) ? CheckState.Passed : CheckState.Failed,
			Detail = DriveFormatDetail(format, root)
		});
		long free = new DriveInfo(root).AvailableFreeSpace;
		checks.Add(new Check
		{
			Name = FreeSpaceName,
			State = free >= RequiredFreeBytes ? CheckState.Passed : CheckState.Failed,
			Detail = FreeSpaceDetail(free, Path.GetPathRoot(builder.Root))
		});
		return checks;
	}

	/// <summary>Runs one prerequisite again by name, after the user says it is resolved.</summary>
	public static Check Recheck(BuilderFolder builder, string name) => Run(builder).First(c => c.Name == name);

	/// <summary>The characters in a path that Build-GeckoFE.ps1 refuses in its workspace path, or null.</summary>
	public static string UnsafePathCharacters(string path)
	{
		string found = new string("\"%!&|<>^".Where(path.Contains).ToArray());
		return found.Length == 0 ? null : string.Join(" ", found.ToCharArray());
	}

	/// <summary>
	/// The Windows version of image 1 in a WIM, from the XML metadata the WIM header points to
	/// (read directly: DISM's image query needs a full servicing stack).
	/// </summary>
	public static string WimVersion(string path)
	{
		using FileStream stream = File.OpenRead(path);
		using BinaryReader reader = new BinaryReader(stream);
		if (stream.Length < 0xD0 || Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MSWIM\0\0\0")
		{
			throw new InvalidDataException("Not a WIM file: " + path);
		}
		// The XML resource header: 7-byte size and a flags byte, then the offset.
		stream.Position = 0x48;
		byte[] sizeAndFlags = reader.ReadBytes(8);
		sizeAndFlags[7] = 0;
		long size = BitConverter.ToInt64(sizeAndFlags, 0);
		long offset = reader.ReadInt64();
		if (size <= 2 || size > 64 << 20 || offset < 0xD0 || offset + size > stream.Length)
		{
			throw new InvalidDataException("The WIM's image information is missing.");
		}
		stream.Position = offset;
		string xml = Encoding.Unicode.GetString(reader.ReadBytes((int)size)).TrimStart('\uFEFF');
		XmlDocument document = new XmlDocument();
		document.LoadXml(xml);
		XmlNode version = document.SelectSingleNode("/WIM/IMAGE[@INDEX='1']/WINDOWS/VERSION") ?? throw new InvalidDataException("The WIM has no Windows version.");
		string Part(string name) => version.SelectSingleNode(name)?.InnerText ?? "0";
		return Part("MAJOR") + "." + Part("MINOR") + "." + Part("BUILD") + "." + Part("SPBUILD");
	}

	/// <summary>The ADK's install folder, or null.</summary>
	public static string AdkRoot()
	{
		foreach (string key in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots", @"SOFTWARE\Microsoft\Windows Kits\Installed Roots" })
		{
			using RegistryKey roots = Registry.LocalMachine.OpenSubKey(key);
			if (roots?.GetValue("KitsRoot10") is string kits && Directory.Exists(Path.Combine(kits, "Assessment and Deployment Kit")))
			{
				return Path.Combine(kits, "Assessment and Deployment Kit");
			}
		}
		return null;
	}

	/// <summary>The DisplayVersion of an installed program whose name starts with <paramref name="name"/>, or null.</summary>
	private static string UninstallVersion(string name)
	{
		foreach (string key in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
		{
			using RegistryKey uninstall = Registry.LocalMachine.OpenSubKey(key);
			foreach (string sub in uninstall?.GetSubKeyNames() ?? Array.Empty<string>())
			{
				using RegistryKey entry = uninstall.OpenSubKey(sub);
				if (entry?.GetValue("DisplayName") is string display && display.StartsWith(name, StringComparison.OrdinalIgnoreCase))
				{
					return entry.GetValue("DisplayVersion") as string;
				}
			}
		}
		return null;
	}
}
