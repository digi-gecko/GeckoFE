using System.Diagnostics;
using FileSystemName = System.IO.Enumeration.FileSystemName;
using WinPEExplorer.Core;
using WinPEExplorer.FileSystem;

namespace WinPEExplorer.App;

internal sealed partial class ExplorerForm
{
    internal const string ThisPcLocation = "This PC";

    private const string ThisPcImageKey = "thispc";
    private readonly FlowLayoutPanel _tabStrip = new()
    {
        Dock = DockStyle.Fill,
        WrapContents = false,
        AutoScroll = true,
        Margin = Padding.Empty,
        BackColor = ModernPalette.TitleBar,
        Padding = new Padding(0, 4, 0, 0)
    };
    private readonly ModernCommandButton _newTabButton = new(FluentGlyph.Add, "New tab", iconOnly: true)
    {
        Size = new Size(32, 32),
        Margin = new Padding(4, 0, 0, 0)
    };
    private readonly List<BrowserTab> _tabs = [];
    private BrowserTab _activeTab = null!;
    private readonly System.Windows.Forms.Timer _driveRefreshTimer = new() { Interval = 3000 };
    private string _driveSignature = string.Empty;

    /// <summary>Whether each not-ready drive is a locked BitLocker volume, so the 3-second poll reads it only once.</summary>
    private readonly Dictionary<string, bool> _bitLockerDrives = new(StringComparer.OrdinalIgnoreCase);
    private bool _selectingNavigation;
    private CancellationTokenSource? _searchCancellation;
    private bool _searchActive;

    private sealed class BrowserTab(ExplorerTabHeader header)
    {
        public ExplorerTabHeader Header { get; } = header;
        public NavigationHistory<string> History { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string Path { get; set; } = ThisPcLocation;
        public string Query { get; set; } = string.Empty;
        public bool Searching { get; set; }
    }

    private void InitializeTabs()
    {
        _activeTab = CreateTab(_tabHeader);
        _history = _activeTab.History;
    }

    private BrowserTab CreateTab(ExplorerTabHeader header)
    {
        header.Dock = DockStyle.None;
        header.Size = new Size(ScaleMetric(224), ScaleMetric(36));
        header.Margin = Padding.Empty;
        var tab = new BrowserTab(header);
        header.SelectRequested += (_, _) => UiTask.Run(this, () => SwitchTabAsync(tab));
        header.CloseRequested += (_, _) => UiTask.Run(this, () => CloseTabAsync(tab));
        _tabs.Add(tab);
        _tabStrip.Controls.Add(header);
        _tabStrip.Controls.SetChildIndex(header, _tabs.Count - 1);
        ResizeTabs();
        return tab;
    }

    private void ResizeTabs()
    {
        if (_tabs.Count == 0)
        {
            return;
        }
        var available = _tabStrip.ClientSize.Width - _tabStrip.Padding.Horizontal -
            _newTabButton.Width - _newTabButton.Margin.Horizontal;
        var width = Math.Clamp(available / _tabs.Count, ScaleMetric(80), ScaleMetric(224));
        _tabStrip.SuspendLayout();
        for (var index = 0; index < _tabs.Count; index++)
        {
            var header = _tabs[index].Header;
            _tabStrip.Controls.SetChildIndex(header, index);
            header.Size = new Size(width, ScaleMetric(36));
        }
        _tabStrip.Controls.SetChildIndex(_newTabButton, _tabs.Count);
        _tabStrip.ResumeLayout();
    }

    private async Task AddTabAsync()
    {
        if (_operationCancellation is not null)
        {
            ShowError("Operation in progress", "Wait for the file operation to finish before opening a tab.");
            return;
        }
        var tab = CreateTab(new ExplorerTabHeader { Font = _tabHeader.Font });
        await SwitchTabAsync(tab).ConfigureAwait(true);
    }

