using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GeckoFE;

/// <summary>
/// The image's build record (X:\Tools\GeckoFE\GeckoFE-Build.json, written by Build-GeckoFE.ps1):
/// which GeckoFE, when and where it was built, and whether extra drivers or a replacement FTK Imager were added.
/// </summary>
public sealed class BuildRecord
{
	public string Version { get; private init; } = "";

	public string Built { get; private init; } = "";

	public string Computer { get; private init; } = "";

	/// <summary>"prebuilt" (GeckoFE Builder) or "compiled".</summary>
	public string Bundle { get; private init; } = "";

	public string Adk { get; private init; } = "";

	public bool HasAdditions { get; private init; }

	/// <summary>A -TraceLoads build, which records the .NET files each program loads; not for evidence.</summary>
	public bool TraceLoads { get; private init; }

	/// <summary>Each extra driver as "path\file.inf (Class, version)".</summary>
	public IReadOnlyList<string> ExtraDrivers { get; private init; } = Array.Empty<string>();

	/// <summary>FTK Imager replacements as "FTK Imager 4.8.1.2".</summary>
	public IReadOnlyList<string> ReplacementFtk { get; private init; } = Array.Empty<string>();

	/// <summary>The record in this image, or null if it has none or it cannot be read.</summary>
	public static BuildRecord Load() => Load(Path.Combine(Paths.ToolsDirectory, "GeckoFE-Build.json"));

	public static BuildRecord Load(string path)
	{
		try
		{
			return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException)
		{
			Log.Error("BuildRecord", "The build record could not be read: " + path, ex);
			return null;
		}
	}

	public static BuildRecord Parse(string json)
	{
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement root = document.RootElement;
		JsonElement additions = Child(root, "Additions");
		List<string> drivers = new List<string>();
		if (additions.ValueKind == JsonValueKind.Object && additions.TryGetProperty("Drivers", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement driver in list.EnumerateArray())
			{
				string version = Text(driver, "DriverVer");
				version = version.Contains(',') ? version.Substring(version.IndexOf(',') + 1).Trim() : version;
				drivers.Add(Text(driver, "Inf") + " (" + string.Join(", ", new[] { Text(driver, "Class"), version }.Where(s => s != "")) + ")");
			}
		}
		List<string> ftk = new List<string>();
		foreach ((string key, string name) in new[] { ("FtkImager", "FTK Imager") })
		{
			JsonElement copy = Child(additions, key);
			if (copy.ValueKind == JsonValueKind.Object)
			{
				ftk.Add(name + " " + Text(copy, "Version"));
			}
		}
		return new BuildRecord
		{
			Version = Text(root, "GeckoFE"),
			Built = Text(root, "Built"),
			Computer = Text(root, "BuildComputer"),
			Bundle = Text(Child(root, "AppBundle"), "Source"),
			Adk = Text(root, "Adk"),
			HasAdditions = additions.ValueKind == JsonValueKind.Object && additions.TryGetProperty("Customised", out JsonElement customised) && customised.ValueKind == JsonValueKind.True,
			ExtraDrivers = drivers,
			ReplacementFtk = ftk,
			TraceLoads = root.TryGetProperty("TraceLoads", out JsonElement trace) && trace.ValueKind == JsonValueKind.True
		};
	}

	/// <summary>One line: "GeckoFE 1.0, built 2026-10-26 14:02 on PC-01 (GeckoFE Builder)".</summary>
	public string Summary()
	{
		string built = DateTimeOffset.TryParse(Built, out DateTimeOffset when) ? when.ToString("yyyy-MM-dd HH:mm") : Built;
		return "GeckoFE " + Version + ", built " + built + (Computer == "" ? "" : " on " + Computer) + (Bundle == "prebuilt" ? " (GeckoFE Builder)" : "") +
			(TraceLoads ? ". TRACE BUILD: records the .NET files programs load; not for evidence" : "");
	}

	/// <summary>The additions, or "none (standard GeckoFE image)".</summary>
	public string AdditionsSummary()
	{
		if (!HasAdditions)
		{
			return "none (standard GeckoFE image)";
		}
		List<string> parts = new List<string>();
		if (ExtraDrivers.Count > 0)
		{
			parts.Add(ExtraDrivers.Count + " extra driver" + (ExtraDrivers.Count == 1 ? "" : "s") + ": " + string.Join("; ", ExtraDrivers));
		}
		parts.AddRange(ReplacementFtk.Select(f => "replacement " + f));
		return string.Join(". ", parts);
	}

	private static JsonElement Child(JsonElement element, string name) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement child) ? child : default;

	private static string Text(JsonElement element, string name)
	{
		JsonElement value = Child(element, name);
		return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Number ? value.GetRawText() : "";
	}
}
