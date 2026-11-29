using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static GeckoFE.ShellNative;

namespace GeckoFE;

/// <summary>The full-screen desktop: wallpaper and the GeckoFE shortcuts, always behind every other window.</summary>
internal sealed class DesktopForm : Form
{
	/// <summary>Shown when no wallpaper file is present.</summary>
	private static readonly Color Background = Color.FromArgb(31, 58, 77);

	/// <summary>Wallpapers beside the executable, by aspect ratio; the closest to the screen is used.</summary>
	private static readonly (string File, double Aspect)[] Wallpapers = { ("wallpaper.jpg", 16.0 / 9), ("wallpaper-16x10.jpg", 16.0 / 10) };

	private readonly FlowLayoutPanel icons = new FlowLayoutPanel
	{
		Dock = DockStyle.Fill,
		FlowDirection = FlowDirection.TopDown,
		WrapContents = true,
		BackColor = Color.Transparent
	};

	private readonly IReadOnlyList<Shortcut> shortcuts = Shortcut.All();

	private Bitmap wallpaper;

	public DesktopForm()
	{
		SuspendLayout();
		Ui.Prepare(this, "GeckoFE desktop");
		FormBorderStyle = FormBorderStyle.None;
		ShowInTaskbar = false;
		StartPosition = FormStartPosition.Manual;
		BackColor = Background;
		Padding = new Padding(12);
		ContextMenuStrip = BuildMenu();
		Controls.Add(icons);
		ResumeLayout(performLayout: false);
	}

	/// <summary>A tool window, so the desktop never appears in Alt+Tab or the taskbar.</summary>
	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams parameters = base.CreateParams;
			parameters.ExStyle |= WsExToolWindow;
			return parameters;
		}
	}

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		Bounds = Screen.PrimaryScreen.Bounds;
		// The taskbar sits over the bottom of this full-screen window, so icons must wrap above it.
		Padding = new Padding(Ui.Px(this, 12), Ui.Px(this, 12), Ui.Px(this, 12), Ui.Px(this, TaskbarForm.BarHeight + 12));
		wallpaper = LoadWallpaper(ClientSize);
		int iconSize = Ui.Px(this, 48);
		Size tile = new Size(Ui.Px(this, 92), DesktopIcon.HeightFor(this, iconSize, Font));
		foreach (Shortcut shortcut in shortcuts)
		{
			using Icon source = shortcut.LoadIcon();
			using Icon sized = new Icon(source, iconSize, iconSize);
			DesktopIcon icon = new DesktopIcon(shortcut, new Bitmap(sized.ToBitmap(), iconSize, iconSize), tile) { Margin = new Padding(Ui.Px(this, 2)) };
			icon.Activated += (sender, args) => Launch(((DesktopIcon)sender).Shortcut);
			icons.Controls.Add(icon);
		}
	}

	/// <summary>The wallpaper scaled and cropped to fill the screen without distortion, drawn once; centred, so equal amounts are trimmed from opposite sides.</summary>
	private static Bitmap LoadWallpaper(Size screen)
	{
		double aspect = screen.Width / (double)Math.Max(1, screen.Height);
		foreach ((string file, double _) in Wallpapers.OrderBy(w => Math.Abs(w.Aspect - aspect)))
		{
			string path = Path.Combine(Paths.ToolsDirectory, file);
			if (!File.Exists(path))
			{
				continue;
			}
			try
			{
				using Image source = Image.FromFile(path);
				double scale = Math.Max(screen.Width / (double)source.Width, screen.Height / (double)source.Height);
				Size drawn = new Size((int)Math.Ceiling(source.Width * scale), (int)Math.Ceiling(source.Height * scale));
				Bitmap filled = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
				using Graphics graphics = Graphics.FromImage(filled);
				graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
				// The gecko and the title span the middle of the picture, so any excess is trimmed equally from both sides
				// (or from top and bottom on a screen wider than the picture).
				graphics.DrawImage(source, (screen.Width - drawn.Width) / 2, (screen.Height - drawn.Height) / 2, drawn.Width, drawn.Height);
				return filled;
			}
			catch (Exception ex) when (ex is OutOfMemoryException || ex is IOException || ex is ArgumentException)
			{
				// Image.FromFile reports an unreadable or invalid image as OutOfMemoryException.
				Log.Error("Desktop", "Wallpaper could not be loaded: " + path, ex);
			}
		}
		return null;
	}

	/// <summary>
	/// Copies only the area being painted, 1:1. WinPE has no compositor, so a closing window exposes the
	/// whole desktop, and the transparent icon panel and each icon repaint this behind themselves too;
	/// drawing the full wallpaper each time kept the icons off the screen for a second or two.
	/// </summary>
	protected override void OnPaintBackground(PaintEventArgs e)
	{
		if (wallpaper == null)
		{
			base.OnPaintBackground(e);
			return;
		}
		GraphicsState state = e.Graphics.Save();
		e.Graphics.CompositingMode = CompositingMode.SourceCopy;
		e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
		e.Graphics.DrawImage(wallpaper, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
		e.Graphics.Restore(state);
	}

	protected override void WndProc(ref Message message)
	{
		if (message.Msg == WmWindowPosChanging)
		{
			// Whatever is activated, the desktop stays at the bottom of the z-order.
			WindowPos position = Marshal.PtrToStructure<WindowPos>(message.LParam);
			position.InsertAfter = HwndBottom;
			position.Flags &= ~SwpNoZOrder;
			Marshal.StructureToPtr(position, message.LParam, false);
		}
		base.WndProc(ref message);
	}

	private ContextMenuStrip BuildMenu()
	{
		ContextMenuStrip menu = new ContextMenuStrip();
		menu.Items.Add("Display settings...", null, (s, e) => DisplaySettingsDialog.ShowFor(this));
		menu.Items.Add("System information...", null, (s, e) => SystemInfoDialog.ShowFor(this));
		ToolStripMenuItem keyboard = new ToolStripMenuItem("Keyboard layout");
		foreach ((string name, string code) in KeyboardLayouts.Choices)
		{
			keyboard.DropDownItems.Add(new ToolStripMenuItem(name, null, (s, e) => SelectLayout(code)) { Tag = code });
		}
		// Tick the layout in use each time the menu opens.
		keyboard.DropDownOpening += (s, e) =>
		{
			foreach (ToolStripMenuItem item in keyboard.DropDownItems)
			{
				item.Checked = (string)item.Tag == KeyboardLayouts.Selected;
			}
		};
		menu.Items.Add(keyboard);
		return menu;
	}

	private void SelectLayout(string code)
	{
		try
		{
			KeyboardLayouts.Select(code);
		}
		catch (System.ComponentModel.Win32Exception ex)
		{
			Ui.ShowError(this, "Desktop", ex);
		}
	}

	private void Launch(Shortcut shortcut)
	{
		try
		{
			shortcut.Launch();
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
		{
			Ui.ShowError(this, "Desktop", ex);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			wallpaper?.Dispose();
		}
		base.Dispose(disposing);
	}
}
