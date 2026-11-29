using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>The sections of GeckoFE Help that a window can open; the values are its command line.</summary>
public static class HelpSections
{
	public const string DiskTool = "manager";

	public const string DiskImager = "imager";

	public const string BitLockerUnlock = "bitlocker";
}

/// <summary>
/// A small ? at the top right of a window, and F1, which open GeckoFE Help at a section.
/// Help is a separate program that touches no disks, so it is safe during an acquisition.
/// </summary>
public static class HelpAccess
{
	private const int Diameter = 28, FromRight = 26, FromTop = 8;

	/// <summary>Space to leave to the right of a window's top text, at 96 DPI, so it cannot run under the button.</summary>
	public const int TextMargin = 60;

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool AllowSetForegroundWindow(int processId);

	/// <summary>Adds the button to <paramref name="form"/>. Call once, after its content has been added.</summary>
	public static void Attach(Form form, string section)
	{
		Button button = new Button
		{
			Text = "?",
			FlatStyle = FlatStyle.Flat,
			BackColor = Ui.Accent,
			ForeColor = Color.White,
			Font = new Font(Ui.Font, FontStyle.Bold),
			Padding = Padding.Empty,
			TabStop = false,
			Anchor = AnchorStyles.Top | AnchorStyles.Right,
			AccessibleName = "Help"
		};
		button.FlatAppearance.BorderSize = 0;
		button.Click += (sender, e) => Open(form, section);
		new ToolTip().SetToolTip(button, "Help (F1)");
		form.Controls.Add(button);
		button.BringToFront();
		form.HelpRequested += (sender, e) =>
		{
			e.Handled = true;
			Open(form, section);
		};
		// Sized here: a size set in a constructor is not reliably DPI-scaled (see Ui.SizeDialog).
		form.Load += (sender, e) =>
		{
			int size = Ui.Px(form, Diameter);
			button.Size = new Size(size, size);
			ShowIcon(form, button, size);
			button.Location = new Point(form.ClientSize.Width - size - Ui.Px(form, FromRight), Ui.Px(form, FromTop));
		};
	}

	/// <summary>Replaces the ? text with the icon; if the icon can't be loaded, the text stays and the button still works.</summary>
	private static void ShowIcon(Form form, Button button, int size)
	{
		try
		{
			using System.IO.Stream stored = typeof(HelpAccess).Assembly.GetManifestResourceStream("help.ico");
			if (stored == null)
			{
				return;
			}
			using Icon icon = new Icon(stored, size, size);
			button.Image = icon.ToBitmap();
			button.Text = "";
			// The icon is round with a transparent edge, so the window's colour must show around it.
			button.BackColor = form.BackColor;
			button.FlatAppearance.MouseOverBackColor = form.BackColor;
			button.FlatAppearance.MouseDownBackColor = form.BackColor;
		}
		catch (Exception ex) when (ex is ArgumentException || ex is ExternalException)
		{
			Log.Error("Help", "The ? icon could not be loaded.", ex);
		}
	}

	/// <summary>
	/// Adds the button to a preview image. Control.DrawToBitmap paints overlapping controls in the
	/// wrong order, so it leaves the button hidden behind the window's content.
	/// </summary>
	public static void DrawOnPreview(Form form, Bitmap image)
	{
		Control button = Find(form);
		if (button == null)
		{
			return;
		}
		Point client = form.PointToScreen(Point.Empty);
		Rectangle area = new Rectangle(button.Left + client.X - form.Left, button.Top + client.Y - form.Top, button.Width, button.Height);
		using Bitmap drawn = new Bitmap(button.Width, button.Height);
		button.DrawToBitmap(drawn, new Rectangle(Point.Empty, button.Size));
		using Graphics graphics = Graphics.FromImage(image);
		graphics.DrawImage(drawn, area);
	}

	/// <summary>The button on a form, or null.</summary>
	public static Control Find(Form form) => form.Controls.Cast<Control>().FirstOrDefault(c => c.AccessibleName == "Help");

	/// <summary>Starts Help at a section; if it is already open, that window comes forward instead.</summary>
	public static void Open(IWin32Window owner, string section)
	{
		try
		{
			AllowSetForegroundWindow(-1); // ASFW_ANY: lets Help bring its window forward
			using Process process = Process.Start(new ProcessStartInfo(Paths.Help, section ?? "") { UseShellExecute = false, WorkingDirectory = Paths.ToolsDirectory });
		}
		catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
		{
			Ui.ShowError(owner, "Help", new InvalidOperationException("Help could not be opened: " + ex.Message, ex));
		}
	}
}
