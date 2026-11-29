using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>Shows an image verification's outcome and saves it as a text record if wanted.</summary>
internal static class VerificationWindow
{
	public static void Show(IWin32Window owner, string text, string imagePath, bool verified)
	{
		using Form form = new Form();
		form.SuspendLayout();
		Ui.Prepare(form, verified ? "Image verified" : "Image NOT verified");
		Ui.SizeDialog(form, 780, 520, 480, 300);
		TextBox box = new TextBox
		{
			Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
			Font = new Font("Consolas", 9.5f), Text = text,
			ForeColor = verified ? SystemColors.WindowText : Ui.Danger
		};
		Button save = Ui.Button("Save as...", (s, e) => Save(form, text, imagePath));
		Button close = Ui.Button("Close");
		close.DialogResult = DialogResult.Cancel;
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
		buttons.Controls.AddRange(new Control[] { close, save });
		Panel content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
		content.Controls.Add(box);
		content.Controls.Add(buttons);
		form.Controls.Add(content);
		form.CancelButton = close;
		form.ResumeLayout(performLayout: false);
		form.ShowDialog(owner);
	}

	private static void Save(Form owner, string text, string imagePath)
	{
		using SaveFileDialog dialog = new SaveFileDialog
		{
			Title = "Save the verification record",
			Filter = "Text files (*.txt)|*.txt",
			InitialDirectory = Path.GetDirectoryName(imagePath),
			FileName = Path.GetFileNameWithoutExtension(imagePath) + "-verification-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".txt",
			OverwritePrompt = true
		};
		if (dialog.ShowDialog(owner) != DialogResult.OK)
		{
			return;
		}
		try
		{
			File.WriteAllText(dialog.FileName, text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			MessageBox.Show(owner, "The record could not be saved (" + ex.Message + "). A read-only drive cannot hold it: choose the destination or X:.",
				"Save the verification record", MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}
}
