using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// Shown when an acquisition finishes, so the result cannot be missed in the status line: the final
/// status in colour, the image and report, the source, the size and time taken, then the acquisition
/// hashes and the verification hashes (the image re-read from the destination) side by side in turn,
/// each verification hash marked MATCH or DIFFERENT.
/// </summary>
internal static class CompletionWindow
{
	private static readonly Color Verified = Color.FromArgb(16, 124, 16);

	private static readonly Color Warning = Color.FromArgb(157, 93, 0);

	public static void Show(IWin32Window owner, AcquisitionResult result, string source)
	{
		using Form form = Create(result, source);
		form.ShowDialog(owner);
	}

	/// <summary>The final status as the report gives it, with a warning when the source re-read did not match.</summary>
	internal static (string Text, bool Clean) FinalStatus(AcquisitionResult result)
	{
		bool recheckFailed = result.SourceRecheck != null && !result.SourceRecheck.StartsWith("MATCH", StringComparison.Ordinal);
		if (!result.SourceMatched)
		{
			return ("ACQUIRED WITH READ ERRORS", false);
		}
		return recheckFailed ? ("COMPLETED AND VERIFIED - SOURCE RE-READ DID NOT MATCH", false) : ("COMPLETED AND VERIFIED", true);
	}

	/// <summary>What a warning status means, in plain words; null for a clean result.</summary>
	internal static string Explanation(AcquisitionResult result)
	{
		if (!result.SourceMatched)
		{
			return "Some sectors could not be read and were replaced with zeros. The image matches what was written, but it is NOT an exact copy of the source. The report lists the replaced sectors.";
		}
		if (result.SourceRecheck != null && !result.SourceRecheck.StartsWith("MATCH", StringComparison.Ordinal))
		{
			return "The image matches what was read, but reading the source again gave different hashes: the source changed during or after the acquisition. Record this and see the report.";
		}
		return null;
	}

	/// <summary>The hashes, acquisition then verification, each verification line marked MATCH or DIFFERENT.</summary>
	internal static string FormatHashes(AcquisitionResult result)
	{
		var rows = new (string Name, Func<BackendHashes, string> Get)[]
		{
			("MD5", h => h?.MD5), ("SHA-1", h => h?.SHA1), ("SHA-256", h => h?.SHA256)
		};
		StringBuilder text = new StringBuilder();
		text.Append("Acquisition hashes (calculated while reading the source)\r\n");
		foreach ((string name, Func<BackendHashes, string> get) in rows)
		{
			text.Append("  ").Append(name.PadRight(9)).Append(Value(get(result.AcquisitionHashes))).Append("\r\n");
		}
		text.Append("\r\nVerification hashes (the image re-read from the destination disk)\r\n");
		foreach ((string name, Func<BackendHashes, string> get) in rows)
		{
			string acquired = get(result.AcquisitionHashes);
			string verified = get(result.VerificationHashes);
			string mark = string.IsNullOrEmpty(verified) ? "" : string.Equals(acquired, verified, StringComparison.OrdinalIgnoreCase) ? "   MATCH" : "   DIFFERENT";
			// Padded to the longest hash (SHA-256), so MATCH lines up in one column.
			text.Append("  ").Append(name.PadRight(9)).Append(Value(verified).PadRight(64)).Append(mark).Append("\r\n");
		}
		return text.ToString();
	}

	private static string Value(string hash) => string.IsNullOrEmpty(hash) ? "(not recorded)" : hash.ToLowerInvariant();

	internal static Form Create(AcquisitionResult result, string source)
	{
		(string status, bool clean) = FinalStatus(result);
		Form form = new Form();
		form.SuspendLayout();
		Ui.Prepare(form, clean ? "Acquisition complete" : "Acquisition finished - check the result");
		Ui.SizeDialog(form, 780, 640, 560, 460);

		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 4 };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

