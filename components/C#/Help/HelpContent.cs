using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace GeckoFE;

internal enum HelpKind
{
	Text,
	Steps,
	Bullets,

	/// <summary>Two columns; each line is "term\tdescription".</summary>
	Table,
	Warning,
	Note,
}

/// <summary>One part of a page: an optional heading and its lines.</summary>
internal sealed record HelpBlock(string Heading, HelpKind Kind, params string[] Lines);

/// <summary>One entry in the Help list.</summary>
internal sealed record HelpSection(string Id, string Title, params HelpBlock[] Blocks)
{
	public override string ToString() => Title;
}

/// <summary>
/// The text of GeckoFE Help, read from HelpText.md (built into this program; the file explains its own
/// markup). Each application's page has a Description, Instructions and Troubleshooting.
/// </summary>
internal static class HelpContent
{
	public const string Description = "Description",
		Instructions = "Instructions",
		Troubleshooting = "Troubleshooting";

	public static readonly IReadOnlyList<HelpSection> Sections = Parse(ReadText());

	/// <summary>The position of a section, or 0 (the first page) for an unknown or empty ID.</summary>
	public static int IndexOf(string id) =>
		Math.Max(
			0,
			Sections
				.ToList()
				.FindIndex(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
		);

	private static string ReadText()
	{
		using Stream stream =
			typeof(HelpContent).Assembly.GetManifestResourceStream("HelpText.md")
			?? throw new InvalidOperationException("HelpText.md is not built into GeckoFE Help.");
		using StreamReader reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	/// <summary>Turns HelpText.md into pages; a mistake in the file names its line.</summary>
	internal static IReadOnlyList<HelpSection> Parse(string text)
	{
		// Comments (the instructions at the top of the file) are not Help text.
		text = Regex.Replace(text, "<!--.*?-->", m => new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.Singleline);
		List<HelpSection> sections = new List<HelpSection>();
		string title = null, id = null, heading = "";
		List<HelpBlock> blocks = new List<HelpBlock>();
		HelpKind kind = HelpKind.Text;
		List<string> lines = null;
		bool open = false; // the last line can be continued
		int number = 0;

		void Fail(string message) => throw new InvalidOperationException("HelpText.md line " + number + ": " + message);

		void EndBlock()
		{
			if (lines != null && lines.Count > 0)
			{
				blocks.Add(new HelpBlock(heading, kind, lines.ToArray()));
				heading = "";
			}
			lines = null;
			open = false;
		}

		void EndSection()
		{
			EndBlock();
			if (title != null)
			{
				if (heading != "")
				{
					Fail("the heading '" + heading + "' has nothing under it.");
				}
				sections.Add(new HelpSection(id, title, blocks.ToArray()));
			}
			blocks = new List<HelpBlock>();
			heading = "";
		}

		void Add(HelpKind lineKind, string content)
		{
			if (title == null)
			{
				Fail("text before the first page (# Title {#id}).");
			}
			if (lines == null || kind != lineKind)
			{
				EndBlock();
				kind = lineKind;
				lines = new List<string>();
			}
			lines.Add(content.Trim());
			open = true;
		}

		foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
		{
			number++;
			string line = raw.TrimEnd();
			if (line.StartsWith("# ", StringComparison.Ordinal))
			{
				EndSection();
				Match page = Regex.Match(line, @"^# (.+?)\s*\{#([a-z0-9-]+)\}$");
				if (!page.Success)
				{
					Fail("a page title needs its id, as in # Disk Tool {#manager}.");
				}
				title = page.Groups[1].Value;
				id = page.Groups[2].Value;
			}
			else if (line.StartsWith("## ", StringComparison.Ordinal))
			{
				EndBlock();
				if (heading != "")
				{
					Fail("the heading '" + heading + "' has nothing under it.");
				}
				heading = line.Substring(3).Trim();
			}
			else if (line.Trim() == "")
			{
				open = false;
			}
			else if (line.StartsWith(">", StringComparison.Ordinal))
			{
				string content = line.Substring(1).Trim();
				Match label = Regex.Match(content, @"^(Warning|Note):\s*(.*)$");
				if (label.Success)
				{
					EndBlock();
					Add(label.Groups[1].Value == "Warning" ? HelpKind.Warning : HelpKind.Note, label.Groups[2].Value);
				}
				else if (lines != null && (kind == HelpKind.Warning || kind == HelpKind.Note))
				{
					lines.Add(content);
				}
				else
				{
					Fail("a box starts with > Warning: or > Note:.");
				}
			}
			else if (line.StartsWith("|", StringComparison.Ordinal))
			{
				string[] cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
				if (cells.Length != 2 || cells[0] == "" || cells[1] == "")
				{
					Fail("a table row needs exactly two filled cells: | Term | Meaning |.");
				}
				Add(HelpKind.Table, cells[0] + "\t" + cells[1]);
			}
			else if (Regex.IsMatch(line, @"^\d+\.\s"))
			{
				Add(HelpKind.Steps, Regex.Replace(line, @"^\d+\.\s+", ""));
			}
			else if (line.StartsWith("- ", StringComparison.Ordinal))
			{
				Add(HelpKind.Bullets, line.Substring(2));
			}
			else if (line.StartsWith("  ", StringComparison.Ordinal) && open && (kind == HelpKind.Steps || kind == HelpKind.Bullets))
			{
				lines[^1] += " " + line.Trim();
			}
			else if (line.Trim() == "{build}")
			{
				foreach (string build in BuildLines())
				{
					Add(HelpKind.Text, build);
					open = false;
				}
			}
			else if (open && kind == HelpKind.Text)
			{
				lines[^1] += " " + line.Trim();
			}
			else
			{
				Add(HelpKind.Text, line);
			}
		}
		EndSection();
		return sections;
	}

	/// <summary>This image's version and build record, when it has one.</summary>
	private static string[] BuildLines()
	{
		BuildRecord record = BuildRecord.Load();
		if (record == null)
		{
			return new[] { "No build record was found for this image." };
		}
		List<string> lines = new List<string>
		{
			"GeckoFE "
				+ record.Version
				+ ", built "
				+ record.Built
				+ " on "
				+ record.Computer
				+ (record.Bundle == "prebuilt" ? " (GeckoFE Builder)." : "."),
			"Windows ADK: " + record.Adk + ".",
		};
		lines.Add(
			record.HasAdditions
				? "Additions: "
					+ string.Join(", ", record.ExtraDrivers.Concat(record.ReplacementFtk))
					+ "."
				: "Additions: none (standard GeckoFE image)."
		);
		return lines.ToArray();
	}
}
