using System.Drawing.Drawing2D;

namespace WinPEExplorer.App;

internal static class GlyphPainter
{
    public static void Draw(Graphics graphics, string glyph, Rectangle bounds, Color color)
    {
        var state = graphics.Save();
        try
        {
            var size = Math.Min(bounds.Width, bounds.Height) * 0.65f;
            graphics.TranslateTransform(bounds.Left + (bounds.Width - size) / 2, bounds.Top + (bounds.Height - size) / 2);
            graphics.ScaleTransform(size / 24, size / 24);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var brush = new SolidBrush(color);
            void Line(float x, float y, float x2, float y2) => graphics.DrawLine(pen, x, y, x2, y2);
            void Box(float x, float y, float w, float h) => graphics.DrawRectangle(pen, x, y, w, h);
            switch (glyph)
            {
                case FluentGlyph.Back:
                    Line(20, 12, 4, 12); Line(4, 12, 11, 5); Line(4, 12, 11, 19); break;
                case FluentGlyph.Forward:
                    Line(4, 12, 20, 12); Line(20, 12, 13, 5); Line(20, 12, 13, 19); break;
                case FluentGlyph.Up:
                    Line(12, 20, 12, 4); Line(12, 4, 5, 11); Line(12, 4, 19, 11); break;
                case FluentGlyph.Refresh:
                    graphics.DrawArc(pen, 4, 4, 16, 16, 40, 290);
                    Line(20, 3, 20, 9); Line(20, 9, 14, 9); break;
                case FluentGlyph.Add:
                    Line(12, 3, 12, 21); Line(3, 12, 21, 12); break;
                case FluentGlyph.Close:
                case FluentGlyph.Cancel:
                    Line(5, 5, 19, 19); Line(5, 19, 19, 5); break;
                case FluentGlyph.Minimize:
                    Line(4, 17, 20, 17); break;
                case FluentGlyph.Maximize:
                    Box(4, 4, 16, 16); break;
                case FluentGlyph.Restore:
                    Box(3, 7, 14, 14); Line(7, 3, 21, 3); Line(21, 3, 21, 17); break;
                case FluentGlyph.ChevronDown:
                    Line(5, 9, 12, 16); Line(12, 16, 19, 9); break;
                case FluentGlyph.Search:
                    graphics.DrawEllipse(pen, 3, 3, 12, 12); Line(14, 14, 21, 21); break;
                case FluentGlyph.Copy:
                    Box(3, 3, 13, 14); Box(8, 8, 13, 14); break;
                case FluentGlyph.Cut:
                    graphics.DrawEllipse(pen, 2, 15, 7, 7); graphics.DrawEllipse(pen, 15, 15, 7, 7);
                    Line(6, 16, 19, 2); Line(18, 16, 5, 2); break;
                case FluentGlyph.Paste:
                    Box(5, 5, 14, 17); Box(9, 2, 6, 5); break;
                case FluentGlyph.Rename:
                    Box(2, 7, 20, 11); Line(12, 3, 12, 21); Line(9, 3, 15, 3); Line(9, 21, 15, 21); break;
                case FluentGlyph.Delete:
                    Box(6, 6, 12, 15); Line(3, 5, 21, 5); Line(9, 2, 15, 2);
                    Line(10, 9, 10, 18); Line(14, 9, 14, 18); break;
                case FluentGlyph.Sort:
                    Line(6, 3, 6, 21); Line(2, 17, 6, 21); Line(6, 21, 10, 17);
                    Line(13, 5, 22, 5); Line(13, 11, 19, 11); Line(13, 17, 16, 17); break;
                case FluentGlyph.View:
                    for (var row = 0; row < 2; row++)
                        for (var column = 0; column < 2; column++)
                            Box(3 + column * 11, 3 + row * 11, 7, 7);
                    break;
                case FluentGlyph.More:
                    for (var x = 4; x <= 20; x += 8) graphics.FillEllipse(brush, x - 1.5f, 10.5f, 3, 3);
                    break;
                case FluentGlyph.Details:
                    Box(3, 3, 18, 18); Line(15, 3, 15, 21); Line(6, 8, 12, 8); Line(6, 12, 12, 12); break;
                case FluentGlyph.Share:
                case FluentGlyph.Move:
                    Line(6, 14, 6, 21); Line(6, 21, 21, 21); Line(21, 21, 21, 14);
                    Line(4, 14, 18, 4); Line(18, 4, 11, 4); Line(18, 4, 18, 11); break;
                case FluentGlyph.Computer:
                case FluentGlyph.Desktop:
                    Box(2, 3, 20, 14); Line(12, 17, 12, 21); Line(7, 21, 17, 21); break;
                case FluentGlyph.Drive:
                    Box(2, 7, 20, 12); Line(3, 15, 21, 15); graphics.FillEllipse(brush, 17, 16, 2, 2); break;
                case FluentGlyph.Folder:
                    graphics.DrawPolygon(pen, [new PointF(2, 5), new PointF(10, 5), new PointF(13, 8),
                        new PointF(22, 8), new PointF(22, 20), new PointF(2, 20)]);
                    break;
                case FluentGlyph.Pin:
                    Line(8, 3, 18, 3); Line(10, 3, 10, 11); Line(16, 3, 16, 11);
                    Line(7, 12, 19, 12); Line(13, 12, 13, 22); break;
                default:
                    Box(5, 2, 14, 20); Line(8, 8, 16, 8); Line(8, 12, 16, 12); Line(8, 16, 14, 16); break;
            }
        }
        finally
        {
            graphics.Restore(state);
        }
    }
}