		layout.Controls.Add(new PictureBox
		{
			Image = (clean ? SystemIcons.Information : SystemIcons.Warning).ToBitmap(),
			SizeMode = PictureBoxSizeMode.Zoom,
			Size = new Size(32, 32),
			Margin = new Padding(0, 0, 12, 0)
		}, 0, 0);
		// The warning's meaning sits under the heading, so a column of MATCH marks cannot reassure on its own.
		string explanation = Explanation(result);
		layout.Controls.Add(new Label
		{
			Text = status,
			AutoSize = true,
			Font = new Font(Ui.Font.FontFamily, Ui.Font.Size * 1.35f, FontStyle.Bold),
			ForeColor = clean ? Verified : Warning,
			Anchor = AnchorStyles.Left,
			Margin = new Padding(0, 4, 0, 0)
		}, 1, 0);

		// Image, report, source, size and time as a two-column table, so the values line up.
		TableLayoutPanel details = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 12, 0, 10) };
		if (explanation != null)
		{
			Label meaning = Ui.Wrap(form, new Label { Text = explanation, ForeColor = Warning, Font = new Font(Ui.Font, FontStyle.Bold), Margin = new Padding(0, 0, 0, 10) }, 700);
			details.Controls.Add(meaning);
			details.SetColumnSpan(meaning, 2);
		}
		details.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		foreach (string line in Details(result, source).Split(new[] { "\r\n" }, StringSplitOptions.None))
		{
			int colon = line.IndexOf(':');
			details.Controls.Add(new Label { Text = line.Substring(0, colon + 1), AutoSize = true, Font = new Font(Ui.Font, FontStyle.Bold), Margin = new Padding(0, 2, 12, 2) });
			details.Controls.Add(Ui.Wrap(form, new Label { Text = line.Substring(colon + 1).Trim(), Margin = new Padding(0, 2, 0, 2) }, 560));
		}
		layout.Controls.Add(details, 0, 1);
		layout.SetColumnSpan(details, 2);

		TextBox hashes = new TextBox
		{
			Multiline = true,
			ReadOnly = true,
			WordWrap = false,
			ScrollBars = ScrollBars.Both,
			Dock = DockStyle.Fill,
			BackColor = SystemColors.Window,
			Font = new Font("Consolas", Ui.Font.Size),
			Text = FormatHashes(result)
		};
		layout.Controls.Add(hashes, 0, 2);
		layout.SetColumnSpan(hashes, 2);

		Button close = Ui.Button("Close");
		close.DialogResult = DialogResult.OK;
		close.Margin = Padding.Empty;
		Button copy = Ui.Button("Copy", (s, e) => Clipboard.SetText(status + (explanation == null ? "" : "\r\n" + explanation) + "\r\n\r\n" + Details(result, source) + "\r\n\r\n" + hashes.Text));
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
		buttons.Controls.AddRange(new Control[] { copy, close });
		layout.Controls.Add(buttons, 0, 3);
		layout.SetColumnSpan(buttons, 2);

		form.Controls.Add(layout);
		form.AcceptButton = close;
		form.CancelButton = close;
		form.Shown += (s, e) => { hashes.SelectionLength = 0; close.Focus(); };
		form.ResumeLayout(performLayout: false);
		return form;
	}

	/// <summary>Image, report, source, size and time taken, one per line.</summary>
	internal static string Details(AcquisitionResult result, string source)
	{
		List<string> lines = new List<string>
		{
			"Image:      " + (result.ImagePath ?? "") + (result.Files != null && result.Files.Length > 1 ? "  (" + result.Files.Length + " segments)" : ""),
			"Report:     " + (result.ReportPath ?? ""),
			"Source:     " + source,
			"Size:       " + result.Bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes"
		};
		if (result.SourceRecheck != null)
		{
			lines.Add("Source re-read: " + result.SourceRecheck);
		}
		if (DateTimeOffset.TryParse(result.Started, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset started) &&
			DateTimeOffset.TryParse(result.Ended, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset ended))
		{
			TimeSpan taken = ended - started;
			lines.Add("Time taken: " + (int)taken.TotalHours + "h " + taken.Minutes + "m " + taken.Seconds + "s (finished " + ended.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + ")");
		}
		return string.Join("\r\n", lines);
	}
}
