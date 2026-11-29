using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// One Help page, laid out and drawn by itself with WinForms' own text drawing (no browser or rich-text
/// control, which Windows PE may lack): a title, headings, paragraphs, numbered steps, bullets, two-column
/// tables and Warning or Note boxes, with **bold** and `controls` inside the text. Lines are capped at a
/// comfortable reading length, and wrapped lines of a step or bullet line up with its first line.
/// </summary>
internal sealed class HelpPage : Control
{
	/// <summary>The longest line, in average characters, before text wraps: easier to follow than the window's full width.</summary>
	private const int ReadingWidth = 84;

	private static readonly Color BodyText = Color.FromArgb(31, 31, 31);
	private static readonly Color Muted = Color.FromArgb(214, 221, 229);
	private static readonly Color HeadingColour = Color.FromArgb(25, 45, 70);
	private static readonly Color ChipBack = Color.FromArgb(232, 238, 245);
	private static readonly Color ChipBorder = Color.FromArgb(196, 210, 226);
	private static readonly Color ChipText = Color.FromArgb(14, 56, 100);
	private static readonly Color TableShade = Color.FromArgb(246, 248, 250);
	private static readonly Color WarningBack = Color.FromArgb(255, 245, 230), WarningBar = Color.FromArgb(217, 119, 6), WarningText = Color.FromArgb(150, 72, 0);
	private static readonly Color NoteBack = Color.FromArgb(234, 243, 252), NoteText = Color.FromArgb(11, 79, 138);

	private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

	private readonly List<Action<Graphics>> painters = new List<Action<Graphics>>();

	private HelpSection section;

	private int laidOutWidth = -1;

	private Font body, bold, title, heading, number;

	public HelpPage()
	{
		SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
		BackColor = Color.White;
		TabStop = false;
	}

	/// <summary>Shows a page.</summary>
	public void SetSection(HelpSection value)
	{
		section = value;
		laidOutWidth = -1;
		Invalidate();
	}

	/// <summary>The height the page needs at <paramref name="width"/>.</summary>
	public int HeightFor(int width) => Arrange(width);

	protected override void OnSizeChanged(EventArgs e)
	{
		base.OnSizeChanged(e);
		laidOutWidth = -1;
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		if (laidOutWidth != Width)
		{
			Arrange(Width);
		}
		e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
		foreach (Action<Graphics> paint in painters)
		{
			paint(e.Graphics);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			DisposeFonts();
		}
		base.Dispose(disposing);
	}

	private void DisposeFonts()
	{
		foreach (Font font in new[] { bold, title, heading, number })
		{
			font?.Dispose();
		}
		bold = title = heading = number = null;
	}

	private int Px(int value) => Ui.Px(this, value);

