namespace WinPEExplorer.App;

/// <summary>All form and layout dimensions are authored in logical pixels at 96 DPI.</summary>
internal class DpiAwareForm : Form
{
    private Size _logicalMinimumSize;
    private Size _logicalClientSize;

    protected DpiAwareForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ModernPalette.CreateTextFont(9.5f);
    }

    protected void CompleteLayout()
    {
        _logicalMinimumSize = MinimumSize;
        _logicalClientSize = ClientSize;
        ResumeLayout(performLayout: true);
    }

    protected override void OnLoad(EventArgs eventArgs)
    {
        base.OnLoad(eventArgs);
        // A ClientSize set in the constructor is not always scaled with the form (seen at 175%
        // in Windows PE). Scale it here unless WinForms already did, then re-centre.
        if (DeviceDpi != 96 && _logicalClientSize != Size.Empty && ClientSize == _logicalClientSize)
        {
            ClientSize = new Size(LogicalToDeviceUnits(_logicalClientSize.Width), LogicalToDeviceUnits(_logicalClientSize.Height));
            if (StartPosition == FormStartPosition.CenterParent && Owner is not null)
            {
                CenterToParent();
            }
            else if (StartPosition is FormStartPosition.CenterParent or FormStartPosition.CenterScreen)
            {
                CenterToScreen();
            }
        }

        FitToWorkingArea();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs eventArgs)
    {
        base.OnDpiChanged(eventArgs);
        // WM_DPICHANGED applies the suggested bounds after raising this event.
        // Recheck once WinForms finishes scaling for the destination monitor.
        if (IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed)
                {
                    FitToWorkingArea();
                    PerformLayout();
                    Invalidate(invalidateChildren: true);
                }
            });
        }
    }

    private void FitToWorkingArea()
    {
        var workingArea = Screen.FromControl(this).WorkingArea;
        // A large minimum must not strand buttons outside a smaller monitor.
        MinimumSize = new Size(
            Math.Min(LogicalToDeviceUnits(_logicalMinimumSize.Width), workingArea.Width),
            Math.Min(LogicalToDeviceUnits(_logicalMinimumSize.Height), workingArea.Height));
        MaximizedBounds = workingArea;
        if (WindowState != FormWindowState.Normal)
        {
            return;
        }

        var width = Math.Min(Width, workingArea.Width);
        var height = Math.Min(Height, workingArea.Height);
        Bounds = new Rectangle(
            Math.Clamp(Left, workingArea.Left, workingArea.Right - width),
            Math.Clamp(Top, workingArea.Top, workingArea.Bottom - height),
            width,
            height);
    }
}

internal static class DialogLayout
{
    public static Button CreateButton(string text, bool primary = false) => new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        BackColor = primary ? ModernPalette.Accent : ModernPalette.Surface,
        FlatStyle = FlatStyle.Flat,
        ForeColor = primary ? Color.White : ModernPalette.Text,
        Margin = new Padding(8, 0, 0, 0),
        MinimumSize = new Size(92, 36),
        Padding = new Padding(14, 6, 14, 6),
        Text = text,
        UseVisualStyleBackColor = false
    };

    public static FlowLayoutPanel CreateActions(params Button[] buttons)
    {
        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, 12, 0, 0),
            WrapContents = true
        };
        actions.Controls.AddRange(buttons);
        return actions;
    }
}
