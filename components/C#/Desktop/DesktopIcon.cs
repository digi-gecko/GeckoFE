using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>One desktop shortcut drawn over the wallpaper: icon, bold label with a white glow, focus highlight.</summary>
internal sealed class DesktopIcon : Control
{
	// Space above the icon, between icon and label, and below the label, at 96 DPI.
	private const int Above = 6, Gap = 4, Below = 2;

	private readonly Image image;

	/// <summary>The tile height that fits the icon and a two-line label in <paramref name="font"/>.</summary>
	public static int HeightFor(Control owner, int iconSize, Font font) =>
		owner.LogicalToDeviceUnits(Above + Gap + Below) + iconSize + 2 * TextRenderer.MeasureText("Ag", font).Height;

	public DesktopIcon(Shortcut shortcut, Image image, Size size)
	{
		Shortcut = shortcut;
		this.image = image;
		SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
			ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardDoubleClick, true);
		BackColor = Color.Transparent;
		// The wallpaper is light: dark labels, grey for a program that is not in the image.
		ForeColor = shortcut.Available ? Color.FromArgb(32, 32, 32) : Color.FromArgb(120, 120, 120);
		Size = size;
		TabStop = true;
		Text = shortcut.Name;
		AccessibleName = shortcut.Name;
	}

	public Shortcut Shortcut { get; }

	/// <summary>Raised on double-click or Enter.</summary>
	public event EventHandler Activated;

	protected override void OnMouseDown(MouseEventArgs e)
	{
		Focus();
		base.OnMouseDown(e);
	}

	protected override void OnDoubleClick(EventArgs e)
	{
		base.OnDoubleClick(e);
		Activated?.Invoke(this, EventArgs.Empty);
	}

	protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || base.IsInputKey(keyData);

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.KeyCode == Keys.Enter)
		{
			Activated?.Invoke(this, EventArgs.Empty);
		}
	}

	protected override void OnGotFocus(EventArgs e)
	{
		base.OnGotFocus(e);
		Invalidate();
	}

	protected override void OnLostFocus(EventArgs e)
	{
		base.OnLostFocus(e);
		Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		Graphics graphics = e.Graphics;
		graphics.SmoothingMode = SmoothingMode.AntiAlias;
		if (Focused)
		{
			using GraphicsPath highlight = Rounded(new Rectangle(1, 1, Width - 3, Height - 3), Height / 10);
			// A Windows-style blue selection, visible on the light wallpaper.
			using Brush fill = new SolidBrush(Color.FromArgb(60, 0, 120, 215));
			using Pen outline = new Pen(Color.FromArgb(170, 0, 120, 215));
			graphics.FillPath(fill, highlight);
			graphics.DrawPath(outline, highlight);
		}
		int top = LogicalToDeviceUnits(Above);
		graphics.DrawImage(image, (Width - image.Width) / 2, top, image.Width, image.Height);
		int labelTop = top + image.Height + LogicalToDeviceUnits(Gap);
		Rectangle label = new Rectangle(2, labelTop, Width - 4, Height - labelTop - LogicalToDeviceUnits(Below));
		// The label is drawn as an outline: a soft white glow, then bold dark text over it, smoothed, so
		// it reads the same over any part of the wallpaper (GDI text drawn twice gave no visible glow).
		using StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisWord };
		using GraphicsPath text = new GraphicsPath();
		float pixels = Font.SizeInPoints * DeviceDpi / 72f;
		text.AddString(Text, Font.FontFamily, (int)FontStyle.Bold, pixels, label, format);
		graphics.SmoothingMode = SmoothingMode.AntiAlias;
		graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
		float glow = Math.Max(2f, LogicalToDeviceUnits(2));
		using (Pen outer = new Pen(Color.FromArgb(90, 255, 255, 255), glow * 2.5f) { LineJoin = LineJoin.Round })
		using (Pen inner = new Pen(Color.FromArgb(230, 255, 255, 255), glow * 1.5f) { LineJoin = LineJoin.Round })
		{
			graphics.DrawPath(outer, text);
			graphics.DrawPath(inner, text);
		}
		using Brush ink = new SolidBrush(ForeColor);
		graphics.FillPath(ink, text);
	}

	private static GraphicsPath Rounded(Rectangle bounds, int radius)
	{
		GraphicsPath path = new GraphicsPath();
		int diameter = Math.Max(2, radius * 2);
		path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
		path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
		path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
		path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
		path.CloseFigure();
		return path;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			image.Dispose();
		}
		base.Dispose(disposing);
	}
}
