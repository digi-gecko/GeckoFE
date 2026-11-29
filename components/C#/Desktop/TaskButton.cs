using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// A taskbar window button, drawn here so its icon is always vertically centred, and centred
/// across the button when there is no title. Left to Button, a title that wraps in a narrow
/// button pushes the icon down.
/// </summary>
internal sealed class TaskButton : Button
{
	private readonly int iconSide;

	private Image picture;

	private string title = "";

	public TaskButton(int iconSide)
	{
		this.iconSide = iconSide;
		FlatStyle = FlatStyle.Flat;
		ForeColor = Color.White;
		FlatAppearance.BorderSize = 0;
	}

	/// <summary>The window's icon. The button owns it and disposes the one it replaces.</summary>
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public Image Picture
	{
		get => picture;
		set
		{
			picture?.Dispose();
			picture = value;
			Invalidate();
		}
	}

	/// <summary>The window's title; empty shows only the icon.</summary>
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public string Title
	{
		get => title;
		set
		{
			title = value ?? "";
			AccessibleName = title;
			Invalidate();
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		int gap = LogicalToDeviceUnits(6);
		bool iconOnly = title == "";
		int left = iconOnly ? (Width - iconSide) / 2 : gap;
		if (picture != null)
		{
			e.Graphics.DrawImage(picture, left, (Height - iconSide) / 2, iconSide, iconSide);
		}
		if (!iconOnly)
		{
			int text = left + iconSide + gap;
			TextRenderer.DrawText(e.Graphics, title, Font, new Rectangle(text, 0, Width - text - gap, Height), ForeColor,
				TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			picture?.Dispose();
			picture = null;
		}
		base.Dispose(disposing);
	}
}
