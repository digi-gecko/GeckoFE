using System.Drawing.Drawing2D;
using System.ComponentModel;

namespace WinPEExplorer.App;

internal static class ModernPalette
{
    public static readonly Color TitleBar = Color.FromArgb(243, 243, 243);
    public static readonly Color Chrome = Color.FromArgb(249, 249, 249);
    public static readonly Color Surface = Color.FromArgb(255, 255, 255);
    public static readonly Color SurfaceSecondary = Color.FromArgb(249, 249, 249);
    public static readonly Color Border = Color.FromArgb(224, 224, 224);
    public static readonly Color Text = Color.FromArgb(32, 32, 32);
    public static readonly Color MutedText = Color.FromArgb(96, 96, 96);
    public static readonly Color DisabledText = Color.FromArgb(160, 160, 160);
    public static readonly Color Hover = Color.FromArgb(232, 232, 232);
    public static readonly Color Pressed = Color.FromArgb(218, 218, 218);
    public static readonly Color Selection = Color.FromArgb(225, 239, 252);
    public static readonly Color NavigationSelection = Color.FromArgb(218, 218, 218);
    public static readonly Color Accent = Color.FromArgb(0, 95, 184);
    public static readonly Color ReadOnly = Color.FromArgb(179, 38, 30);
    public static readonly Color ReadWrite = Color.FromArgb(16, 124, 65);

    public static Font CreateTextFont(float size, FontStyle style = FontStyle.Regular) =>
        new("Open Sans", size, style, GraphicsUnit.Point); // installed in the GeckoFE image (from components\fonts)

}

internal static class FluentGlyph
{
    public const string Back = "\uE72B";
    public const string Forward = "\uE72A";
    public const string Up = "\uE74A";
    public const string Refresh = "\uE72C";
    public const string Add = "\uE710";
    public const string Folder = "\uE8B7";
    public const string Copy = "\uE8C8";
    public const string Cut = "\uE8C6";
    public const string Paste = "\uE77F";
    public const string Move = "\uE8DE";
    public const string Rename = "\uE8AC";
    public const string Delete = "\uE74D";
    public const string Star = "\uE734";
    public const string View = "\uE890";
    public const string Cancel = "\uE711";
    public const string Home = "\uE80F";
    public const string Desktop = "\uE7F4";
    public const string Download = "\uE896";
    public const string Document = "\uE8A5";
    public const string Picture = "\uE8B9";
    public const string Music = "\uE8D6";
    public const string Video = "\uE8B2";
    public const string Drive = "\uEDA2";
    public const string Shield = "\uEA18";
    public const string ChevronDown = "\uE70D";
    public const string Search = "\uE721";
    public const string More = "\uE712";
    public const string Sort = "\uE8CB";
    public const string Share = "\uE72D";
    public const string Details = "\uE8A7";
    public const string Pin = "\uE718";
    public const string Close = "\uE8BB";
    public const string Minimize = "\uE921";
    public const string Maximize = "\uE922";
    public const string Restore = "\uE923";
    public const string Computer = "\uE7F8";
    public const string Network = "\uE968";
}

internal sealed class ModernCommandButton : Button
{
    private bool _hovered;
    private bool _pressed;
    private bool _checked;
    private bool _selected;
    private Image? _iconImage;

    public ModernCommandButton(string glyph, string label, bool iconOnly = false)
    {
        Glyph = glyph;
        IconOnly = iconOnly;
        Text = label;
        AccessibleName = string.IsNullOrWhiteSpace(label) ? "Command" : label;
        AutoEllipsis = true;
        BackColor = ModernPalette.Chrome;
        Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Font = ModernPalette.CreateTextFont(10f);
        ForeColor = ModernPalette.Text;
        Height = 36;
        Margin = new Padding(2, 4, 2, 4);
        TabStop = true;
        UseMnemonic = false;
        UseVisualStyleBackColor = false;
        Width = iconOnly ? 44 : 104;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    public string Glyph { get; }

    public bool IconOnly { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Image? IconImage
    {
        get => _iconImage;
        set
        {
            _iconImage = value;
            Invalidate();
        }
    }

    [DefaultValue("")]
    public string TrailingGlyph { get; set; } = string.Empty;

    [DefaultValue(false)]
    public bool NavigationStyle { get; set; }

    [DefaultValue(false)]
    public bool CheckOnClick { get; set; }

    [DefaultValue(false)]
    public bool ShowSelectionAccent { get; set; }

    [DefaultValue(false)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
            {
                return;
            }

            _checked = value;
            Invalidate();
        }
    }

    [DefaultValue(false)]
    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }

