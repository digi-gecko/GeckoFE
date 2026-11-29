using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace GeckoFE;

/// <summary>One driver INF file and the details from its [Version] section.</summary>
public sealed class InfInfo
{
	public string Path { get; init; }

	/// <summary>The path relative to the folder searched.</summary>
	public string Relative { get; init; }

	public string Class { get; init; } = "";

	public string Version { get; init; } = "";

	public string Provider { get; init; } = "";
}

/// <summary>Finds driver INF files under a folder and reads their class, version and provider.</summary>
public static class InfSearch
{
	/// <summary>
	/// Every INF file under <paramref name="root"/>, in path order, up to <paramref name="limit"/>.
	/// Unreadable folders and reparse points are skipped, and so is the running Windows folder,
	/// whose inbox INF files are already installed. <paramref name="progress"/> gets the count so far.
	/// </summary>
	public static (List<InfInfo> Files, bool Truncated) Find(string root, int limit, CancellationToken cancel, Action<int> progress = null)
	{
		string windows = System.IO.Path.GetFullPath(Paths.WindowsDirectory).TrimEnd('\\');
		string top = System.IO.Path.GetFullPath(root);
		List<InfInfo> found = new List<InfInfo>();
		bool truncated = false;
		Stack<string> pending = new Stack<string>();
		pending.Push(top);
		while (pending.Count > 0 && !truncated)
		{
			cancel.ThrowIfCancellationRequested();
			string folder = pending.Pop();
			// The extension is checked exactly: Windows can match "*.inf" against longer extensions.
			foreach (string file in Safe(() => Directory.GetFiles(folder, "*.inf"))
				.Where(f => string.Equals(System.IO.Path.GetExtension(f), ".inf", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
			{
				truncated = found.Count == limit;
				if (truncated)
				{
					break;
				}
				found.Add(Read(file, file.Substring(top.TrimEnd('\\').Length).TrimStart('\\')));
				if (found.Count % 25 == 0)
				{
					progress?.Invoke(found.Count);
				}
			}
			// Pushed in reverse so folders are visited in name order.
			foreach (string child in Safe(() => Directory.GetDirectories(folder)).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
			{
				if (!string.Equals(child.TrimEnd('\\'), windows, StringComparison.OrdinalIgnoreCase) &&
					!Safe(() => new[] { File.GetAttributes(child) }).Any(a => a.HasFlag(FileAttributes.ReparsePoint)))
				{
					pending.Push(child);
				}
			}
		}
		found.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Relative, b.Relative));
		return (found, truncated);
	}

	/// <summary>Reads Class, DriverVer (version part) and Provider, resolving %string% tokens.</summary>
	public static InfInfo Read(string path, string relative)
	{
		Dictionary<string, string> version = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, string> strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, string> section = null;
		foreach (string raw in Safe(() => File.ReadAllLines(path)))
		{
			string line = raw.Trim();
			if (line.StartsWith("[", StringComparison.Ordinal) && line.Contains(']'))
			{
				string name = line.Substring(1, line.IndexOf(']') - 1).Trim();
				section = name.Equals("Version", StringComparison.OrdinalIgnoreCase) ? version
					: name.Equals("Strings", StringComparison.OrdinalIgnoreCase) ? strings : null;
				continue;
			}
			int equals = line.IndexOf('=');
			if (section == null || equals <= 0 || line.StartsWith(";", StringComparison.Ordinal))
			{
				continue;
			}
			string key = line.Substring(0, equals).Trim();
			string value = line.Substring(equals + 1);
			// Strings may be quoted and contain ';'; elsewhere ';' starts a comment.
			value = value.TrimStart().StartsWith("\"", StringComparison.Ordinal)
				? value.Trim().Trim('"')
				: value.Split(';')[0].Trim();
			section.TryAdd(key, value);
		}
		string Resolve(string value) =>
			value.Length > 2 && value.StartsWith("%", StringComparison.Ordinal) && value.EndsWith("%", StringComparison.Ordinal) &&
			strings.TryGetValue(value.Trim('%'), out string text) ? text : value;
		string driverVer = version.GetValueOrDefault("DriverVer", "");
		return new InfInfo
		{
			Path = path,
			Relative = relative,
			Class = Resolve(version.GetValueOrDefault("Class", "")),
			Version = driverVer.Contains(',') ? driverVer.Substring(driverVer.IndexOf(',') + 1).Trim() : driverVer,
			Provider = Resolve(version.GetValueOrDefault("Provider", ""))
		};
	}

	/// <summary>
	/// Files missing from a driver package copied without them (an INF on its own): the signature
	/// catalogue the INF names (CatalogFile.NTamd64, CatalogFile.NT or CatalogFile), and, if not one of the files in
	/// [SourceDisksFiles] and [SourceDisksFiles.amd64] is present (looked for in the folder its
	/// [SourceDisksNames] entry and sub-folder give), all of them. Not stricter than that: inbox INFs name
	/// no catalogue, and some packages list a file Windows itself provides (hidkmdf.sys). Empty when the
	/// package looks complete. drvload can report success for an INF whose files are missing, so this
	/// is checked first.
	/// </summary>
	public static List<string> MissingFiles(string infPath)
	{
		string folder = Path.GetDirectoryName(Path.GetFullPath(infPath));
		Dictionary<string, List<string>> sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
		List<string> current = null;
		foreach (string raw in File.ReadAllLines(infPath))
		{
			string line = raw.Split(';')[0].Trim();
			if (line.StartsWith("[", StringComparison.Ordinal) && line.Contains(']'))
			{
				string name = line.Substring(1, line.IndexOf(']') - 1).Trim();
				if (!sections.TryGetValue(name, out current))
				{
					current = new List<string>();
					sections[name] = current;
				}
			}
			else if (current != null && line != "")
			{
				current.Add(line);
			}
		}
		IEnumerable<(string Key, string[] Fields)> Entries(params string[] names) => names
			.Where(sections.ContainsKey)
			.SelectMany(n => sections[n])
			.Where(l => l.Contains('='))
			.Select(l => (l.Substring(0, l.IndexOf('=')).Trim().Trim('"'), l.Substring(l.IndexOf('=') + 1).Split(',').Select(f => f.Trim().Trim('"')).ToArray()));

		List<string> missing = new List<string>();
		Dictionary<string, string> version = Entries("Version").GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(g => g.Key, g => g.First().Fields[0], StringComparer.OrdinalIgnoreCase);
		string catalog = version.GetValueOrDefault("CatalogFile.NTamd64") ?? version.GetValueOrDefault("CatalogFile.NT") ?? version.GetValueOrDefault("CatalogFile");
		if (!string.IsNullOrEmpty(catalog) && !File.Exists(Path.Combine(folder, catalog)))
		{
			missing.Add(catalog);
		}
		Dictionary<string, string> disks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach ((string key, string[] fields) in Entries("SourceDisksNames", "SourceDisksNames.amd64"))
		{
			disks[key] = fields.Length > 3 ? fields[3].TrimStart('\\') : "";
		}
		List<string> listed = new List<string>();
		bool anyPresent = false;
		foreach ((string file, string[] fields) in Entries("SourceDisksFiles", "SourceDisksFiles.amd64"))
		{
			if (file.Contains('%') || listed.Contains(file, StringComparer.OrdinalIgnoreCase))
			{
				continue;
			}
			listed.Add(file);
			string disk = disks.GetValueOrDefault(fields[0], "");
			string sub = fields.Length > 1 ? fields[1].TrimStart('\\') : "";
			anyPresent |= File.Exists(Path.Combine(folder, disk, sub, file)) || File.Exists(Path.Combine(folder, file));
		}
		if (!anyPresent)
		{
			missing.AddRange(listed);
		}
		return missing;
	}

	private static IEnumerable<T> Safe<T>(Func<IEnumerable<T>> read)
	{
		try
		{
			return read();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return Enumerable.Empty<T>();
		}
	}
}
