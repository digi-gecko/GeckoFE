using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace GeckoFE;

/// <summary>One FTK Imager copy the image can carry: the bundled one, or a replacement in extras\.</summary>
internal sealed class FtkChoice
{
	/// <summary>The folder name under components\ and extras\ ("FTK Imager").</summary>
	public string Name { get; init; }

	public string StandardVersion { get; init; }

	/// <summary>The replacement's version, or null when the standard copy is used.</summary>
	public string ReplacementVersion { get; init; }
}

/// <summary>
/// A GeckoFE Builder (Publish-GeckoFE.ps1): the prebuilt app bundle, the build script and the
/// extras\ folder, whose drivers\ and FTK Imager folders this class manages. Each change is checked
/// with the same rules the build applies (Get-Additions), so a problem shows when it is added.
/// </summary>
internal sealed class BuilderFolder
{
	public static readonly string[] FtkNames = { "FTK Imager" };

	private BuilderFolder(string root, string version, string dotNet, string qualifiedWinPE, string testedAdk)
	{
		Root = root;
		Version = version;
		DotNet = dotNet;
		QualifiedWinPE = qualifiedWinPE;
		TestedAdk = testedAdk;
	}

	/// <summary>The builder folder: GeckoFE Builder.exe, the README, extras\ and the published media and ISO.</summary>
	public string Root { get; }

	/// <summary>The builder's engine\ folder: the build script, components\, app-bundle\, build\ and backups\.</summary>
	public string Engine => Path.Combine(Root, EngineFolder);

	public const string EngineFolder = "engine";

