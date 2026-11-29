using System.Runtime.InteropServices;
using System.Text;
using WinPEExplorer.Core;
using WinPEExplorer.Hashing;

namespace WinPEExplorer.App;

internal sealed class HashResultsDialog : DpiAwareForm
{
    private static readonly HashAlgorithmKind[] AllAlgorithms =
    [
        HashAlgorithmKind.Md5,
        HashAlgorithmKind.Sha1,
        HashAlgorithmKind.Sha256,
        HashAlgorithmKind.Sha512
    ];

    private readonly IReadOnlyList<string> _paths;
    private readonly string _basePath;
    private readonly string? _expectedHash;
    private readonly ForensicAccessPolicy _policy;
    private readonly FileHashService _hashService = new();
    private readonly CancellationTokenSource _cancellation = new();
    /// <summary>Each file's name and path, then its hashes stacked beneath; selectable, and fine for thousands of files.</summary>
    private readonly TextBox _resultsView = new();
    private readonly Label _status = new();
    private readonly Label _verification = new();
    private readonly ProgressBar _progress = new();
    private readonly Button _copyButton = DialogLayout.CreateButton("Copy");
    private readonly Button _exportButton = DialogLayout.CreateButton("Export manifest...");
    private readonly Button _cancelButton = DialogLayout.CreateButton("Cancel");
    private readonly Button _closeButton = DialogLayout.CreateButton("Close", primary: true);
    private IReadOnlyList<FileHashResult> _results = [];
    private bool _completed;

    public HashResultsDialog(
        IReadOnlyList<string> paths,
        string basePath,
        ForensicAccessPolicy policy,
        string? expectedHash = null)
    {
        _paths = paths;
        _basePath = basePath;
        _policy = policy;
        _expectedHash = expectedHash;

        BackColor = ModernPalette.Surface;
        ClientSize = new Size(1120, 620);
        Font = ModernPalette.CreateTextFont(9.5f);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        MinimumSize = new Size(760, 430);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = expectedHash is null ? "Calculate hashes" : "Verify hash";

        ConfigureResultsView();
        ConfigureLayout();
        Shown += HashResultsDialogOnShown;
        FormClosing += HashResultsDialogOnFormClosing;
        CompleteLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cancellation.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ConfigureResultsView()
    {
        _resultsView.BackColor = ModernPalette.Surface;
        _resultsView.BorderStyle = BorderStyle.FixedSingle;
        _resultsView.Dock = DockStyle.Fill;
        // Fixed width, so the hashes line up; WinPE ships Consolas.
        _resultsView.Font = new Font("Consolas", 10f);
        _resultsView.ForeColor = ModernPalette.Text;
        _resultsView.HideSelection = false;
        _resultsView.MaxLength = 0;
        _resultsView.Multiline = true;
        _resultsView.ReadOnly = true;
        _resultsView.ScrollBars = ScrollBars.Both;
        _resultsView.WordWrap = false;
    }

    /// <summary>
    /// The results as text: for each file its name and full path, then MD5, SHA-1, SHA-256 and SHA-512
    /// on their own lines, with a blank line between files. Used on screen and by Copy.
    /// </summary>
    internal static string FormatResults(IEnumerable<FileHashResult> results)
    {
        var text = new StringBuilder();
        foreach (var result in results)
        {
            if (text.Length > 0)
            {
                text.Append("\r\n");
            }

            text.Append("File     ").Append(Path.GetFileName(result.FilePath)).Append("\r\n");
            text.Append("Path     ").Append(result.FilePath).Append("\r\n");
            foreach (var algorithm in AllAlgorithms)
            {
                text.Append(algorithm.GetDisplayName().PadRight(9)).Append(result.GetHash(algorithm)).Append("\r\n");
            }
        }

        return text.ToString().TrimEnd();
    }

    private void ConfigureLayout()
    {
        var description = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = ModernPalette.CreateTextFont(9.5f),
            ForeColor = ModernPalette.MutedText,
            Text = "MD5 and SHA-1 are included for forensic interoperability. Prefer SHA-256 or SHA-512 for integrity verification.",
            TextAlign = ContentAlignment.MiddleLeft
        };
        _status.AutoSize = true;
        _status.Dock = DockStyle.Fill;
        _status.ForeColor = ModernPalette.Text;
        _status.Text = "Preparing selected files...";
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _verification.AutoSize = true;
        _verification.Dock = DockStyle.Fill;
        _verification.Font = ModernPalette.CreateTextFont(9.5f, FontStyle.Bold);
        _verification.TextAlign = ContentAlignment.MiddleLeft;
        _progress.Dock = DockStyle.Fill;
        _progress.Height = 8;
        _progress.Margin = new Padding(0, 6, 0, 8);
        _progress.MarqueeAnimationSpeed = 25;
        _progress.Style = ProgressBarStyle.Marquee;

        _copyButton.Enabled = false;
        _copyButton.FlatAppearance.BorderColor = ModernPalette.Border;
        _copyButton.Click += CopyButtonOnClick;
        _exportButton.Enabled = false;
        _exportButton.FlatAppearance.BorderColor = ModernPalette.Border;
        _exportButton.Click += ExportButtonOnClick;
        _cancelButton.FlatAppearance.BorderColor = ModernPalette.Border;
        _cancelButton.Click += (_, _) => _cancellation.Cancel();
        _closeButton.Enabled = false;
        _closeButton.FlatAppearance.BorderSize = 0;
        _closeButton.Click += (_, _) => Close();

        var actions = DialogLayout.CreateActions(_closeButton, _cancelButton, _exportButton, _copyButton);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            RowCount = 6
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(description, 0, 0);
        root.Controls.Add(_status, 0, 1);
        root.Controls.Add(_progress, 0, 2);
        root.Controls.Add(_resultsView, 0, 3);
        root.Controls.Add(_verification, 0, 4);
        root.Controls.Add(actions, 0, 5);
        Controls.Add(root);
    }