    private async Task SwitchTabAsync(BrowserTab tab)
    {
        if (tab == _activeTab)
        {
            return;
        }
        if (_operationCancellation is not null)
        {
            ShowError("Operation in progress", "Wait for the file operation to finish before switching tabs.");
            return;
        }
        _activeTab.Query = _searchBox.Editor.Text;
        _activeTab.Searching = _searchActive;
        _activeTab = tab;
        _history = tab.History;
        _tabHeader = tab.Header;
        foreach (var item in _tabs)
        {
            item.Header.IsSelected = item == tab;
            item.Header.Invalidate();
        }
        await NavigateAsync(tab.Path, recordHistory: !tab.History.CanGoBack && tab.Path == ThisPcLocation).ConfigureAwait(true);
        if (tab != _activeTab)
        {
            return;
        }
        _searchBox.Editor.Text = tab.Query;
        if (tab.Searching && tab.Query.Length > 0)
        {
            await SearchAsync().ConfigureAwait(true);
        }
    }

    private async Task CloseTabAsync(BrowserTab tab)
    {
        if (_operationCancellation is not null)
        {
            ShowError("Operation in progress", "Wait for the file operation to finish before closing a tab.");
            return;
        }
        if (_tabs.Count == 1)
        {
            Close();
            return;
        }
        if (_activeTab == tab)
        {
            await SwitchTabAsync(_tabs.First(candidate => candidate != tab)).ConfigureAwait(true);
        }
        _tabs.Remove(tab);
        tab.Header.Dispose();
        ResizeTabs();
    }

    /// <summary>
    /// "Label (D:)", marked read-only for evidence volumes. A drive that is not ready is usually a
    /// locked BitLocker volume, which is named as such; the check reads its first sector once.
    /// </summary>
    private string GetDriveDisplayName(DriveInfo drive)
    {
        var letter = drive.Name.TrimEnd('\\');
        try
        {
            if (drive.IsReady)
            {
                _bitLockerDrives.Remove(drive.Name);
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;
                return _policy.CanWrite(drive.RootDirectory.FullName) ? $"{label} ({letter})" : $"{label} ({letter}) - read-only";
            }

            if (!_bitLockerDrives.TryGetValue(drive.Name, out var bitLocker))
            {
                bitLocker = BitLockerVolume.Detect(drive.Name);
                _bitLockerDrives[drive.Name] = bitLocker;
            }

            return bitLocker ? $"{letter} BitLocker encrypted (locked, read-only)" : $"{letter} (not ready)";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"{letter} ({exception.Message})";
        }
    }

    /// <summary>
    /// Records the drive's icon (by type, padlocked when it is a locked BitLocker volume) and returns its
    /// image key, or null if the shell has no icon for it. Call after <see cref="GetDriveDisplayName"/>,
    /// which detects BitLocker.
    /// </summary>
    private string? EnsureDriveImage(DriveInfo drive)
    {
        var locked = _bitLockerDrives.TryGetValue(drive.Name, out var bitLocker) && bitLocker;
        _driveTypeTexts[drive.RootDirectory.FullName] = drive.DriveType switch
        {
            DriveType.Fixed => "Local Disk",
            DriveType.Removable => "Removable Disk",
            DriveType.CDRom => "CD Drive",
            DriveType.Ram => "RAM Disk",
            DriveType.Network => "Network Drive",
            _ => "Drive"
        };
        var key = ShellIconLoader.GetDriveKey(drive.DriveType, locked);
        if (!_smallImages.Images.ContainsKey(key))
        {
            var image = ShellIconLoader.LoadDriveIcon(drive.DriveType, locked);
            if (image is null)
            {
                _driveImageKeys.Remove(drive.RootDirectory.FullName);
                return null;
            }
            _imageSources.Add(image);
            _fileIconSources[key] = image;
            _smallImages.Images.Add(key, image);
        }
        _driveImageKeys[drive.RootDirectory.FullName] = key;
        return key;
    }

    /// <summary>The list icon for an entry: a drive root's drive icon, otherwise its file or folder icon.</summary>
    private string GetImageKey(FileSystemEntry entry)
    {
        if (_driveImageKeys.TryGetValue(entry.FullPath, out var driveKey) && _smallImages.Images.ContainsKey(driveKey))
        {
            return driveKey;
        }
        var key = ShellIconLoader.GetKey(entry);
        return _smallImages.Images.ContainsKey(key) ? key : entry.IsDirectory ? "folder" : "file:";
    }

