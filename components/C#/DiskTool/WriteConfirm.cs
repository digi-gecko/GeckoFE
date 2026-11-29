using System.Drawing;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// The confirmation before a disk is mounted read/write: a bold question, what it means, and which
/// disk. No is the default, so Enter or Esc never removes write protection.
/// </summary>
internal static class WriteConfirm
{
	private const int TextWidth = 480;

	public static bool Ask(IWin32Window owner, Disk disk)
	{
		using Form form = Create("Disk " + disk.Number + ": " + disk.Model, disk.Serial == "" ? "unavailable" : disk.Serial, disk.CapacityText);
		return form.ShowDialog(owner) == DialogResult.Yes;
	}

	/// <summary>The confirmation window, not yet shown (GeckoFE.Preview renders it).</summary>
	internal static Form Create(string disk, string serial, string capacity)
	{
		Form form = new Form();
		form.SuspendLayout();
		Ui.Prepare(form, "Confirm write access");
		form.FormBorderStyle = FormBorderStyle.FixedDialog;
		form.MinimizeBox = false;
		form.MaximizeBox = false;
		form.ShowInTaskbar = false;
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

		FlowLayoutPanel text = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
		text.Controls.Add(Ui.Wrap(form, new Label { Text = "Mount this disk read/write?", Font = new Font(Ui.Font, FontStyle.Bold), Margin = new Padding(0, 6, 0, 0) }, TextWidth));
		// The blank line between the question and the explanation.
		text.Controls.Add(Ui.Wrap(form, new Label
		{
			Text = "This removes software write protection and permits changes to its contents.",
			Margin = new Padding(0, Ui.Font.Height, 0, 0)
		}, TextWidth));
		text.Controls.Add(Ui.Wrap(form, new Label { Text = disk + "\nSerial: " + serial + "\nCapacity: " + capacity, Margin = new Padding(0, 12, 0, 0) }, TextWidth));
		layout.Controls.Add(text, 1, 0);

		Button yes = Ui.Button("Yes");
		yes.DialogResult = DialogResult.Yes;
		Button no = Ui.Button("No");
		no.DialogResult = DialogResult.No;
		no.Margin = Padding.Empty;
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 20, 0, 0) };
		buttons.Controls.AddRange(new Control[] { yes, no });
		layout.Controls.Add(buttons, 1, 1);
		form.Controls.Add(layout);
		form.AcceptButton = no;
		form.CancelButton = no;
		form.Shown += (sender, e) => no.Focus();
		form.ResumeLayout(performLayout: false);
		Ui.CenterWhenSized(form);
		return form;
	}
}
