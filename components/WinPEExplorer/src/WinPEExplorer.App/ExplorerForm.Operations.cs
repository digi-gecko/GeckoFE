using WinPEExplorer.Core;
using WinPEExplorer.FileSystem;
using System.Runtime.InteropServices;
using WinPEExplorer.Hashing;

namespace WinPEExplorer.App;

/// <summary>File operations: create, rename, copy, move, paste and delete, gated by the drive-aware policy.</summary>
internal sealed partial class ExplorerForm
{
    private Task CreateFolderAsync() => CreateNewItemAsync(isDirectory: true);

    private Task CreateTextFileAsync() => CreateNewItemAsync(isDirectory: false);

    private async Task CreateNewItemAsync(bool isDirectory)
    {
        if (!EnsureCanWrite() || _currentLocation is not { } location)
        {
            return;
        }

        try
        {
            var title = isDirectory ? "New folder" : "New text document";
            var suggestedName = NewItemNaming.GetAvailableName(location, isDirectory);
            var name = PromptDialog.GetValue(
                this, title, isDirectory ? "Folder name:" : "File name:", suggestedName,
                selectFileNameOnly: !isDirectory);
            if (name is null)
            {
                return;
            }

            var destination = location.CombineChild(isDirectory ? name : NewItemNaming.EnsureTextExtension(name)).FullPath;
            var result = await RunOperationAsync(isDirectory
                ? FileOperationRequest.CreateDirectory(destination)
                : FileOperationRequest.CreateFile(destination)).ConfigureAwait(true);
            if (result.Outcome == FileOperationOutcome.Completed)
            {
                foreach (ListViewItem item in _fileList.Items)
                {
                    item.Selected = item.Tag is FileSystemEntry entry &&
                        entry.FullPath.Equals(destination, StringComparison.OrdinalIgnoreCase);
                    if (item.Selected)
                    {
                        item.Focused = true;
                        item.EnsureVisible();
                    }
                }

                _fileList.Focus();
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ShowError(isDirectory ? "Cannot create folder" : "Cannot create text document", exception.Message);
        }
    }

    private async Task RenameSelectedAsync()
    {
        if (GetSelectedEntry() is not { } entry || !EnsureCanWrite(entry.FullPath))
        {
            return;
        }

        var name = PromptDialog.GetValue(this, "Rename", "New name:", entry.Name);
        if (name is null || name.Equals(entry.Name, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var parent = Path.GetDirectoryName(entry.FullPath)
                ?? throw new ArgumentException("A drive root cannot be renamed here.");
            var destination = FileSystemLocation.Create(parent).CombineChild(name).FullPath;
            await RunOperationAsync(FileOperationRequest.Rename(entry.FullPath, destination)).ConfigureAwait(true);
        }
        catch (ArgumentException exception)
        {
            ShowError("Invalid name", exception.Message);
        }
    }

    private async Task CopyOrMoveSelectedAsync(bool move)
    {
        // A copy only needs a writable destination (checked when it runs); a move also changes its source.
        if (move ? !EnsureCanWrite() : !EnsureIdle())
        {
            return;
        }

        var entries = GetSelectedEntries();
        if (entries.Length == 0)
        {
            return;
        }

        using var picker = new FolderBrowserDialog
        {
            Description = move ? "Choose the destination folder" : "Choose where to copy the selected items",
            ShowNewFolderButton = true,
            UseDescriptionForTitle = true
        };

        if (picker.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        await TransferEntriesAsync(entries, picker.SelectedPath, move).ConfigureAwait(true);
    }

    private void StageSelected(bool move)
    {
        var entries = GetSelectedEntries();
        if (entries.Length == 0 || !OperationIdle || move && !EnsureCanWrite())
        {
            return;
        }

        _stagedEntries = entries;
        _stagedMove = move;
        _statusText.Text = entries.Length == 1
            ? $"{(move ? "Cut" : "Copied")} '{entries[0].Name}'"
            : $"{(move ? "Cut" : "Copied")} {entries.Length:N0} items";
        UpdateCommandState();
    }

    private async Task PasteStagedAsync()
    {
        if (_stagedEntries.Length == 0 || !EnsureCanWrite() || _currentLocation is null)
        {
            return;
        }

        await TransferEntriesAsync(_stagedEntries, _currentLocation.FullPath, _stagedMove).ConfigureAwait(true);

        UpdateCommandState();
    }

    private async Task TransferEntriesAsync(FileSystemEntry[] entries, string destinationFolder, bool move)
    {
        _transferInProgress = true;
        UpdateCommandState();
        try
        {
            foreach (var entry in entries)
            {
                var destination = Path.Combine(destinationFolder, entry.Name);
                var resolution = GetConflictResolution(destination);
                if (resolution is null)
                {
                    break;
                }

                var request = move
                    ? FileOperationRequest.Move(entry.FullPath, destination, resolution.Value, _verifyMenuItem.Checked)
                    : FileOperationRequest.Copy(entry.FullPath, destination, resolution.Value, _verifyMenuItem.Checked);
                var result = await RunOperationAsync(request).ConfigureAwait(true);
                if (move && result.Outcome == FileOperationOutcome.Completed)
                {
                    _stagedEntries = _stagedEntries.Where(staged =>
                        !staged.FullPath.Equals(entry.FullPath, StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                if (!result.IsSuccess)
                {
                    break;
                }
            }
        }
        finally
        {
            _transferInProgress = false;
            UpdateCommandState();
        }
    }

    private void CopySelectedPath()
    {
        var entries = GetSelectedEntries();
        if (entries.Length == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, entries.Select(static entry => entry.FullPath)));
            _statusText.Text = entries.Length == 1 ? "Path copied to clipboard" : $"{entries.Length:N0} paths copied to clipboard";
        }
        catch (ExternalException exception)
        {
            ShowError("Cannot access clipboard", exception.Message);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        var entries = GetSelectedEntries();
        if (entries.Length == 0 || !EnsureCanWrite(entries[0].FullPath))
        {
            return;
        }

        const int listed = 8;
        var names = string.Join("\n", entries.Take(listed).Select(static e => "  " + e.Name)) +
            (entries.Length > listed ? $"\n  ...and {entries.Length - listed:N0} more" : string.Empty);
        var confirmation = MessageBox.Show(
            this,
            entries.Length == 1
                ? $"Permanently delete '{entries[0].Name}'?\n\nThis does not use the Recycle Bin."
                : $"Permanently delete these {entries.Length:N0} items?\n\n{names}\n\nThis does not use the Recycle Bin.",
            "Confirm permanent delete",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        // One at a time, stopping at the first failure or cancellation (each is reported by RunOperationAsync).
        foreach (var entry in entries)
        {
            var result = await RunOperationAsync(FileOperationRequest.Delete(entry.FullPath)).ConfigureAwait(true);
            if (!result.IsSuccess)
            {
                return;
            }
        }
    }

    private async Task<FileOperationResult> RunOperationAsync(FileOperationRequest request)
    {
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        _cancelButton.Enabled = true;
        _cancelButton.Visible = true;
        _progressBar.Value = 0;
        _progressBar.IsIndeterminate = false;
        _progressBar.Visible = true;
        UpdateCommandState();

        var progress = new Progress<FileOperationProgress>(update =>
        {
            _statusText.Text = $"{update.Kind}: {Path.GetFileName(update.CurrentPath)}";
            if (update.TotalBytes is > 0)
            {
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = (int)Math.Clamp(update.CompletedBytes * 100 / update.TotalBytes.Value, 0, 100);
            }
            else
            {
                _progressBar.IsIndeterminate = true;
                _progressBar.Invalidate();
            }
        });

        var result = await _operations.ExecuteAsync(request, progress, cancellation.Token).ConfigureAwait(true);
        _operationCancellation = null;
        _progressBar.Visible = false;
        _cancelButton.Enabled = false;
        _cancelButton.Visible = false;
        UpdateCommandState();

        if (!result.IsSuccess)
        {
            var details = result.ResidualPaths.Count == 0
                ? result.Message
                : $"{result.Message}\n\nResidual paths:\n{string.Join(Environment.NewLine, result.ResidualPaths.Take(8))}";
            ShowError($"{request.Kind}: {result.Outcome}", details);
        }

        await RefreshCurrentAsync().ConfigureAwait(true);
        return result;
    }

    private FileConflictResolution? GetConflictResolution(string destination)
    {
        if (!File.Exists(destination) && !Directory.Exists(destination))
        {
            return FileConflictResolution.Fail;
        }

        var answer = MessageBox.Show(
            this,
            $"'{destination}' already exists.\n\nYes: replace it (files only)\nNo: skip this operation\nCancel: stop",
            "Destination conflict",
            MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button3);
        return answer switch
        {
            DialogResult.Yes => FileConflictResolution.Replace,
            DialogResult.No => FileConflictResolution.Skip,
            _ => null
        };
    }

    private bool OperationIdle => !_transferInProgress && _operationCancellation is null;

    /// <summary>The open folder accepts writes: nothing is running and its volume is not read-only evidence.</summary>
    private bool CanWriteHere => OperationIdle && _currentLocation is not null && _policy.CanWrite(_currentLocation.FullPath);

    private bool EnsureIdle()
    {
        if (OperationIdle)
        {
            return true;
        }

        ShowError("Operation in progress", "Wait for the current file operation to finish or cancel it before starting another.");
        return false;
    }

    /// <summary>Explains why a write cannot start; <paramref name="path"/> defaults to the open folder.</summary>
    private bool EnsureCanWrite(string? path = null)
    {
        if (!EnsureIdle())
        {
            return false;
        }

        if (_currentLocation is null)
        {
            ShowError("Choose a folder", "Open a mounted drive or folder before using file operations.");
            return false;
        }

        var target = path ?? _currentLocation.FullPath;
        if (_policy.CanWrite(target))
        {
            return true;
        }

        ShowError("Read-only evidence volume", $"'{target}' is on a read-only evidence volume, so it cannot be changed. Copy items to a writable volume instead.");
        return false;
    }
}