    private string GetDriveSignature() =>
        string.Join("|", DirectoryBrowser.GetDrives().Select(GetDriveDisplayName));

    private void RefreshDriveListIfChanged()
    {
        if (GetDriveSignature() == _driveSignature)
        {
            return;
        }
        RefreshNavigationTree();
        if (_currentLocation is null && !_searchActive)
        {
            ShowThisPc(recordHistory: false);
        }
    }

    private void ShowThisPc(bool recordHistory)
    {
        _navigationCancellation?.Cancel();
        Interlocked.Increment(ref _navigationGeneration);
        _currentLocation = null;
        _activeTab.Path = ThisPcLocation;
        if (recordHistory)
        {
            _history.Visit(ThisPcLocation);
        }
        _searchBox.Editor.Clear();
        _addressBox.AddressText = ThisPcLocation;
        _tabHeader.Text = ThisPcLocation;
        _tabHeader.AccessibleName = "This PC tab";
        _tabHeader.IconImage = null;
        _tabHeader.Invalidate();
        _searchBox.Placeholder = "Search mounted drives (Enter)";
        _allEntries.Clear();
        _fileList.BeginUpdate();
        _fileList.Items.Clear();
        foreach (var drive in DirectoryBrowser.GetDrives())
        {
            var entry = new FileSystemEntry(GetDriveDisplayName(drive), drive.RootDirectory.FullName,
                true, null, null, FileAttributes.Directory, null);
            EnsureDriveImage(drive);
            _allEntries.Add(entry);
            AddEntry(entry);
        }
        _fileList.EndUpdate();
        _statusText.Text = $"{_allEntries.Count} mounted drive letters. Mount additional volumes in Disk Tool.";
        UpdateNavigationSelection();
        UpdateCommandState();
    }

    internal static bool MatchesQuery(FileSystemEntry entry, string query) =>
        query.Length == 0 ||
        (query.Contains('*') || query.Contains('?')
            ? FileSystemName.MatchesSimpleExpression(query, entry.Name, ignoreCase: true)
            : entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase));

    private async Task SearchAsync()
    {
        var query = _searchBox.Editor.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }
        _navigationCancellation?.Cancel();
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var token = _searchCancellation.Token;
        var generation = Interlocked.Increment(ref _navigationGeneration);
        _searchActive = true;
        _allEntries.Clear();
        _fileList.Items.Clear();
        _statusText.Text = "Searching subfolders... Escape cancels and restores the folder.";
        var roots = _currentLocation is { } location
            ? new[] { location.FullPath }
            : DirectoryBrowser.GetDrives().Select(static drive => drive.Name).ToArray();
        var pending = new Queue<string>(roots);
        var errors = 0;
        try
        {
            while (pending.TryDequeue(out var path))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await foreach (var entry in _browser.EnumerateAsync(FileSystemLocation.Create(path), token).ConfigureAwait(true))
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.MetadataError is not null)
                        {
                            errors++;
                            Trace.TraceWarning("Search metadata: {0}: {1}", entry.FullPath, entry.MetadataError);
                        }
                        if (!_showHiddenMenuItem.Checked &&
                            (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        {
                            continue;
                        }
                        if (entry.IsDirectory && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            pending.Enqueue(entry.FullPath);
                        }
                        if (MatchesQuery(entry, query))
                        {
                            _allEntries.Add(entry);
                            AddEntry(entry);
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    errors++;
                    Trace.TraceWarning("Search skipped {0}: {1}", path, exception.Message);
                }
                _statusText.Text = $"Searching: {_allEntries.Count:N0} matches, {errors:N0} inaccessible items; {path}";
            }
            ApplySort();
            _statusText.Text = $"Search complete: {_allEntries.Count:N0} matches; {errors:N0} inaccessible items skipped. Paths are available in tooltips and Copy as path.";
            await LoadIconsAsync(_allEntries, generation, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (generation == _navigationGeneration)
            {
                _statusText.Text = "Search cancelled. Press Enter to search again, or Escape to return to the folder.";
            }
        }
    }