            _selected = value;
            Invalidate();
        }
    }

    protected override void OnClick(EventArgs eventArgs)
    {
        if (CheckOnClick)
        {
            Checked = !Checked;
        }

        base.OnClick(eventArgs);
    }

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        _hovered = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnMouseDown(MouseEventArgs eventArgs)
    {
        if (eventArgs.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }

        base.OnMouseDown(eventArgs);
    }

    protected override void OnMouseUp(MouseEventArgs eventArgs)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? ModernPalette.Chrome);
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        var background = GetBackgroundColor();
        if (background != Color.Transparent)
        {
            using var path = CreateRoundedRectangle(bounds, LogicalToDeviceUnits(5));
            using var brush = new SolidBrush(background);
            eventArgs.Graphics.FillPath(brush, path);
        }

        var color = Enabled ? ModernPalette.Text : ModernPalette.DisabledText;
        var glyphWidth = IconOnly ? Width : LogicalToDeviceUnits(28);
        var glyphBounds = new Rectangle(IconOnly ? 0 : LogicalToDeviceUnits(4), 0, glyphWidth, Height);
        if (IconImage is not null)
        {
            var iconSize = LogicalToDeviceUnits(NavigationStyle ? 22 : 20);
            var iconBounds = new Rectangle(
                glyphBounds.Left + Math.Max(0, (glyphBounds.Width - iconSize) / 2),
                Math.Max(0, (Height - iconSize) / 2),
                iconSize,
                iconSize);
            eventArgs.Graphics.DrawImage(IconImage, iconBounds);
        }
        else
        {
            GlyphPainter.Draw(eventArgs.Graphics, Glyph, glyphBounds, color);
        }

        if (!IconOnly)
        {
            var trailingWidth = string.IsNullOrEmpty(TrailingGlyph) ? 0 : LogicalToDeviceUnits(20);
            var textBounds = new Rectangle(LogicalToDeviceUnits(36), 0, Math.Max(0, Width - LogicalToDeviceUnits(42) - trailingWidth), Height);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Text,
                Font,
                textBounds,
                color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            if (trailingWidth > 0)
            {
                GlyphPainter.Draw(eventArgs.Graphics, TrailingGlyph,
                    new Rectangle(Width - trailingWidth - LogicalToDeviceUnits(5), 0, trailingWidth, Height), color);
            }
        }

        if (ShowSelectionAccent && IsSelected)
        {
            using var accent = new SolidBrush(ModernPalette.Accent);
            eventArgs.Graphics.FillRectangle(accent, 0, LogicalToDeviceUnits(8), LogicalToDeviceUnits(3), Height - LogicalToDeviceUnits(16));
        }

        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(eventArgs.Graphics, Rectangle.Inflate(bounds, -LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3)));
        }
    }

    private Color GetBackgroundColor()
    {
        if (IsSelected || Checked)
        {
            return NavigationStyle ? ModernPalette.NavigationSelection : ModernPalette.Selection;
        }

        if (_pressed)
        {
            return ModernPalette.Pressed;
        }

        return _hovered ? ModernPalette.Hover : Color.Transparent;
    }

    private static GraphicsPath CreateRoundedRectangle(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class ModernAddressBar : UserControl
{
    private readonly TextBox _editor;
    private string _addressText = string.Empty;
    private readonly List<(Rectangle Bounds, string Path)> _breadcrumbs = [];
    public event EventHandler<string>? NavigateRequested;

    public ModernAddressBar()
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Inherit;
        _editor = new TextBox
        {
            AccessibleName = "Address",
            BackColor = ModernPalette.Surface,
            BorderStyle = BorderStyle.None,
            ForeColor = ModernPalette.Text,
            Multiline = false,
            AcceptsReturn = false,
            WordWrap = false,
            TabIndex = 0,
            Visible = false
        };
        _editor.Enter += (_, _) => Invalidate();
        _editor.Leave += (_, _) =>
        {
            _addressText = _editor.Text;
            EndEdit();
        };
        _editor.TextChanged += (_, _) => base.Text = _editor.Text;
        Controls.Add(_editor);
        AccessibleName = "Address";
        BackColor = ModernPalette.Chrome;
        Font = ModernPalette.CreateTextFont(10.5f);
        Height = 36;
        Margin = new Padding(4, 6, 4, 6);
        MinimumSize = new Size(110, 32);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        ResumeLayout(performLayout: true);
    }

    public TextBox Editor => _editor;

    [DefaultValue("")]
    public string AddressText
    {
        get => _editor.Text;
        set
        {
            _addressText = value;
            _editor.Text = value;
            EndEdit();
            Invalidate();
        }
    }

    public void BeginEdit()
    {
        _editor.Visible = true;
        _editor.BringToFront();
        _editor.Focus();
        _editor.SelectAll();
        Invalidate();
    }

    public void EndEdit()
    {
        _editor.Visible = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs eventArgs)
    {
        var match = _breadcrumbs.FirstOrDefault(item => item.Bounds.Contains(eventArgs.Location));
        if (!_editor.Visible && match.Path is not null && eventArgs.Button == MouseButtons.Left)
        {
            NavigateRequested?.Invoke(this, match.Path);
        }
        else
        {
            BeginEdit();
        }
        base.OnMouseDown(eventArgs);
    }

    protected override void OnLayout(LayoutEventArgs eventArgs)
    {
        base.OnLayout(eventArgs);
        var editorHeight = _editor.PreferredHeight;
        _editor.SetBounds(LogicalToDeviceUnits(36), Math.Max(0, (Height - editorHeight) / 2), Math.Max(0, Width - LogicalToDeviceUnits(48)), editorHeight);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = CreateRoundedRectangle(bounds, LogicalToDeviceUnits(7));
        using var background = new SolidBrush(ModernPalette.Surface);
        using var border = new Pen(_editor.Focused ? ModernPalette.Accent : ModernPalette.Border);
        eventArgs.Graphics.FillPath(background, path);
        eventArgs.Graphics.DrawPath(border, path);
        GlyphPainter.Draw(eventArgs.Graphics, FluentGlyph.Computer,
            new Rectangle(LogicalToDeviceUnits(6), 0, LogicalToDeviceUnits(26), Height), ModernPalette.MutedText);

        if (!_editor.Visible)
        {
            DrawBreadcrumb(eventArgs.Graphics, new Rectangle(LogicalToDeviceUnits(36), 0, Math.Max(0, Width - LogicalToDeviceUnits(48)), Height));
        }
    }

    private void DrawBreadcrumb(Graphics graphics, Rectangle bounds)
    {
        var segments = GetBreadcrumbSegments(_addressText);
        _breadcrumbs.Clear();
        var x = bounds.Left;
        foreach (var segment in segments)
        {
            if (x >= bounds.Right)
            {
                break;
            }

            var textWidth = Math.Min(TextRenderer.MeasureText(segment.Label, Font).Width + LogicalToDeviceUnits(8), Math.Max(0, bounds.Right - x));
            TextRenderer.DrawText(
                graphics,
                segment.Label,
                Font,
                new Rectangle(x, 0, textWidth, Height),
                ModernPalette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            _breadcrumbs.Add((new Rectangle(x, 0, textWidth, Height), segment.Path));
            x += textWidth;
            if (segment != segments[^1] && x + LogicalToDeviceUnits(22) < bounds.Right)
            {
                GlyphPainter.Draw(graphics, FluentGlyph.Forward,
                    new Rectangle(x, 0, LogicalToDeviceUnits(20), Height), ModernPalette.MutedText);
                x += LogicalToDeviceUnits(22);
            }
        }
    }

    internal static List<(string Label, string Path)> GetBreadcrumbSegments(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Equals(ExplorerForm.ThisPcLocation, StringComparison.OrdinalIgnoreCase))
        {
            return [("This PC", ExplorerForm.ThisPcLocation)];
        }

        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var segments = new List<(string Label, string Path)> { ("This PC", ExplorerForm.ThisPcLocation) };
        if (!string.IsNullOrWhiteSpace(root))
        {
            var driveName = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            try
            {
                if (!root.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    var drive = new DriveInfo(root);
                    var label = drive.IsReady && !string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.VolumeLabel : "Local Disk";
                    driveName = $"{label} ({driveName})";
                }
            }
            catch (IOException)
            {
                // The root name remains useful for disconnected removable media.
            }

            segments.Add((driveName, root));
        }

        var remainder = fullPath[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(remainder))
        {
            var current = root;
            foreach (var part in remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                segments.Add((part, current));
            }
        }

        return segments;
    }

    private static GraphicsPath CreateRoundedRectangle(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class ModernSearchBox : UserControl
{
    public ModernSearchBox()
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Inherit;
        Editor = new TextBox
        {
            AccessibleName = "Search",
            BackColor = ModernPalette.Surface,
            BorderStyle = BorderStyle.None,
            ForeColor = ModernPalette.Text,
            Multiline = false,
            AcceptsReturn = false,
            WordWrap = false
        };
        Controls.Add(Editor);
        Font = ModernPalette.CreateTextFont(10.5f);
        BackColor = ModernPalette.Chrome;
        Height = 36;
        Margin = new Padding(4, 6, 4, 6);
        MinimumSize = new Size(100, 32);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        ResumeLayout(performLayout: true);
    }

    public TextBox Editor { get; }

    [DefaultValue("")]
    public string Placeholder
    {
        get => Editor.PlaceholderText;
        set => Editor.PlaceholderText = value;
    }

    protected override void OnLayout(LayoutEventArgs eventArgs)
    {
        base.OnLayout(eventArgs);
        var editorHeight = Editor.PreferredHeight;
        Editor.SetBounds(LogicalToDeviceUnits(12), Math.Max(0, (Height - editorHeight) / 2), Math.Max(0, Width - LogicalToDeviceUnits(44)), editorHeight);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = CreateRoundedRectangle(bounds, LogicalToDeviceUnits(7));
        using var background = new SolidBrush(ModernPalette.Surface);
        using var border = new Pen(Editor.Focused ? ModernPalette.Accent : ModernPalette.Border);
        eventArgs.Graphics.FillPath(background, path);
        eventArgs.Graphics.DrawPath(border, path);
        GlyphPainter.Draw(eventArgs.Graphics, FluentGlyph.Search,
            new Rectangle(Width - LogicalToDeviceUnits(32), 0, LogicalToDeviceUnits(24), Height), ModernPalette.Text);
    }

    private static GraphicsPath CreateRoundedRectangle(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class ExplorerTabHeader : Control
{
    private Image? _iconImage;
    public event EventHandler? SelectRequested;
    public event EventHandler? CloseRequested;

    [DefaultValue(true)]
    public bool IsSelected { get; set; } = true;

    public ExplorerTabHeader()
    {
        AccessibleName = "Current tab";
        BackColor = ModernPalette.TitleBar;
        Font = ModernPalette.CreateTextFont(9f);
        ForeColor = ModernPalette.Text;
        Height = 36;
        Text = "WinPEExplorer";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Image? IconImage
    {
        get => _iconImage;
        set
        {
            _iconImage = value;
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs eventArgs)
    {
        if (eventArgs.Button == MouseButtons.Middle ||
            (eventArgs.Button == MouseButtons.Left && eventArgs.X >= Width - LogicalToDeviceUnits(32)))
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (eventArgs.Button == MouseButtons.Left)
        {
            SelectRequested?.Invoke(this, EventArgs.Empty);
        }
        base.OnMouseClick(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(ModernPalette.TitleBar);
        var tabBounds = new Rectangle(LogicalToDeviceUnits(2), 0, Math.Max(LogicalToDeviceUnits(40), Width - LogicalToDeviceUnits(4)), Height);
        using var path = CreateTopRoundedRectangle(tabBounds, LogicalToDeviceUnits(8));
        using var surface = new SolidBrush(IsSelected ? ModernPalette.Surface : ModernPalette.TitleBar);
        eventArgs.Graphics.FillPath(surface, path);
        if (IconImage is not null)
        {
            var iconSize = LogicalToDeviceUnits(16);
            eventArgs.Graphics.DrawImage(IconImage, new Rectangle(LogicalToDeviceUnits(12), Math.Max(0, (Height - iconSize) / 2), iconSize, iconSize));
        }
        else
        {
            GlyphPainter.Draw(eventArgs.Graphics, FluentGlyph.Computer, new Rectangle(LogicalToDeviceUnits(8), LogicalToDeviceUnits(4), LogicalToDeviceUnits(24), Height - LogicalToDeviceUnits(4)), ModernPalette.Text);
        }

        TextRenderer.DrawText(eventArgs.Graphics, Text, Font, new Rectangle(LogicalToDeviceUnits(38), 0, Math.Max(0, Width - LogicalToDeviceUnits(70)), Height), ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        var closeSize = LogicalToDeviceUnits(18);
        GlyphPainter.Draw(eventArgs.Graphics, FluentGlyph.Close, new Rectangle(Width - LogicalToDeviceUnits(27), (Height - closeSize) / 2, closeSize, closeSize), ModernPalette.Text);
    }

    private static GraphicsPath CreateTopRoundedRectangle(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddLine(bounds.Right, bounds.Bottom, bounds.Left, bounds.Bottom);
        path.CloseFigure();
        return path;
    }
}

internal sealed class CaptionButton : Button
{
    private bool _hovered;

    public CaptionButton(string glyph, bool closeButton = false)
    {
        Glyph = glyph;
        IsCloseButton = closeButton;
        AccessibleName = closeButton ? "Close" : glyph == FluentGlyph.Minimize ? "Minimize" : "Maximize";
        BackColor = ModernPalette.TitleBar;
        FlatAppearance.BorderSize = 0;
        FlatStyle = FlatStyle.Flat;
        Height = 40;
        Margin = Padding.Empty;
        TabStop = false;
        Width = 46;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; }

    public bool IsCloseButton { get; }

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        _hovered = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var background = _hovered ? IsCloseButton ? Color.FromArgb(196, 43, 28) : Color.FromArgb(214, 226, 236) : ModernPalette.TitleBar;
        eventArgs.Graphics.Clear(background);
        var glyphSize = LogicalToDeviceUnits(18);
        var glyphBounds = new Rectangle((Width - glyphSize) / 2, (Height - glyphSize) / 2, glyphSize, glyphSize);
        GlyphPainter.Draw(eventArgs.Graphics, Glyph, glyphBounds, _hovered && IsCloseButton ? Color.White : ModernPalette.Text);
    }
}

internal sealed class ModernFileListView : ListView
{
    private int _hotItemIndex = -1;

    public ModernFileListView()
    {
        BackColor = ModernPalette.Surface;
        BorderStyle = BorderStyle.None;
        Dock = DockStyle.Fill;
        Font = ModernPalette.CreateTextFont(10.5f);
        ForeColor = ModernPalette.Text;
        FullRowSelect = true;
        GridLines = false;
        HeaderStyle = ColumnHeaderStyle.Clickable;
        HideSelection = false;
        MultiSelect = true;
        OwnerDraw = true;
        ShowItemToolTips = true;
        View = View.Details;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs eventArgs)
    {
        var header = eventArgs.Header;
        if (header is null)
        {
            return;
        }

        using var background = new SolidBrush(ModernPalette.SurfaceSecondary);
        using var border = new Pen(ModernPalette.Border);
        eventArgs.Graphics.FillRectangle(background, eventArgs.Bounds);
        eventArgs.Graphics.DrawLine(border, eventArgs.Bounds.Left, eventArgs.Bounds.Bottom - 1, eventArgs.Bounds.Right, eventArgs.Bounds.Bottom - 1);

        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        flags |= header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
        TextRenderer.DrawText(
            eventArgs.Graphics,
            header.Text,
            Font,
            Rectangle.Inflate(eventArgs.Bounds, -LogicalToDeviceUnits(8), 0),
            ModernPalette.MutedText,
            flags);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs eventArgs)
    {
        if (View != View.Details)
        {
            eventArgs.DrawDefault = true;
        }
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs eventArgs)
    {
        if (View != View.Details)
        {
            eventArgs.DrawDefault = true;
            return;
        }

        var item = eventArgs.Item;
        var subItem = eventArgs.SubItem;
        if (item is null || subItem is null)
        {
            return;
        }

        var selected = item.Selected;
        var hot = eventArgs.ItemIndex == _hotItemIndex;
        var backgroundColor = selected ? ModernPalette.Selection : hot ? ModernPalette.SurfaceSecondary : ModernPalette.Surface;
        using var background = new SolidBrush(backgroundColor);
        eventArgs.Graphics.FillRectangle(background, eventArgs.Bounds);

        var textBounds = Rectangle.Inflate(eventArgs.Bounds, -LogicalToDeviceUnits(8), 0);
        if (eventArgs.ColumnIndex == 0 && SmallImageList is not null && SmallImageList.Images.ContainsKey(item.ImageKey))
        {
            var image = SmallImageList.Images[item.ImageKey];
            if (image is not null)
            {
                var imageY = eventArgs.Bounds.Top + Math.Max(0, (eventArgs.Bounds.Height - image.Height) / 2);
                eventArgs.Graphics.DrawImage(image, eventArgs.Bounds.Left + LogicalToDeviceUnits(8), imageY, image.Width, image.Height);
                textBounds.X += image.Width + LogicalToDeviceUnits(8);
                textBounds.Width -= image.Width + LogicalToDeviceUnits(8);
            }
        }

        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        flags |= eventArgs.Header?.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
        TextRenderer.DrawText(eventArgs.Graphics, subItem.Text, Font, textBounds, ModernPalette.Text, flags);

        if (item.Focused && eventArgs.ColumnIndex == Columns.Count - 1)
        {
            ControlPaint.DrawFocusRectangle(eventArgs.Graphics, item.Bounds, ModernPalette.Text, backgroundColor);
        }
    }

    protected override void OnMouseMove(MouseEventArgs eventArgs)
    {
        var nextHotIndex = GetItemAt(eventArgs.X, eventArgs.Y)?.Index ?? -1;
        if (nextHotIndex != _hotItemIndex)
        {
            var previous = _hotItemIndex;
            _hotItemIndex = nextHotIndex;
            if (previous >= 0 && previous < Items.Count)
            {
                Invalidate(Items[previous].Bounds);
            }

            if (_hotItemIndex >= 0)
            {
                Invalidate(Items[_hotItemIndex].Bounds);
            }
        }

        base.OnMouseMove(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        var previous = _hotItemIndex;
        _hotItemIndex = -1;
        if (previous >= 0 && previous < Items.Count)
        {
            Invalidate(Items[previous].Bounds);
        }

        base.OnMouseLeave(eventArgs);
    }
}

internal sealed class ModernProgressBar : Control
{
    private int _value;

    public ModernProgressBar()
    {
        Height = 4;
        Width = 160;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    [DefaultValue(0)]
    public int Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, 100);
            Invalidate();
        }
    }

    [DefaultValue(false)]
    public bool IsIndeterminate { get; set; }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        using var track = new SolidBrush(ModernPalette.Border);
        using var fill = new SolidBrush(ModernPalette.Accent);
        eventArgs.Graphics.FillRectangle(track, ClientRectangle);
        var fillWidth = IsIndeterminate ? Width / 3 : Width * Value / 100;
        eventArgs.Graphics.FillRectangle(fill, 0, 0, fillWidth, Height);
    }
}