    private async void HashResultsDialogOnShown(object? sender, EventArgs eventArgs)
    {
        var progress = new Progress<HashProgress>(update =>
        {
            var name = Path.GetFileName(update.CurrentFile);
            _status.Text = $"Hashing {name} — {update.CompletedFiles:N0} of {update.TotalFiles:N0} files";
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = update.TotalBytes == 0
                ? 0
                : (int)Math.Clamp(update.CompletedBytes * 100 / update.TotalBytes, 0, 100);
        });

        try
        {
            var skipped = new List<string>();
            _results = await _hashService.ComputeAsync(_paths, AllAlgorithms, progress, skipped, _cancellation.Token).ConfigureAwait(true);
            PopulateResults();
            _status.Text = $"Completed {_results.Count:N0} file{(_results.Count == 1 ? string.Empty : "s")}." +
                (skipped.Count == 0 ? string.Empty : $" {skipped.Count:N0} unreadable folder{(skipped.Count == 1 ? " was" : "s were")} skipped: {string.Join("; ", skipped.Take(3))}");
            VerifyExpectedHash();
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Hash calculation cancelled.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _status.Text = "Hash calculation failed.";
            MessageBox.Show(this, exception.Message, "Unable to calculate hashes", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _completed = true;
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = _results.Count == 0 ? 0 : 100;
            _cancelButton.Enabled = false;
            _copyButton.Enabled = _results.Count > 0;
            _exportButton.Enabled = _results.Count > 0;
            _closeButton.Enabled = true;
        }
    }

    private void PopulateResults()
    {
        _resultsView.Text = FormatResults(_results);
        _resultsView.Select(0, 0);
    }

    private void VerifyExpectedHash()
    {
        if (_expectedHash is null || _results.Count != 1)
        {
            return;
        }

        try
        {
            var expected = FileHashService.NormalizeHash(_expectedHash);
            var algorithm = FileHashService.InferAlgorithm(expected);
            var actual = _results[0].GetHash(algorithm);
            var matches = string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
            _verification.ForeColor = matches ? ModernPalette.ReadWrite : ModernPalette.ReadOnly;
            _verification.Text = matches
                ? $"✓ MATCH — {algorithm.GetDisplayName()}"
                : $"✕ MISMATCH — {algorithm.GetDisplayName()} expected {expected}, calculated {actual}";
        }
        catch (FormatException exception)
        {
            _verification.ForeColor = ModernPalette.ReadOnly;
            _verification.Text = exception.Message;
        }
    }

    private void CopyButtonOnClick(object? sender, EventArgs eventArgs)
    {
        // Copies the selected text, or every result when nothing is selected.
        var text = _resultsView.SelectionLength > 0 ? _resultsView.SelectedText : FormatResults(_results);
        try
        {
            Clipboard.SetText(text);
            _status.Text = "Hash values copied to the clipboard.";
        }
        catch (ExternalException exception)
        {
            MessageBox.Show(this, exception.Message, "Cannot access clipboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void ExportButtonOnClick(object? sender, EventArgs eventArgs)
    {
        using var picker = new SaveFileDialog
        {
            AddExtension = true,
            DefaultExt = "json",
            FileName = "WinPEExplorer-hashes.json",
            Filter = "JSON hash manifest (*.json)|*.json|CSV hash manifest (*.csv)|*.csv",
            // Evidence volumes are read-only; start where the manifest can actually be written.
            InitialDirectory = Directory.Exists(_basePath) && _policy.CanWrite(_basePath) ? _basePath : Path.GetTempPath(),
            OverwritePrompt = true,
            Title = "Export hash manifest"
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _exportButton.Enabled = false;
            _policy.DemandWrite(OperationIntent.Export, picker.FileName);
            var manifest = HashManifestSerializer.Create(_results, _basePath);
            await HashManifestSerializer.SaveAsync(manifest, picker.FileName).ConfigureAwait(true);
            _status.Text = $"Manifest saved to {picker.FileName}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or WriteOperationBlockedException)
        {
            MessageBox.Show(this, exception.Message, "Cannot export manifest", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _exportButton.Enabled = _results.Count > 0;
        }
    }

    private void HashResultsDialogOnFormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        if (_completed)
        {
            return;
        }

        _cancellation.Cancel();
        eventArgs.Cancel = true;
        _status.Text = "Cancelling...";
    }
}