    internal static ProcessStartInfo CreateOpenStartInfo(string path, OpenAction action)
    {
        if (action == OpenAction.Notepad)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            {
                UseShellExecute = false
            };
            start.ArgumentList.Add(path);
            return start;
        }

        return new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) };
    }

    internal static DataObject CreateFileDropData(IEnumerable<string> paths)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, paths.ToArray());
        return data;
    }

    private void DragSelectedFiles()
    {
        var paths = GetSelectedEntries().Select(static entry => entry.FullPath).ToArray();
        if (paths.Any(path => !_policy.CanWrite(path)))
        {
            ShowError("Drag blocked", "Other programs can modify dragged files, so dragging out of a read-only evidence volume is blocked. Use Copy and Paste within File Explorer instead.");
            return;
        }
        if (paths.Length > 0)
        {
            _fileList.DoDragDrop(CreateFileDropData(paths), DragDropEffects.Copy);
        }
    }

    private async Task NavigateInitialAsync()
    {
        await NavigateAsync(_requestedInitialPath ?? ThisPcLocation, recordHistory: true).ConfigureAwait(true);
    }

    private async Task NavigateAsync(string path, bool recordHistory)
    {
        _searchCancellation?.Cancel();
        _searchActive = false;
        if (path.Equals(ThisPcLocation, StringComparison.OrdinalIgnoreCase))
        {
            ShowThisPc(recordHistory);
            return;
        }
        FileSystemLocation location;
        try
        {
            location = FileSystemLocation.Create(path);
            if (!Directory.Exists(location.FullPath))
            {
                throw new DirectoryNotFoundException($"The directory '{location.FullPath}' was not found.");
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ShowError("Cannot open location", exception.Message);
            return;
        }

        _navigationCancellation?.Cancel();
        _navigationCancellation?.Dispose();
        _navigationCancellation = new CancellationTokenSource();
        var cancellationToken = _navigationCancellation.Token;
        var generation = Interlocked.Increment(ref _navigationGeneration);

        _currentLocation = location;
        _activeTab.Path = location.FullPath;
        if (recordHistory)
        {
            _history.Visit(location.FullPath);
        }

        _searchBox.Editor.Clear();
        _addressBox.AddressText = location.FullPath;
        UpdateLocationChrome(location.FullPath);
        UpdateNavigationSelection();
        _fileList.BeginUpdate();
        _fileList.Items.Clear();
        _fileList.EndUpdate();
        _allEntries.Clear();
        _statusText.Text = $"Loading {location.FullPath}...";
        UpdateCommandState();

        try
        {
            await foreach (var entry in _browser.EnumerateAsync(location, cancellationToken).ConfigureAwait(true))
            {
                if (generation != _navigationGeneration)
                {
                    return;
                }

                if (!_showHiddenMenuItem.Checked &&
                    (entry.Attributes.HasFlag(FileAttributes.Hidden) || entry.Attributes.HasFlag(FileAttributes.System)))
                {
                    continue;
                }

                _allEntries.Add(entry);
                if (MatchesQuery(entry, _searchBox.Editor.Text.Trim()))
                {
                    AddEntry(entry);
                }
            }

            ApplySort();
            UpdateItemCount();
            await LoadIconsAsync(_allEntries, generation, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (generation == _navigationGeneration)
            {
                _statusText.Text = "Navigation cancelled.";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (generation == _navigationGeneration)
            {
                _statusText.Text = "Unable to enumerate this location.";
                ShowError("Cannot enumerate location", exception.Message);
            }
        }
        finally
        {
            UpdateCommandState();
        }
    }

    private void UpdateLocationChrome(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var root = Path.GetPathRoot(path) ?? string.Empty;
        var title = Path.GetFileName(trimmed);
        if (trimmed.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
        {
            title = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            try
            {
                var drive = new DriveInfo(root);
                var label = drive.IsReady && !string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.VolumeLabel : "Local Disk";
                title = $"{label} ({title})";
            }
            catch (IOException)
            {
                // The root label remains available when removable media is unavailable.
            }
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = path;
        }

        _tabHeader.Text = title;
        _activeTab.Header.Text = title;
        _tabHeader.AccessibleName = $"{title} tab";
        var icon = ShellIconLoader.LoadPath(path, isDirectory: true);
        _imageSources.Add(icon);
        _tabHeader.IconImage = icon;
        _tabHeader.Invalidate();
        _searchBox.Placeholder = $"Search {title} (Enter)";
    }

    private async Task NavigateFromAddressAsync()
    {
        await NavigateAsync(_addressBox.AddressText, recordHistory: true).ConfigureAwait(true);
    }

    private async Task GoBackAsync()
    {
        if (_history.TryGoBack(out var path) && path is not null)
        {
            await NavigateAsync(path, recordHistory: false).ConfigureAwait(true);
        }
    }

    private async Task GoForwardAsync()
    {
        if (_history.TryGoForward(out var path) && path is not null)
        {
            await NavigateAsync(path, recordHistory: false).ConfigureAwait(true);
        }
    }

    private async Task GoUpAsync()
    {
        if (_currentLocation?.Parent is { } parent)
        {
            await NavigateAsync(parent.FullPath, recordHistory: true).ConfigureAwait(true);
        }
        else if (_currentLocation is not null)
        {
            await NavigateAsync(ThisPcLocation, recordHistory: true).ConfigureAwait(true);
        }
    }

    private async Task RefreshCurrentAsync()
    {
        RefreshNavigationTree();
        if (_currentLocation is not null)
        {
            await NavigateAsync(_currentLocation.FullPath, recordHistory: false).ConfigureAwait(true);
        }
        else
        {
            ShowThisPc(recordHistory: false);
        }
    }

    private void RefreshNavigationTree()
    {
        _navigationPane.SuspendLayout();
        while (_navigationPane.Controls.Count > 0)
        {
            _navigationPane.Controls[0].Dispose();
        }

        var tree = new TreeView
        {
            AccessibleName = "Mounted drives",
            BorderStyle = BorderStyle.None,
            HideSelection = false,
            FullRowSelect = true,
            Font = _backButton.Font,
            BackColor = ModernPalette.Surface,
            ForeColor = ModernPalette.Text,
            Height = Math.Max(ScaleMetric(180), _navigationPane.ClientSize.Height - ScaleMetric(24)),
            Width = Math.Max(160, _navigationPane.ClientSize.Width - 16)
        };
        tree.ImageList = _smallImages;
        if (!_smallImages.Images.ContainsKey(ThisPcImageKey) && ShellIconLoader.LoadComputerIcon() is { } computer)
        {
            _imageSources.Add(computer);
            _fileIconSources[ThisPcImageKey] = computer;
            _smallImages.Images.Add(ThisPcImageKey, computer);
        }
        var root = tree.Nodes.Add("This PC");
        root.Tag = ThisPcLocation;
        root.ImageKey = root.SelectedImageKey = _smallImages.Images.ContainsKey(ThisPcImageKey) ? ThisPcImageKey : "folder";
        foreach (var drive in DirectoryBrowser.GetDrives())
        {
            var node = new TreeNode(GetDriveDisplayName(drive)) { Tag = drive.RootDirectory.FullName };
            node.ImageKey = node.SelectedImageKey = EnsureDriveImage(drive) ?? "folder";
            root.Nodes.Add(node);
        }
        root.Expand();
        tree.AfterSelect += (_, args) =>
        {
            if (!_selectingNavigation && args.Node?.Tag is string selected)
            {
                UiTask.Run(this, () => NavigateAsync(selected, recordHistory: true));
            }
        };
        _navigationPane.Controls.Add(tree);
        _driveSignature = GetDriveSignature();
        ResizeNavigationButtons();
        UpdateNavigationSelection();
        _navigationPane.ResumeLayout(performLayout: true);
    }

    private void UpdateNavigationSelection()
    {
        if (_navigationPane.Controls.OfType<TreeView>().FirstOrDefault() is not { } tree)
        {
            return;
        }
        _selectingNavigation = true;
        try
        {
            var root = tree.Nodes[0];
            tree.SelectedNode = _currentLocation is null ? root
                : root.Nodes.Cast<TreeNode>().FirstOrDefault(node =>
                    node.Tag is string path && path.Equals(Path.GetPathRoot(_currentLocation.FullPath), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _selectingNavigation = false;
        }
    }
}