	/// <summary>FTK Imager folders GeckoFE Builder does not carry; keep in step with FtkExcluded in CleanImage.ps1.</summary>
	private static readonly string[] FtkExcluded = { @"FTK Imager\langs\", @"FTK Imager\Defender_Exclusion\" };

	/// <summary>The GeckoFE version of the prebuilt applications (bundle.json).</summary>
	public string Version { get; }

	public string DotNet { get; }

	/// <summary>The base winpe.wim version the build accepts (clean-inputs.json WindowsVersion).</summary>
	public string QualifiedWinPE { get; }

	/// <summary>The ADK release GeckoFE was tested with (clean-inputs.json AdkRelease).</summary>
	public string TestedAdk { get; }

	public string BuildScript => Path.Combine(Engine, "Build-GeckoFE.ps1");

	public string Extras => Path.Combine(Root, "extras");

	public string ExtraDrivers => Path.Combine(Extras, "drivers");

	/// <summary>The media the last build published (media\ beside the ISO).</summary>
	public string Media => Path.Combine(Root, "media");

	public bool HasMedia => File.Exists(Path.Combine(Media, "sources", "boot.wim"));

	/// <summary>The files a builder must have; the build verifies each one's hash itself.</summary>
	public IEnumerable<string> RequiredFiles => new[]
	{
		BuildScript,
		Path.Combine(Engine, "app-bundle", "bundle.json"),
		Path.Combine(Engine, "components", "build", "CleanImage.ps1"),
		Path.Combine(Engine, "components", "build", "clean-inputs.json")
	};

	/// <summary>
	/// The builder files that are not there, relative to the builder: <see cref="RequiredFiles"/>, every
	/// pinned input in clean-inputs.json (except FTK Imager's translations and Defender exclusion scripts,
	/// which GeckoFE Builder leaves out: FtkExcluded in CleanImage.ps1)
	/// and every file in app-bundle\bundle.json. Existence only; the build checks each hash.
	/// </summary>
	public List<string> MissingFiles()
	{
		List<string> missing = RequiredFiles.Where(f => !File.Exists(f)).ToList();
		void Listed(string manifest, string folder, Func<string, bool> carried)
		{
			if (!File.Exists(manifest))
			{
				return;
			}
			using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
			if (!document.RootElement.TryGetProperty("Files", out JsonElement files) || files.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("No file list in " + manifest);
			}
			foreach (JsonElement file in files.EnumerateArray())
			{
				string path = file.TryGetProperty("Path", out JsonElement value) ? value.GetString() : null;
				if (!string.IsNullOrEmpty(path) && carried(path) && !File.Exists(Path.Combine(folder, path)))
				{
					missing.Add(Path.Combine(folder, path));
				}
			}
		}
		Listed(Path.Combine(Engine, "components", "build", "clean-inputs.json"), Path.Combine(Engine, "components"),
			path => !FtkExcluded.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
		Listed(Path.Combine(Engine, "app-bundle", "bundle.json"), Path.Combine(Engine, "app-bundle"), path => true);
		return missing.Select(f => f.Substring(Root.Length + 1)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}

	/// <summary>The builder at <paramref name="root"/>, or null if it is not GeckoFE Builder.</summary>
	public static BuilderFolder Open(string root)
	{
		root = Path.GetFullPath(root).TrimEnd('\\');
		string engine = Path.Combine(root, EngineFolder);
		string bundle = Path.Combine(engine, "app-bundle", "bundle.json");
		if (!File.Exists(bundle) || !File.Exists(Path.Combine(engine, "Build-GeckoFE.ps1")) || Directory.Exists(Path.Combine(engine, "components", "C#")))
		{
			return null;
		}
		using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(bundle));
		string inputsPath = Path.Combine(engine, "components", "build", "clean-inputs.json");
		using JsonDocument inputs = JsonDocument.Parse(File.Exists(inputsPath) ? File.ReadAllText(inputsPath) : "{}");
		static string Text(JsonDocument document, string name) =>
			document.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";
		return new BuilderFolder(root, Text(manifest, "Version"), Text(manifest, "DotNet"), Text(inputs, "WindowsVersion"), Text(inputs, "AdkRelease"));
	}

	/// <summary>The extra driver packages in extras\drivers\.</summary>
	public List<InfInfo> Drivers() =>
		Directory.Exists(ExtraDrivers) ? InfSearch.Find(ExtraDrivers, 5000, CancellationToken.None).Files : new List<InfInfo>();

	/// <summary>
	/// Copies the driver package that holds <paramref name="inf"/> (its whole folder) into
	/// extras\drivers\, and returns the new folder. Fails if the package would be refused by the build.
	/// </summary>
	public string AddDriver(string inf)
	{
		string source = Path.GetDirectoryName(Path.GetFullPath(inf));
		Require.That(!string.Equals(source.TrimEnd('\\'), Path.GetPathRoot(source).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
			"This driver is at the top of a drive. Put its files (.inf, .cat, .sys) in a folder of their own, then add it again.");
		Require.That(!IsWithin(source, Extras), "This driver is already in the extras folder.");
		CheckDriver(inf);
		Directory.CreateDirectory(ExtraDrivers);
		string name = Path.GetFileName(source);
		string target = Path.Combine(ExtraDrivers, name);
		for (int n = 2; Directory.Exists(target); n++)
		{
			target = Path.Combine(ExtraDrivers, name + " (" + n + ")");
		}
		CopyTree(source, target);
		return target;
	}

	/// <summary>Removes the package folder under extras\drivers\ that holds <paramref name="inf"/>.</summary>
	public void RemoveDriver(InfInfo inf)
	{
		string[] parts = inf.Relative.Split('\\');
		string path = Path.Combine(ExtraDrivers, parts[0]);
		Require.That(IsWithin(path, ExtraDrivers), "Only drivers in the extras folder can be removed.");
		if (parts.Length == 1)
		{
			File.Delete(path);
		}
		else
		{
			Directory.Delete(path, recursive: true);
		}
	}

	/// <summary>The build's driver rules (Get-Additions): a catalogue beside the INF and an x64 section.</summary>
	public static void CheckDriver(string inf)
	{
		string text = File.ReadAllText(inf);
		// The platform first: a 32-bit driver (rt640x86.inf from a Catalog .cab, 2026-11-26) must be refused
		// as 32-bit, not as missing its catalogue.
		Require.That(Regex.IsMatch(text, "(?i)NTamd64"), Path.GetFileName(inf) + " is a driver for 32-bit or other Windows, not 64-bit (x64): " +
			"GeckoFE cannot load it. Download the x64 version of the driver.");
		string catalog = Catalog64(text);
		Require.That(catalog != null && File.Exists(Path.Combine(Path.GetDirectoryName(inf), catalog)),
			Path.GetFileName(inf) + " has no signature catalogue (.cat) beside it. Keep the .inf with its .cat and .sys files.");
	}

	/// <summary>
	/// The catalogue an INF names for 64-bit Windows: CatalogFile.NTamd64, else CatalogFile.NT (every NT
	/// platform), else CatalogFile; null if it names none of these.
	/// </summary>
	internal static string Catalog64(string infText)
	{
		foreach (string key in new[] { @"CatalogFile\.NTamd64", @"CatalogFile\.NT", "CatalogFile" })
		{
			Match match = Regex.Match(infText, @"(?im)^\s*" + key + @"\s*=\s*([^\s;]+)");
			if (match.Success)
			{
				return match.Groups[1].Value;
			}
		}
		return null;
	}

	public IEnumerable<FtkChoice> FtkImagers() => FtkNames.Select(name => new FtkChoice
	{
		Name = name,
		StandardVersion = FileVersion(Path.Combine(Engine, "components", name, "FTK Imager.exe")),
		ReplacementVersion = Directory.Exists(Path.Combine(Extras, name)) ? FileVersion(Path.Combine(Extras, name, "FTK Imager.exe")) : null
	});

	/// <summary>Replaces extras\<paramref name="name"/> with a copy of <paramref name="source"/>, which must hold FTK Imager.exe.</summary>
	public void SetFtk(string name, string source)
	{
		Require.That(FtkNames.Contains(name), "Unknown FTK Imager copy: " + name);
		source = Path.GetFullPath(source);
		Require.That(File.Exists(Path.Combine(source, "FTK Imager.exe")),
			"This folder has no FTK Imager.exe. Install FTK Imager first, then choose the folder it was installed to, C:\\Program Files\\AccessData\\FTK Imager or C:\\Program Files\\Exterro\\FTK Imager depending on the version. The installer .exe cannot be used.");
		Require.That(!IsWithin(source, Root) && !IsWithin(Root, source), "Choose an FTK Imager folder outside the GeckoFE Builder folder.");
		string exe = Path.Combine(source, "FTK Imager.exe");
		ushort? machine = PeMachine(exe);
		Require.That(machine != null, "FTK Imager.exe in this folder is not a Windows program.");
		// GeckoFE is 64-bit Windows PE, which has no WOW64: a 32-bit FTK Imager fails to start there with
		// "side-by-side configuration is incorrect" (FTK Imager 3.3.0.5, 2026-11-25).
		Require.That(machine == MachineX64, "FTK Imager " + FileVersion(exe) + " in this folder is a " + MachineName(machine.Value) +
			" program. GeckoFE runs 64-bit Windows PE, which cannot run it. Choose a 64-bit (x64) FTK Imager.");
		ClearFtk(name);
		CopyTree(source, Path.Combine(Extras, name));
	}

	/// <summary>Goes back to the bundled copy.</summary>
	public void ClearFtk(string name)
	{
		Require.That(FtkNames.Contains(name), "Unknown FTK Imager copy: " + name);
		string path = Path.Combine(Extras, name);
		if (Directory.Exists(path))
		{
			Directory.Delete(path, recursive: true);
		}
	}

	internal const ushort MachineX64 = 0x8664;

	/// <summary>The processor a Windows program is built for (its PE machine field), or null if it is not one.</summary>
	internal static ushort? PeMachine(string path)
	{
		byte[] head = new byte[4096];
		int read;
		using (FileStream stream = File.OpenRead(path))
		{
			read = stream.Read(head, 0, head.Length);
		}
		if (read < 0x40 || head[0] != 'M' || head[1] != 'Z')
		{
			return null;
		}
		int pe = BitConverter.ToInt32(head, 0x3C);
		if (pe < 0x40 || pe > read - 6 || head[pe] != 'P' || head[pe + 1] != 'E' || head[pe + 2] != 0 || head[pe + 3] != 0)
		{
			return null;
		}
		return BitConverter.ToUInt16(head, pe + 4);
	}

	internal static string MachineName(ushort machine) => machine switch
	{
		0x014C => "32-bit (x86)",
		0xAA64 => "ARM64",
		MachineX64 => "64-bit (x64)",
		_ => "non-x64 (machine 0x" + machine.ToString("X4") + ")"
	};

	private static string FileVersion(string exe) =>
		File.Exists(exe) ? (FileVersionInfo.GetVersionInfo(exe).FileVersion ?? "unknown version") : "missing";

	private static bool IsWithin(string path, string folder)
	{
		string full = Path.GetFullPath(path).TrimEnd('\\') + "\\";
		return full.StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
	}

	private static void CopyTree(string source, string target)
	{
		Directory.CreateDirectory(target);
		foreach (string file in Directory.GetFiles(source))
		{
			File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
		}
		foreach (string folder in Directory.GetDirectories(source))
		{
			if (!new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
			{
				CopyTree(folder, Path.Combine(target, Path.GetFileName(folder)));
			}
		}
	}
}