	/// <summary>Works out where everything goes at this width and records how to draw it; returns the height.</summary>
	private int Arrange(int width)
	{
		if (section == null || width <= 0)
		{
			return 0;
		}
		if (bold == null || body != Font)
		{
			DisposeFonts();
			body = Font;
			bold = new Font(body, FontStyle.Bold);
			title = new Font(body.FontFamily, body.Size * 1.55f, FontStyle.Bold);
			heading = new Font(body.FontFamily, body.Size * 1.15f, FontStyle.Bold);
			number = new Font(body.FontFamily, body.Size * 0.85f, FontStyle.Bold);
		}
		painters.Clear();
		int left = Px(28);
		int averageChar = Math.Max(1, TextRenderer.MeasureText("abcdefghijklmnopqrstuvwxyz", body, Size.Empty, Flags).Width / 26);
		int textWidth = Math.Max(Px(200), Math.Min(width - left - Px(28), averageChar * ReadingWidth));
		int line = LineHeight(body);
		int y = Px(18);

		y += DrawRich(section.Title, title, title, Ui.Accent, left, y, textWidth) + Px(8);
		int ruleY = y;
		painters.Add(g =>
		{
			using Pen pen = new Pen(Muted, Math.Max(1, Px(1)));
			g.DrawLine(pen, left, ruleY, left + textWidth, ruleY);
		});
		y += Px(14);

		foreach (HelpBlock block in section.Blocks)
		{
			if (block.Heading != "")
			{
				y += Px(14);
				y += DrawRich(block.Heading, heading, heading, HeadingColour, left, y, textWidth) + Px(8);
			}
			switch (block.Kind)
			{
				case HelpKind.Text:
					foreach (string paragraph in block.Lines)
					{
						y += DrawRich(paragraph, body, bold, BodyText, left, y, textWidth) + Px(12);
					}
					break;
				case HelpKind.Steps:
					int step = 0;
					foreach (string item in block.Lines)
					{
						step++;
						int indent = Px(36);
						int diameter = (int)(line * 0.92);
						int top = y + (line - diameter) / 2 - Px(1);
						string label = step.ToString();
						painters.Add(g =>
						{
							Rectangle circle = new Rectangle(left, top, diameter, diameter);
							using (SolidBrush brush = new SolidBrush(Ui.Accent))
							{
								g.FillEllipse(brush, circle);
							}
							TextRenderer.DrawText(g, label, number, circle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
						});
						y += DrawRich(item, body, bold, BodyText, left + indent, y, textWidth - indent) + Px(12);
					}
					break;
				case HelpKind.Bullets:
					foreach (string item in block.Lines)
					{
						int indent = Px(24);
						int dot = Math.Max(4, Px(6));
						int top = y + line / 2 - dot / 2 - Px(1);
						painters.Add(g =>
						{
							using SolidBrush brush = new SolidBrush(Ui.Accent);
							g.FillEllipse(brush, left + Px(6), top, dot, dot);
						});
						y += DrawRich(item, body, bold, BodyText, left + indent, y, textWidth - indent) + Px(14);
					}
					break;
				case HelpKind.Table:
					y = DrawTable(block, left, y, textWidth) + Px(14);
					break;
				case HelpKind.Warning:
				case HelpKind.Note:
					y = DrawCallout(block, left, y, textWidth) + Px(14);
					break;
			}
		}
		laidOutWidth = width;
		return y + Px(20);
	}

	private int DrawTable(HelpBlock block, int left, int y, int width)
	{
		int pad = Px(10);
		string[][] rows = block.Lines.Select(l => l.Split('\t')).ToArray();
		// The term column fits its longest term, up to a third of the table.
		int termWidth = Math.Min(width / 3, rows.Max(r => Measure(Strip(r[0]), bold)) + 2 * pad);
		int top = y;
		for (int index = 0; index < rows.Length; index++)
		{
			int rowTop = y;
			int termHeight = Wrap(rows[index][0], bold, bold, termWidth - 2 * pad, out List<Action<Graphics>> term, left + pad, rowTop + pad, BodyText);
			int textHeight = Wrap(rows[index][1], body, bold, width - termWidth - pad, out List<Action<Graphics>> text, left + termWidth, rowTop + pad, BodyText);
			int height = Math.Max(termHeight, textHeight) + 2 * pad;
			bool shaded = index % 2 == 0;
			painters.Add(g =>
			{
				if (shaded)
				{
					using SolidBrush brush = new SolidBrush(TableShade);
					g.FillRectangle(brush, left, rowTop, width, height);
				}
				using Pen pen = new Pen(Muted, Math.Max(1, Px(1)));
				g.DrawLine(pen, left, rowTop + height, left + width, rowTop + height);
			});
			painters.AddRange(term);
			painters.AddRange(text);
			y += height;
		}
		int tableTop = top;
		int tableBottom = y;
		painters.Add(g =>
		{
			using Pen pen = new Pen(Muted, Math.Max(1, Px(1)));
			g.DrawLine(pen, left, tableTop, left + width, tableTop);
		});
		return tableBottom;
	}

	private int DrawCallout(HelpBlock block, int left, int y, int width)
	{
		bool warning = block.Kind == HelpKind.Warning;
		int bar = Math.Max(3, Px(4));
		int pad = Px(12);
		int x = left + bar + pad;
		int inner = width - bar - 2 * pad;
		Color back = warning ? WarningBack : NoteBack;
		Color barColour = warning ? WarningBar : Ui.Accent;
		Color labelColour = warning ? WarningText : NoteText;
		List<Action<Graphics>> content = new List<Action<Graphics>>();
		int cursor = y + pad;
		cursor += Wrap(warning ? "Warning" : "Note", bold, bold, inner, out List<Action<Graphics>> label, x, cursor, labelColour) + Px(4);
		content.AddRange(label);
		foreach (string paragraph in block.Lines)
		{
			// A line starting "- " is a bullet: a dot in the box's colour, the text indented as in a bullet list.
			if (paragraph.StartsWith("- ", StringComparison.Ordinal))
			{
				int indent = Px(24);
				int dot = Math.Max(4, Px(6));
				int top = cursor + LineHeight(body) / 2 - dot / 2 - Px(1);
				content.Add(g =>
				{
					using SolidBrush brush = new SolidBrush(barColour);
					g.FillEllipse(brush, x + Px(6), top, dot, dot);
				});
				cursor += Wrap(paragraph.Substring(2), body, bold, inner - indent, out List<Action<Graphics>> item, x + indent, cursor, BodyText) + Px(6);
				content.AddRange(item);
				continue;
			}
			cursor += Wrap(paragraph, body, bold, inner, out List<Action<Graphics>> text, x, cursor, BodyText) + Px(6);
			content.AddRange(text);
		}
		int height = cursor - Px(6) + pad - y;
		painters.Add(g =>
		{
			using (SolidBrush brush = new SolidBrush(back))
			{
				g.FillRectangle(brush, left, y, width, height);
			}
			using SolidBrush edge = new SolidBrush(barColour);
			g.FillRectangle(edge, left, y, bar, height);
		});
		painters.AddRange(content);
		return y + height;
	}

	private int DrawRich(string markup, Font regular, Font strong, Color colour, int x, int y, int width)
	{
		int height = Wrap(markup, regular, strong, width, out List<Action<Graphics>> parts, x, y, colour);
		painters.AddRange(parts);
		return height;
	}

	private static int LineHeight(Font font) => (int)Math.Ceiling(font.Height * 1.22);

	private static int Measure(string text, Font font) => text.Length == 0 ? 0 : TextRenderer.MeasureText(text, font, Size.Empty, Flags).Width;

	private static string Strip(string markup) => markup.Replace("**", "").Replace("`", "");

	private enum Style
	{
		Plain,
		Bold,
		Control
	}

	/// <summary>A word (or a whole `control`) and anything stuck to it without a space, such as a following full stop.</summary>
	private sealed record Piece(string Words, Style Style);

	/// <summary>
	/// Wraps marked-up text (**bold**, `control`) into lines at <paramref name="width"/>, recording how to
	/// draw each piece at its place; returns the height used.
	/// </summary>
	private int Wrap(string markup, Font regular, Font strong, int width, out List<Action<Graphics>> draw, int x, int y, Color colour)
	{
		draw = new List<Action<Graphics>>();
		int line = LineHeight(regular);
		int space = Math.Max(1, Measure("a a", regular) - Measure("aa", regular));
		int chipPad = Px(4);
		// Pieces, grouped into words: a group breaks only where the text has a space.
		List<List<Piece>> groups = new List<List<Piece>> { new List<Piece>() };
		Style style = Style.Plain;
		foreach (string token in Regex.Split(markup, @"(\*\*|`)"))
		{
			if (token == "**")
			{
				style = style == Style.Bold ? Style.Plain : Style.Bold;
				continue;
			}
			if (token == "`")
			{
				style = style == Style.Control ? Style.Plain : Style.Control;
				continue;
			}
			if (style == Style.Control)
			{
				groups[^1].Add(new Piece(token, Style.Control));
				continue;
			}
			foreach (Match word in Regex.Matches(token, @"\s+|\S+"))
			{
				if (char.IsWhiteSpace(word.Value[0]))
				{
					if (groups[^1].Count > 0)
					{
						groups.Add(new List<Piece>());
					}
					continue;
				}
				groups[^1].Add(new Piece(word.Value, style));
			}
		}
		int cx = 0;
		int cy = 0;
		foreach (List<Piece> group in groups.Where(g => g.Count > 0))
		{
			int groupWidth = group.Sum(p => PieceWidth(p, regular, strong, chipPad));
			if (cx > 0 && cx + space + groupWidth > width)
			{
				cx = 0;
				cy += line;
			}
			else if (cx > 0)
			{
				cx += space;
			}
			foreach (Piece piece in group)
			{
				int pieceWidth = PieceWidth(piece, regular, strong, chipPad);
				int px = x + cx;
				int py = y + cy;
				Font font = piece.Style == Style.Plain ? regular : strong;
				string text = piece.Words;
				if (piece.Style == Style.Control)
				{
					int textHeight = font.Height;
					int chipTop = py + (line - textHeight) / 2 - Px(1);
					draw.Add(g =>
					{
						Rectangle chip = new Rectangle(px, chipTop, pieceWidth, textHeight + Px(2));
						using (GraphicsPath path = Rounded(chip, Px(4)))
						using (SolidBrush brush = new SolidBrush(ChipBack))
						using (Pen pen = new Pen(ChipBorder, Math.Max(1, Px(1))))
						{
							g.FillPath(brush, path);
							g.DrawPath(pen, path);
						}
						TextRenderer.DrawText(g, text, font, new Point(px + chipPad, chipTop + Px(1)), ChipText, Flags);
					});
				}
				else
				{
					int textTop = py + (line - font.Height) / 2;
					draw.Add(g => TextRenderer.DrawText(g, text, font, new Point(px, textTop), colour, Flags));
				}
				cx += pieceWidth;
			}
		}
		return cy + line;
	}

	private static int PieceWidth(Piece piece, Font regular, Font strong, int chipPad) => piece.Style switch
	{
		Style.Plain => Measure(piece.Words, regular),
		Style.Bold => Measure(piece.Words, strong),
		_ => Measure(piece.Words, strong) + 2 * chipPad
	};

	private static GraphicsPath Rounded(Rectangle r, int radius)
	{
		int d = Math.Max(2, radius * 2);
		GraphicsPath path = new GraphicsPath();
		path.AddArc(r.Left, r.Top, d, d, 180, 90);
		path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
		path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
		path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
		path.CloseFigure();
		return path;
	}
}
