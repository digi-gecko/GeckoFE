using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// The result block shown in the Builder wizard when a build or a Write to USB ends, so the result
/// cannot be missed: an icon and a coloured heading, the details as a two-column table, a bold note,
/// and the result's buttons.
/// </summary>
internal static class ResultBlock
{
	public static readonly Color Done = Color.FromArgb(16, 124, 16);

	public const string Reminder = "Boot-test is recommended before using it on evidence.";

	/// <summary>Time taken as minutes and seconds ("6m 12s").</summary>
	internal static string Duration(TimeSpan taken) => (int)taken.TotalMinutes + "m " + taken.Seconds + "s";

	/// <summary>Label and value for each line after a build; the additions and previous build only when given.</summary>
	internal static List<(string Label, string Value)> BuildDetails(TimeSpan taken, BuildOutput output)
	{
		List<(string, string)> rows = new List<(string, string)>
		{
			("Time taken:", Duration(taken)),
			("Media:", output.Media ?? ""),
			("ISO:", output.Iso ?? ""),
			("ISO SHA-256:", output.IsoSha256 ?? "")
		};
		if (output.Additions != null)
		{
			rows.Add(("Additions:", output.Additions));
		}
		if (output.PreviousBuild != null)
		{
			rows.Add(("Previous build:", output.PreviousBuild));
		}
		return rows;
	}

	/// <summary>Rows after a finished, verified Write to USB.</summary>
	internal static List<(string Label, string Value)> UsbDetails(TimeSpan taken, string disk, string root, string layout)
	{
		return new List<(string, string)>
		{
			("Time taken:", Duration(taken)),
			("USB disk:", disk ?? ""),
			("Drive:", root ?? ""),
			("Partition scheme:", layout ?? ""),
			("Check:", "Every file on the USB disk matches the media")
		};
	}

	/// <summary>
	/// The block: icon and heading (green when <paramref name="good"/>, red otherwise), the rows, the
	/// note, then the buttons. <paramref name="form"/> gives the DPI scaling for a block made after it opened.
	/// </summary>
	internal static Control Create(Form form, string heading, bool good, List<(string Label, string Value)> rows, string note, params Button[] actions)
	{
		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 8, 4, 4), ColumnCount = 2, RowCount = 4 };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		for (int i = 0; i < 4; i++)
		{
			layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		}

		layout.Controls.Add(new PictureBox
		{
			Image = (good ? SystemIcons.Information : SystemIcons.Error).ToBitmap(),
			SizeMode = PictureBoxSizeMode.Zoom,
			Size = new Size(32, 32),
			Margin = new Padding(0, 0, 12, 0)
		}, 0, 0);
		layout.Controls.Add(new Label
		{
			Text = heading,
			AutoSize = true,
			Font = new Font(Ui.Font.FontFamily, Ui.Font.Size * 1.35f, FontStyle.Bold),
			ForeColor = good ? Done : Ui.Danger,
			Anchor = AnchorStyles.Left,
			Margin = new Padding(0, 4, 0, 0)
		}, 1, 0);

		// The details as a two-column table, so the values line up.
		TableLayoutPanel details = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 12, 0, 10) };
		details.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		foreach ((string label, string value) in rows)
		{
			details.Controls.Add(new Label { Text = label, AutoSize = true, Font = new Font(Ui.Font, FontStyle.Bold), Margin = new Padding(0, 2, 12, 2) });
			details.Controls.Add(new WrapLabel { Text = value, Margin = new Padding(0, 2, 0, 2) });
		}
		layout.Controls.Add(details, 0, 1);
		layout.SetColumnSpan(details, 2);

		if (note != null)
		{
			Label noteLabel = new WrapLabel { Text = note, Font = new Font(Ui.Font, FontStyle.Bold), Margin = new Padding(0, 4, 0, 8) };
			layout.Controls.Add(noteLabel, 0, 2);
			layout.SetColumnSpan(noteLabel, 2);
		}

		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
		buttons.Controls.AddRange(actions);
		layout.Controls.Add(buttons, 0, 3);
		layout.SetColumnSpan(buttons, 2);
		// A block made after the window has opened misses the window's DPI scaling: scale it here.
		if (form.IsHandleCreated)
		{
			float factor = Ui.Px(form, 1000) / 1000f;
			layout.Scale(new SizeF(factor, factor));
		}
		return layout;
	}
}
