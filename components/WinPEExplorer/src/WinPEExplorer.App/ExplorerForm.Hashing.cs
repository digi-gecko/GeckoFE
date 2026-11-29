using WinPEExplorer.Core;
using WinPEExplorer.FileSystem;
using WinPEExplorer.Hashing;

namespace WinPEExplorer.App;

/// <summary>Hash calculation, single-hash verification and manifest verification.</summary>
internal sealed partial class ExplorerForm
{
    private void ShowHashes()
    {
        var paths = GetSelectedEntries().Select(static entry => entry.FullPath).ToArray();
        if (paths.Length == 0)
        {
            return;
        }

        var basePath = _currentLocation?.FullPath ?? Path.GetDirectoryName(paths[0]) ?? Environment.CurrentDirectory;
        using var dialog = new HashResultsDialog(paths, basePath, _policy);
        dialog.ShowDialog(this);
    }

    private void VerifySelectedHash()
    {
        if (GetSelectedEntry() is not { IsDirectory: false } entry)
        {
            return;
        }

        var expected = PromptDialog.GetValue(
            this,
            "Verify hash",
            "Expected MD5, SHA-1, SHA-256, or SHA-512 value:");
        if (expected is null)
        {
            return;
        }

        try
        {
            _ = FileHashService.InferAlgorithm(expected);
        }
        catch (FormatException exception)
        {
            ShowError("Invalid hash", exception.Message);
            return;
        }

        var basePath = _currentLocation?.FullPath ?? Path.GetDirectoryName(entry.FullPath) ?? Environment.CurrentDirectory;
        using var dialog = new HashResultsDialog([entry.FullPath], basePath, _policy, expected);
        dialog.ShowDialog(this);
    }

    private async Task VerifyManifestAsync()
    {
        // Never take over a running copy or move: its cancellation belongs to it.
        if (!EnsureIdle())
        {
            return;
        }

        using var picker = new OpenFileDialog
        {
            CheckFileExists = true,
            Filter = "Hash manifests (*.json;*.csv)|*.json;*.csv|JSON files (*.json)|*.json|CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            Multiselect = false,
            Title = "Verify hash manifest"
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        _cancelButton.Enabled = true;
        _cancelButton.Visible = true;
        _progressBar.IsIndeterminate = true;
        _progressBar.Value = 0;
        _progressBar.Visible = true;
        UpdateCommandState();

        try
        {
            var manifest = await HashManifestSerializer.LoadAsync(picker.FileName, cancellation.Token).ConfigureAwait(true);
            if (manifest.Entries.Count == 0)
            {
                throw new InvalidDataException("The hash manifest contains no entries.");
            }

            using var rootPicker = new FolderBrowserDialog
            {
                Description = "Choose the root folder containing the files listed in the manifest",
                SelectedPath = Path.GetDirectoryName(picker.FileName) ?? Environment.CurrentDirectory,
                ShowNewFolderButton = false,
                UseDescriptionForTitle = true
            };
            if (rootPicker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            var basePath = rootPicker.SelectedPath;
            var progress = new Progress<HashProgress>(update =>
            {
                _statusText.Text = $"Verifying {Path.GetFileName(update.CurrentFile)}";
                _progressBar.IsIndeterminate = update.TotalBytes == 0;
                if (update.TotalBytes > 0)
                {
                    _progressBar.Value = (int)Math.Clamp(update.CompletedBytes * 100 / update.TotalBytes, 0, 100);
                }
            });
            var results = await new HashManifestVerifier(new FileHashService()).VerifyAsync(
                manifest,
                basePath,
                progress,
                cancellation.Token).ConfigureAwait(true);
            using var resultsDialog = new ManifestVerificationDialog(picker.FileName, results);
            resultsDialog.ShowDialog(this);
        }
        catch (OperationCanceledException)
        {
            _statusText.Text = "Manifest verification cancelled.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            ShowError("Cannot verify manifest", exception.Message);
        }
        finally
        {
            _operationCancellation = null;
            _progressBar.Visible = false;
            _cancelButton.Enabled = false;
            _cancelButton.Visible = false;
            UpdateCommandState();
        }
    }
}
