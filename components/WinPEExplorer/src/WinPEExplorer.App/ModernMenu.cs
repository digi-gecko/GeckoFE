using System.Drawing.Drawing2D;

namespace WinPEExplorer.App;

internal class ModernMenu : ContextMenuStrip
{
    public ModernMenu()
    {
        BackColor = ModernPalette.SurfaceSecondary;
        ForeColor = ModernPalette.Text;
        Font = ModernPalette.CreateTextFont(10f);
        Renderer = new ModernMenuRenderer();
        ShowImageMargin = true;
        DropShadowEnabled = true;
    }

    protected override void OnOpening(System.ComponentModel.CancelEventArgs eventArgs)
    {
        var inset = LogicalToDeviceUnits(5);
        Padding = new Padding(inset);
        ImageScalingSize = new Size(LogicalToDeviceUnits(20), LogicalToDeviceUnits(20));
        // Let the dropdown and its rows use the same content-driven width.
        // A minimum width on the popup alone leaves a non-selectable blank strip,
        // because ToolStripDropDownMenu still sizes its rows from their content.
        foreach (ToolStripItem item in Items)
        {
            item.Padding = new Padding(
                0, LogicalToDeviceUnits(7),
                0, LogicalToDeviceUnits(7));
        }

        base.OnOpening(eventArgs);
    }

    private sealed class ModernMenuRenderer : ToolStripProfessionalRenderer
    {
        public ModernMenuRenderer()
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs eventArgs)
        {
            eventArgs.Graphics.Clear(ModernPalette.SurfaceSecondary);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs eventArgs)
        {
            // Fluent menus use one continuous surface behind icons and text.
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs eventArgs)
        {
            using var border = new Pen(ModernPalette.Border);
            var bounds = eventArgs.ToolStrip.ClientRectangle;
            bounds.Width--;
            bounds.Height--;
            eventArgs.Graphics.DrawRectangle(border, bounds);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs eventArgs)
        {
            if (!eventArgs.Item.Enabled || !eventArgs.Item.Selected && !eventArgs.Item.Pressed)
            {
                return;
            }

            var dpi = eventArgs.ToolStrip?.DeviceDpi ?? 96;
            var inset = Math.Max(2, dpi * 3 / 96);
            var bounds = new Rectangle(inset, 1, eventArgs.Item.Width - inset * 2, eventArgs.Item.Height - 2);
            var diameter = Math.Min(bounds.Height, Math.Max(4, dpi * 8 / 96));
            if (bounds.Width <= diameter || bounds.Height <= diameter)
            {
                return;
            }

            using var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            using var brush = new SolidBrush(ModernPalette.Hover);
            eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            eventArgs.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs eventArgs)
        {
            eventArgs.TextColor = eventArgs.Item.Enabled ? ModernPalette.Text : ModernPalette.DisabledText;
            base.OnRenderItemText(eventArgs);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs eventArgs)
        {
            eventArgs.ArrowColor = eventArgs.Item?.Enabled != false ? ModernPalette.MutedText : ModernPalette.DisabledText;
            base.OnRenderArrow(eventArgs);
        }
    }
}

internal sealed class NewItemMenu : ModernMenu
{
    private readonly Image _folderIcon = ShellIconLoader.LoadPath("__winpeexplorer_folder__", isDirectory: true);
    private readonly Image _textIcon = ShellIconLoader.LoadFileType(".txt");
    private bool _iconsDisposed;

    public NewItemMenu(Func<Task> createFolder, Func<Task> createTextDocument)
    {
        AccessibleName = "New";
        var folder = new ToolStripMenuItem("Folder", _folderIcon)
        {
            AccessibleName = "New folder",
            ShortcutKeyDisplayString = "Ctrl+Shift+N"
        };
        var text = new ToolStripMenuItem("Text Document", _textIcon)
        {
            AccessibleName = "New text document"
        };
        folder.Click += (_, _) => UiTask.Run(null, () => createFolder());
        text.Click += (_, _) => UiTask.Run(null, () => createTextDocument());
        Items.AddRange([folder, text]);
    }

    public void SetCanCreate(bool canCreate)
    {
        foreach (ToolStripItem item in Items)
        {
            item.Enabled = canCreate;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && !_iconsDisposed)
        {
            _iconsDisposed = true;
            _folderIcon.Dispose();
            _textIcon.Dispose();
        }
    }
}
