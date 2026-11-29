using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>The window listing what happened to each driver after Load driver.</summary>
internal static class DriverResultsWindow
{
	/// <summary>The one-line outcome shown at the top of the results, e.g. "1 of 3 drivers failed to load."</summary>
	internal static string Summary(IReadOnlyCollection<DriverLoadResult> results)
	{
		int failed = results.Count(r => !r.Loaded);
		if (failed == 0)
		{
			return results.Count == 1 ? "The driver loaded." : "All " + results.Count + " drivers loaded.";
		}
		return results.Count == 1 ? "The driver did not load." : failed + " of " + results.Count + " drivers did not load.";
	}

	/// <summary>
	/// One block per driver: LOADED or FAILED with the file name, then its full path, the outcome and
	/// drvload's own lines, each indented under the name; a blank line between drivers.
	/// </summary>
	internal static string FormatResults(IEnumerable<DriverLoadResult> results)
	{
		const string indent = "        ";
		StringBuilder text = new StringBuilder();
		foreach (DriverLoadResult result in results)
		{
			if (text.Length > 0)
			{
				text.Append("\r\n");
			}
			text.Append(result.Loaded ? "LOADED  " : "FAILED  ").Append(Path.GetFileName(result.Path)).Append("\r\n");
			text.Append(indent).Append(result.Path).Append("\r\n");
			foreach (string line in (result.Message + "\r\n" + result.Output).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
			{
				text.Append(indent).Append(line.Trim()).Append("\r\n");
			}
		}
		return text.ToString();
	}

	public static void ShowResults(IWin32Window owner, IReadOnlyCollection<DriverLoadResult> results)
	{
		using Form form = CreateResults(results);
		form.ShowDialog(owner);
	}

	internal static Form CreateResults(IReadOnlyCollection<DriverLoadResult> results)
	{
		bool failed = results.Any(r => !r.Loaded);
		Form form = new Form();
		form.SuspendLayout();
		Ui.Prepare(form, "Driver load results");
		Ui.SizeDialog(form, 760, 420, 460, 260);

		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		Label summary = new Label
		{
			Text = Summary(results),
			AutoSize = true,
			Font = new Font(Ui.Font, FontStyle.Bold),
			ForeColor = failed ? Ui.Danger : SystemColors.ControlText,
			Margin = new Padding(0, 0, 0, 10)
		};
		layout.Controls.Add(summary, 0, 0);
		TextBox details = new TextBox
		{
			Multiline = true,
			ReadOnly = true,
			WordWrap = true,
			ScrollBars = ScrollBars.Vertical,
			Dock = DockStyle.Fill,
			BackColor = SystemColors.Window,
			Font = new Font("Consolas", Ui.Font.Size * 0.95f),
			Text = FormatResults(results)
		};
		layout.Controls.Add(details, 0, 1);
		layout.Controls.Add(Ui.Wrap(form, new Label
		{
			Text = failed
				? @"Drivers load for this boot session only. Windows' full install log is X:\Windows\INF\setupapi.dev.log."
				: "Drivers load for this boot session only. The disk list has been refreshed.",
			Margin = new Padding(0, 10, 0, 0)
		}, 700), 0, 2);

		Button close = Ui.Button("Close");
		close.DialogResult = DialogResult.OK;
		Button copy = Ui.Button("Copy", (sender, e) => Clipboard.SetText(details.SelectionLength > 0 ? details.SelectedText : summary.Text + "\r\n\r\n" + details.Text));
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
		buttons.Controls.AddRange(new Control[] { copy, close });
		layout.Controls.Add(buttons, 0, 3);
		form.Controls.Add(layout);
		form.AcceptButton = close;
		form.CancelButton = close;
		// Open with nothing selected, rather than all the text highlighted.
		form.Shown += (sender, e) => { details.SelectionStart = 0; details.SelectionLength = 0; close.Focus(); };
		form.ResumeLayout(performLayout: false);
		return form;
	}
}
