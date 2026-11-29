using System.Globalization;

namespace WinPEExplorer.App;

/// <summary>The custom title bar (move, maximise) and the details pane.</summary>
internal sealed partial class ExplorerForm
{
    private void ToggleDetailsPane()
    {
        if (_contentLayout is null || _detailsPane is null)
        {
            return;
        }

        var show = !_detailsPane.Visible;
        _detailsPane.Visible = show;
        _contentLayout.ColumnStyles[3].Width = show ? LogicalToDeviceUnits(280) : 0;
        _detailsButton.Checked = show;
        UpdateDetailsPane();
    }

    private void UpdateDetailsPane()
    {
        if (_detailsTitle is null || _detailsBody is null)
        {
            return;
        }

        if (GetSelectedEntry() is not { } entry)
        {
            _detailsTitle.Text = "No item selected";
            _detailsBody.Text = "Select an item to see its details.";
            return;
        }

        _detailsTitle.Text = entry.Name;
        var modified = entry.LastWriteTime?.ToLocalTime().DateTime.ToString("g", CultureInfo.CurrentCulture) ?? "Unknown";
        var size = entry.Size is long value ? FormatSize(value) : "—";
        _detailsBody.Text = $"{GetTypeText(entry)}{Environment.NewLine}{Environment.NewLine}Date modified{Environment.NewLine}{modified}{Environment.NewLine}{Environment.NewLine}Size{Environment.NewLine}{size}{Environment.NewLine}{Environment.NewLine}{entry.FullPath}";
    }

    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
        }
        else
        {
            MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
            WindowState = FormWindowState.Maximized;
        }

        UpdateMaximizeGlyph();
    }

    private void UpdateMaximizeGlyph()
    {
        _maximizeButton.Glyph = WindowState == FormWindowState.Maximized ? FluentGlyph.Restore : FluentGlyph.Maximize;
        _maximizeButton.Invalidate();
    }

    private void TitleBarOnMouseDown(object? sender, MouseEventArgs eventArgs)
    {
        if (eventArgs.Button != MouseButtons.Left || WindowState != FormWindowState.Normal)
        {
            return;
        }

        _draggingTitle = true;
        _dragStart = Cursor.Position;
        _windowStart = Location;
    }

    private void TitleBarOnMouseMove(object? sender, MouseEventArgs eventArgs)
    {
        if (!_draggingTitle || eventArgs.Button != MouseButtons.Left)
        {
            return;
        }

        var cursor = Cursor.Position;
        Location = new Point(_windowStart.X + cursor.X - _dragStart.X, _windowStart.Y + cursor.Y - _dragStart.Y);
    }

    private void TitleBarOnMouseUp(object? sender, MouseEventArgs eventArgs)
    {
        _draggingTitle = false;
    }
}
