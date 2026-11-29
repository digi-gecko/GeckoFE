using System;
using System.Drawing;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// A label that wraps to the width it has in the window: its parent's width, or its column's in a
/// TableLayoutPanel. It follows the window as it is resized, at any DPI, so text longer than a line
/// wraps instead of being cut off or running past the edge.
/// </summary>
public sealed class WrapLabel : Label
{
	private Control watched;

	public WrapLabel()
	{
		AutoSize = true;
	}

	protected override void OnParentChanged(EventArgs e)
	{
		base.OnParentChanged(e);
		if (watched != null)
		{
			watched.Layout -= OnParentLayout;
		}
		watched = Parent;
		if (watched != null)
		{
			watched.Layout += OnParentLayout;
		}
		Fit();
	}

	private bool fitPosted;

	/// <summary>
	/// The Layout event comes before the parent lays out, so a table's column widths are still the old
	/// ones: fit now, and again once the layout has finished.
	/// </summary>
	private void OnParentLayout(object sender, LayoutEventArgs e)
	{
		Fit();
		if (!fitPosted && IsHandleCreated && !IsDisposed)
		{
			fitPosted = true;
			BeginInvoke(new Action(() =>
			{
				fitPosted = false;
				if (!IsDisposed)
				{
					Fit();
				}
			}));
		}
	}

	protected override void OnHandleCreated(EventArgs e)
	{
		base.OnHandleCreated(e);
		Fit();
	}

	/// <summary>Sets the wrapping width to the space available; only when it changes, so layout settles.</summary>
	private void Fit()
	{
		int available = Available();
		if (available <= 0)
		{
			return;
		}
		int width = Math.Max(40, available - Margin.Horizontal);
		if (MaximumSize.Width != width)
		{
			MaximumSize = new Size(width, 0);
		}
	}

	private int Available()
	{
		if (Parent is TableLayoutPanel table)
		{
			int[] widths = table.GetColumnWidths();
			int column = table.GetColumn(this);
			if (column < 0 || column >= widths.Length)
			{
				return 0;
			}
			int span = Math.Min(table.GetColumnSpan(this), widths.Length - column);
			int total = 0;
			for (int i = column; i < column + span; i++)
			{
				total += widths[i];
			}
			return total;
		}
		return Parent == null ? 0 : Parent.ClientSize.Width - Parent.Padding.Horizontal;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing && watched != null)
		{
			watched.Layout -= OnParentLayout;
			watched = null;
		}
		base.Dispose(disposing);
	}
}
