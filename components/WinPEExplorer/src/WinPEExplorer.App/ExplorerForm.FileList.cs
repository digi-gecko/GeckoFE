using WinPEExplorer.Core;
using WinPEExplorer.FileSystem;
using WinPEExplorer.Hashing;
using System.Diagnostics;
using System.Globalization;

namespace WinPEExplorer.App;

/// <summary>The file list: entries, icons, filtering, sorting, selection, opening and command state.</summary>
internal sealed partial class ExplorerForm
{
    private void AddEntry(FileSystemEntry entry)
    {
        var item = new ListViewItem(GetDisplayName(entry))
        {
            Tag = entry,
            ImageKey = GetImageKey(entry)
        };
        item.SubItems.Add(entry.LastWriteTime?.ToLocalTime().DateTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? string.Empty);
        item.SubItems.Add(GetTypeText(entry));
        item.SubItems.Add(entry.Size is long size ? FormatSize(size) : string.Empty);
        item.ToolTipText = entry.MetadataError ?? entry.FullPath;
        _fileList.Items.Add(item);
    }

    private async Task LoadIconsAsync(
        IReadOnlyCollection<FileSystemEntry> entries,
        long generation,
        CancellationToken cancellationToken)
    {
        var missing = entries
            .GroupBy(ShellIconLoader.GetKey, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .Where(entry => !_smallImages.Images.ContainsKey(ShellIconLoader.GetKey(entry)))
            .ToArray();

        foreach (var entry in missing)
        {
            var bitmap = await ShellIconLoader.LoadAsync(entry, cancellationToken).ConfigureAwait(true);
            if (generation != _navigationGeneration)
            {
                bitmap.Dispose();
                return;
            }

            var key = ShellIconLoader.GetKey(entry);
            if (!_smallImages.Images.ContainsKey(key))
            {
                _imageSources.Add(bitmap);
                _fileIconSources[key] = bitmap;
                _smallImages.Images.Add(key, bitmap);
            }
            else
            {
                bitmap.Dispose();
            }
        }

        if (generation == _navigationGeneration)
        {
            foreach (ListViewItem item in _fileList.Items)
            {
                if (item.Tag is FileSystemEntry entry)
                {
                    item.ImageKey = GetImageKey(entry);
                }
            }
        }
    }

    private void ApplySearchFilter()
    {
        var query = _searchBox.Editor.Text.Trim();
        _fileList.BeginUpdate();
        _fileList.Items.Clear();
        foreach (var entry in _allEntries)
        {
            if (MatchesQuery(entry, query))
            {
                AddEntry(entry);
            }
        }

        ApplySort();
        _fileList.EndUpdate();
        UpdateItemCount();
    }

    private void UpdateItemCount()
    {
        var visible = _fileList.Items.Count;
        _statusText.Text = _searchBox.Editor.TextLength == 0
            ? $"{visible:N0} item{(visible == 1 ? string.Empty : "s")}"
            : $"{visible:N0} of {_allEntries.Count:N0} items";
    }

    private async Task OpenSelectedAsync()
    {
        if (GetSelectedEntry() is not { } entry)
        {
            return;
        }

        if (entry.IsDirectory)
        {
            await NavigateAsync(entry.FullPath, recordHistory: true).ConfigureAwait(true);
            return;
        }

        var action = _policy.Open(entry.FullPath, out var reason);
        if (action == OpenAction.Blocked)
        {
            MessageBox.Show(this, reason, "Open blocked", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            using var process = Process.Start(CreateOpenStartInfo(entry.FullPath, action));
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowError("Cannot open file", exception.Message);
        }
    }

    private void ShowSelectedProperties()
    {
        if (GetSelectedEntry() is not { } entry)
        {
            return;
        }

        try
        {
            FileSystemInfo info = entry.IsDirectory ? new DirectoryInfo(entry.FullPath) : new FileInfo(entry.FullPath);
            info.Refresh();
            var size = info is FileInfo file ? FormatSize(file.Length) : "—";
            var location = Path.GetDirectoryName(entry.FullPath) ?? entry.FullPath;
            var details = string.Join(Environment.NewLine,
            [
                $"Type: {GetTypeText(entry)}",
                $"Location: {location}",
                $"Size: {size}",
                string.Empty,
                $"Created: {info.CreationTime.ToString("F", CultureInfo.CurrentCulture)}",
                $"Modified: {info.LastWriteTime.ToString("F", CultureInfo.CurrentCulture)}",
                $"Accessed: {info.LastAccessTime.ToString("F", CultureInfo.CurrentCulture)}",
                string.Empty,
                $"Attributes: {info.Attributes}"
            ]);
            MessageBox.Show(this, details, $"{entry.Name} Properties", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowError("Cannot read properties", exception.Message);
        }
    }

    private void UpdateContextMenuState()
    {
        var entries = GetSelectedEntries();
        var hasSelection = entries.Length > 0;
        var hasSingleSelection = entries.Length == 1;
        var writable = CanWriteHere;
        _contextOpen.Enabled = hasSingleSelection && (entries[0].IsDirectory || _policy.Open(entries[0].FullPath, out _) != OpenAction.Blocked);
        _contextHash.Enabled = hasSelection;
        _contextHash.Text = entries.Length > 1 ? $"Calculate hashes ({entries.Length:N0} items)..." : "Calculate hashes...";
        _contextVerifyHash.Enabled = hasSingleSelection && !entries[0].IsDirectory;
        _contextCut.Enabled = writable && hasSelection;
        _contextCopy.Enabled = hasSelection && OperationIdle;
        _contextPaste.Enabled = writable && _stagedEntries.Length > 0;
        _contextCopyPath.Enabled = hasSelection;
        _contextCopyTo.Enabled = hasSelection && OperationIdle;
        _contextMoveTo.Enabled = writable && hasSelection;
        _contextRename.Enabled = writable && hasSingleSelection;
        _contextDelete.Enabled = writable && hasSelection && OperationIdle;
        _contextNew.Enabled = writable && _currentLocation is not null;
        _contextNewMenu.SetCanCreate(_contextNew.Enabled);
        _contextProperties.Enabled = hasSingleSelection;
    }

    private void FileListOnColumnClick(object? sender, ColumnClickEventArgs eventArgs)
    {
        if (_sortColumn == eventArgs.Column)
        {
            _sortOrder = _sortOrder == SortOrder.Ascending ? SortOrder.Descending : SortOrder.Ascending;
        }
        else
        {
            _sortColumn = eventArgs.Column;
            _sortOrder = SortOrder.Ascending;
        }

        ApplySort();
    }

    private void FileListOnMouseDown(object? sender, MouseEventArgs eventArgs)
    {
        if (eventArgs.Button != MouseButtons.Right)
        {
            return;
        }

        var item = _fileList.GetItemAt(eventArgs.X, eventArgs.Y);
        if (item is null)
        {
            _fileList.SelectedIndices.Clear();
            return;
        }

        if (!item.Selected)
        {
            _fileList.SelectedIndices.Clear();
            item.Selected = true;
        }

        item.Focused = true;
    }

    private void ApplySort()
    {
        string[] columnNames = ["Name", "Date modified", "Type", "Size"];
        for (var index = 0; index < _fileList.Columns.Count && index < columnNames.Length; index++)
        {
            _fileList.Columns[index].Text = index == _sortColumn
                ? $"{columnNames[index]} {(_sortOrder == SortOrder.Ascending ? "\u2191" : "\u2193")}"
                : columnNames[index];
        }

        _fileList.ListViewItemSorter = new FileListComparer(_sortColumn, _sortOrder);
        _fileList.Sort();
    }

    private void SetSort(int column)
    {
        _sortColumn = column;
        _sortOrder = SortOrder.Ascending;
        ApplySort();
    }

    private void SetSortDirection(SortOrder direction)
    {
        _sortOrder = direction;
        ApplySort();
    }

    private FileSystemEntry? GetSelectedEntry() => _fileList.SelectedItems.Count == 1
        ? _fileList.SelectedItems[0].Tag as FileSystemEntry
        : null;

    private FileSystemEntry[] GetSelectedEntries() => _fileList.SelectedItems
        .Cast<ListViewItem>()
        .Select(static item => item.Tag)
        .OfType<FileSystemEntry>()
        .ToArray();

    /// <summary>No copy, move or verification is running.</summary>
    private void UpdateCommandState()
    {
        _backButton.Enabled = _history.CanGoBack;
        _forwardButton.Enabled = _history.CanGoForward;
        _upButton.Enabled = _currentLocation is not null;
        var hasSelection = _fileList.SelectedItems.Count > 0;
        var hasSingleSelection = _fileList.SelectedItems.Count == 1;
        var readOnlyVolume = _currentLocation is not null && !_policy.CanWrite(_currentLocation.FullPath);
        var writable = CanWriteHere;
        _modeText.Text = readOnlyVolume ? "READ-ONLY VOLUME" : string.Empty;
        _modeText.Visible = readOnlyVolume;
        _toolTip.SetToolTip(_modeText, "This volume is mounted read-only. Files can be viewed, hashed and copied to a writable volume, but not changed.");
        _newFolderButton.Enabled = writable;
        _renameButton.Enabled = writable && hasSingleSelection;
        _cutButton.Enabled = writable && hasSelection;
        _copyButton.Enabled = hasSelection && OperationIdle;
        _pasteButton.Enabled = writable && _stagedEntries.Length > 0;
        _shareButton.Enabled = hasSelection;
        _deleteButton.Enabled = writable && hasSelection && OperationIdle;
    }

    private void SetView(View view)
    {
        _fileList.View = view;
        ResizeNameColumn();
    }

    private static string FormatSize(long size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)size;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{size:N0} B" : $"{value:N1} {units[unit]}";
    }

    private string GetTypeText(FileSystemEntry entry) => _driveTypeTexts.TryGetValue(entry.FullPath, out var driveType)
        ? driveType
        : GetFileTypeText(entry);

    private static string GetFileTypeText(FileSystemEntry entry) => entry.IsDirectory
        ? "File folder"
        : Path.GetExtension(entry.Name).ToLowerInvariant() switch
        {
            ".log" or ".txt" => "Text Document",
            ".jpg" or ".jpeg" => "JPEG image",
            ".png" => "PNG image",
            ".json" => "JSON File",
            ".xml" => "XML Document",
            "" => "File",
            var extension => $"{extension.TrimStart('.').ToUpperInvariant()} File"
        };

    private static string GetDisplayName(FileSystemEntry entry)
    {
        if (entry.IsDirectory)
        {
            return entry.Name;
        }

        var extension = Path.GetExtension(entry.Name);
        return KnownExtensionsToHide.Contains(extension) ? Path.GetFileNameWithoutExtension(entry.Name) : entry.Name;
    }
}
