using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace GeckoFE;

/// <summary>One step of the build as Build-GeckoFE.ps1 reports it.</summary>
internal sealed class BuildStep
{
	public int Number { get; init; }

	public int Total { get; init; }

	public string Title { get; init; }

	/// <summary>The step's one-line result ("291 pinned inputs verified ... (12 s)"), once done.</summary>
	public string Result { get; set; }
}

/// <summary>
/// Reads Build-GeckoFE.ps1's console output, line by line: "[n/t] Title" starts a step, an
/// indented line under it is its result, and the closing lines give the published media and ISO,
/// or the error and the full log's path.
/// </summary>
internal sealed class BuildOutput
{
	private static readonly Regex StepLine = new Regex(@"^\[(\d+)/(\d+)\] (.+)$");

	private static readonly Regex Field = new Regex(@"^  (Media|ISO|SHA-256|Previous media and ISO|Additions): +(.+)$");

	public List<BuildStep> Steps { get; } = new List<BuildStep>();

	public BuildStep Current => Steps.Count == 0 ? null : Steps[^1];

	public string LogPath { get; private set; }

	public string Error { get; private set; }

	public bool Completed { get; private set; }

	public string Media { get; private set; }

	public string Iso { get; private set; }

	public string IsoSha256 { get; private set; }

	public string PreviousBuild { get; private set; }

	public string Additions { get; private set; }

	/// <summary>Takes one line; true when it changed the steps or the outcome.</summary>
	public bool Read(string line)
	{
		if (line == null)
		{
			return false;
		}
		Match step = StepLine.Match(line);
		if (step.Success)
		{
			Steps.Add(new BuildStep { Number = int.Parse(step.Groups[1].Value), Total = int.Parse(step.Groups[2].Value), Title = step.Groups[3].Value });
			return true;
		}
		if (line.StartsWith("GeckoFE ") && line.Contains(" build - log: "))
		{
			LogPath = line.Substring(line.IndexOf(" build - log: ") + " build - log: ".Length).Trim();
			return true;
		}
		if (line.StartsWith("Build failed: "))
		{
			Error = line.Substring("Build failed: ".Length).Trim();
			return true;
		}
		if (line.StartsWith("Full log: "))
		{
			LogPath = line.Substring("Full log: ".Length).Trim();
			return true;
		}
		if (line.StartsWith("Build complete in "))
		{
			Completed = true;
			return true;
		}
		Match field = Field.Match(line);
		if (Completed && field.Success)
		{
			string value = field.Groups[2].Value.Trim();
			switch (field.Groups[1].Value)
			{
			case "Media": Media = value; break;
			case "ISO": Iso = value; break;
			case "SHA-256": IsoSha256 = value; break;
			case "Previous media and ISO": PreviousBuild = value; break;
			default: Additions = value; break;
			}
			return true;
		}
		// A step's result is the indented line that follows its title.
		if (!Completed && Current != null && Current.Result == null && line.StartsWith("      ") && line.Trim().Length > 0)
		{
			Current.Result = line.Trim();
			return true;
		}
		return false;
	}
}
