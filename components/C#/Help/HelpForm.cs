using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>Sections on the left, the chosen page on the right, drawn by <see cref="HelpPage"/> with nothing beyond WinForms.</summary>
internal sealed class HelpForm : Form
{
	private const int SwRestore = 9;

	private readonly ListBox sections = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed };

	/// <summary>Scrolls the page. The page inside is sized to its wrapped height, so the scroll range always reaches the last line.</summary>
	private readonly Panel page = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, Margin = Padding.Empty };

	private readonly HelpPage content = new HelpPage { Margin = Padding.Empty };

	private readonly string startSection;

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(IntPtr window);

	[DllImport("user32.dll")]
	private static extern bool ShowWindow(IntPtr window, int command);

	public HelpForm(string section)
	{
		startSection = section;
		SuspendLayout();
		Ui.Prepare(this, "GeckoFE Help");
		Ui.SizeDialog(this, 1000, 680, 640, 420);
		foreach (HelpSection item in HelpContent.Sections)
		{
			sections.Items.Add(item);
		}
		sections.DrawItem += DrawSection;
		sections.SelectedIndexChanged += (s, e) => ShowPage();
		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240f));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		Panel list = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 14, 10, 10), Margin = Padding.Empty };
		list.Controls.Add(sections);
		layout.Controls.Add(list, 0, 0);
		page.Controls.Add(content);
		page.ClientSizeChanged += (s, e) => FitContent();
		layout.Controls.Add(page, 1, 0);
		Controls.Add(layout);
		ResumeLayout(performLayout: false);
	}

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		sections.ItemHeight = TextRenderer.MeasureText("Ag", Font).Height + Ui.Px(this, 10);
		sections.SelectedIndex = HelpContent.IndexOf(startSection);
	}

	protected override void WndProc(ref Message message)
	{
		if (message.Msg == HelpProgram.ShowSection && message.Msg != 0)
		{
			int index = message.WParam.ToInt32();
			if (index >= 0 && index < sections.Items.Count)
			{
				sections.SelectedIndex = index;
			}
			if (WindowState == FormWindowState.Minimized)
			{
				ShowWindow(Handle, SwRestore);
			}
			SetForegroundWindow(Handle);
		}
		base.WndProc(ref message);
	}

	/// <summary>An owner-drawn list, so the row height can follow the font at any DPI.</summary>
	private void DrawSection(object sender, DrawItemEventArgs e)
	{
		e.DrawBackground();
		if (e.Index >= 0)
		{
			TextRenderer.DrawText(e.Graphics, sections.Items[e.Index].ToString(), e.Font, e.Bounds, e.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
		}
	}

	private void ShowPage()
	{
		if (sections.SelectedItem is not HelpSection section)
		{
			return;
		}
		content.SetSection(section);
		page.AutoScrollPosition = Point.Empty;
		FitContent();
		content.Invalidate();
	}

	/// <summary>
	/// Sizes the page to its wrapped text at the current width. It is not docked: a panel works out
	/// the scroll range for a docked child before wrapped text has its final height, and cut off the last lines.
	/// </summary>
	private void FitContent()
	{
		int width = page.ClientSize.Width;
		content.Width = width;
		content.Height = content.HeightFor(width);
	}

	/// <summary>For tests: the page's scrolling area and its content.</summary>
	internal (Panel Page, HelpPage Content) PageParts => (page, content);

	/// <summary>For tests: shows a section by position.</summary>
	internal void ShowSection(int index) => sections.SelectedIndex = index;
}
