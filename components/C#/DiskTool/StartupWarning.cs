using System;
using System.Drawing;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>The write-protection caveats the examiner acknowledges before any disk is listed.</summary>
internal static class StartupWarning
{
	private const int TextWidth = 560;

	public static void Show()
	{
		using Form form = Create();
		form.ShowDialog();
	}

	/// <summary>The warning window, not yet shown (GeckoFE.Preview renders it).</summary>
	internal static Form Create()
	{
		Form form = new Form();
		form.SuspendLayout();
		Ui.Prepare(form, "Disk Tool warning");
		form.FormBorderStyle = FormBorderStyle.FixedDialog;
		form.MinimizeBox = false;
		form.MaximizeBox = false;
		form.TopMost = true;
		form.AutoSize = true;
		form.AutoSizeMode = AutoSizeMode.GrowAndShrink;

		TableLayoutPanel layout = new TableLayoutPanel { AutoSize = true, Padding = new Padding(20), ColumnCount = 2, RowCount = 2 };
		layout.Controls.Add(new PictureBox
		{
			Image = SystemIcons.Warning.ToBitmap(),
			SizeMode = PictureBoxSizeMode.Zoom,
			Size = new Size(32, 32),
			Margin = new Padding(0, 2, 14, 0)
		}, 0, 0);

		FlowLayoutPanel sections = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
		AddSection(form, sections, "Evidence write protection",
			"Disk Tool uses Windows disk settings, not a kernel-mode write-blocking driver. Other tools or applications may be able to remove or bypass these settings.");
		AddSection(form, sections, "Before examining evidence",
			"Do not use DiskPart, Disk Management, or Device Manager's Scan for hardware changes. Mount a disk read/write only when you intend to change its contents.");
		AddSection(form, sections, "Check before proceeding",
			"Follow your forensic procedures and confirm each disk's access state before use.");
		// Which image this is, so a customised build (extra drivers, another FTK Imager) is noticed.
		BuildRecord record = BuildRecord.Load();
		AddSection(form, sections, "This image",
			record == null ? "No build record was found (X:\\Tools\\GeckoFE\\GeckoFE-Build.json)."
				: record.Summary() + "." + Environment.NewLine + "Additions: " + record.AdditionsSummary() + ".",
			record != null && record.HasAdditions ? Color.FromArgb(157, 93, 0) : (Color?)null);
		layout.Controls.Add(sections, 1, 0);

		Button proceed = Ui.Button("Continue");
		proceed.DialogResult = DialogResult.OK;
		proceed.Anchor = AnchorStyles.Right;
		proceed.Margin = new Padding(0, 18, 0, 0);
		layout.Controls.Add(proceed, 1, 1);
		form.Controls.Add(layout);
		form.ResumeLayout(performLayout: false);
		form.AcceptButton = proceed;
		Ui.CenterWhenSized(form);
		return form;
	}

	private static void AddSection(Form form, FlowLayoutPanel sections, string heading, string body, Color? headingColour = null)
	{
		bool first = sections.Controls.Count == 0;
		sections.Controls.Add(Ui.Wrap(form, new Label
		{
			Text = heading,
			ForeColor = headingColour ?? Color.FromArgb(0, 83, 139),
			Font = new Font(Ui.Font, FontStyle.Bold),
			Margin = new Padding(0, first ? 0 : 12, 0, 4)
		}, TextWidth));
		sections.Controls.Add(Ui.Wrap(form, new Label { Text = body, Margin = new Padding(0, 0, 0, 4) }, TextWidth));
	}
}
