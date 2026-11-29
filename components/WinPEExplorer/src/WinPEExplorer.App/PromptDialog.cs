namespace WinPEExplorer.App;

internal sealed class PromptDialog : DpiAwareForm
{
    private readonly TextBox _value = new();

    internal PromptDialog(string title, string prompt, string initialValue, bool selectFileNameOnly = false)
    {
        BackColor = ModernPalette.SurfaceSecondary;
        ClientSize = new Size(460, 180);
        MinimumSize = new Size(360, 180);
        Font = ModernPalette.CreateTextFont(9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = title;

        var label = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10),
            Text = prompt
        };

        _value.Dock = DockStyle.Fill;
        _value.BackColor = ModernPalette.Surface;
        _value.BorderStyle = BorderStyle.FixedSingle;
        _value.Font = ModernPalette.CreateTextFont(10f);
        _value.Margin = Padding.Empty;
        _value.Text = initialValue;
        _value.SelectAll();
        if (selectFileNameOnly)
        {
            _value.SelectionLength = Path.GetFileNameWithoutExtension(initialValue).Length;
        }

        var cancel = DialogLayout.CreateButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        cancel.FlatAppearance.BorderColor = ModernPalette.Border;

        var accept = DialogLayout.CreateButton("OK", primary: true);
        accept.DialogResult = DialogResult.OK;
        accept.FlatAppearance.BorderSize = 0;

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            RowCount = 4
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(label, 0, 0);
        root.Controls.Add(_value, 0, 1);
        root.Controls.Add(DialogLayout.CreateActions(cancel, accept), 0, 3);

        AcceptButton = accept;
        CancelButton = cancel;
        Controls.Add(root);
        CompleteLayout();
    }

    public static string? GetValue(
        IWin32Window owner, string title, string prompt, string initialValue = "", bool selectFileNameOnly = false)
    {
        using var dialog = new PromptDialog(title, prompt, initialValue, selectFileNameOnly);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._value.Text.Trim() : null;
    }
}
