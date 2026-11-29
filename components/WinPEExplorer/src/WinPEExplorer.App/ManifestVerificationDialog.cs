using WinPEExplorer.Hashing;

namespace WinPEExplorer.App;

internal sealed class ManifestVerificationDialog : DpiAwareForm
{
    public ManifestVerificationDialog(string manifestPath, IReadOnlyList<ManifestVerificationResult> results)
    {
        BackColor = ModernPalette.Surface;
        ClientSize = new Size(900, 520);
        Font = ModernPalette.CreateTextFont(9.5f);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        MinimumSize = new Size(680, 380);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Verify hash manifest";

        var failures = results.Count(static result => result.Status != ManifestVerificationStatus.Matched);
        var summary = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = ModernPalette.CreateTextFont(11f, FontStyle.Bold),
            ForeColor = failures == 0 ? ModernPalette.ReadWrite : ModernPalette.ReadOnly,
            Text = failures == 0
                ? $"✓ All {results.Count:N0} files match"
                : $"✕ {failures:N0} of {results.Count:N0} files require attention",
            TextAlign = ContentAlignment.MiddleLeft
        };
        var source = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = ModernPalette.MutedText,
            Text = manifestPath,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var list = new ListView
        {
            BackColor = ModernPalette.Surface,
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill,
            FullRowSelect = true,
            GridLines = false,
            View = View.Details
        };
        list.Columns.Add("Status", 120);
        list.Columns.Add("File", 360);
        list.Columns.Add("Details", 380);
        list.Resize += (_, _) => ResizeColumns();
        DpiChanged += (_, _) => BeginInvoke(ResizeColumns);
        foreach (var result in results)
        {
            var item = new ListViewItem(result.Status.ToString());
            item.SubItems.Add(result.Path);
            item.SubItems.Add(result.Message);
            if (result.Status != ManifestVerificationStatus.Matched)
            {
                item.ForeColor = ModernPalette.ReadOnly;
            }

            list.Items.Add(item);
        }

        var close = DialogLayout.CreateButton("Close", primary: true);
        close.DialogResult = DialogResult.OK;
        close.FlatAppearance.BorderSize = 0;
        var actions = DialogLayout.CreateActions(close);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            RowCount = 4
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(summary, 0, 0);
        root.Controls.Add(source, 0, 1);
        root.Controls.Add(list, 0, 2);
        root.Controls.Add(actions, 0, 3);
        Controls.Add(root);
        AcceptButton = close;
        CancelButton = close;
        CompleteLayout();

        void ResizeColumns()
        {
            var available = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            list.Columns[0].Width = LogicalToDeviceUnits(120);
            list.Columns[1].Width = Math.Max(LogicalToDeviceUnits(200), (available - list.Columns[0].Width) / 2);
            list.Columns[2].Width = Math.Max(LogicalToDeviceUnits(240), available - list.Columns[0].Width - list.Columns[1].Width);
        }
    }
}
