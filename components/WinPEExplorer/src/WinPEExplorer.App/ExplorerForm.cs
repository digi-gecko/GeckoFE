using WinPEExplorer.Core;
using WinPEExplorer.FileSystem;
using WinPEExplorer.Hashing;

namespace WinPEExplorer.App;

internal sealed partial class ExplorerForm : DpiAwareForm
{
    private static readonly HashSet<string> KnownExtensionsToHide = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".gif", ".htm", ".html", ".ini", ".jpeg", ".jpg", ".json", ".log", ".png", ".rtf", ".txt", ".xml"
    };

    private readonly ForensicAccessPolicy _policy = new();
    private readonly DirectoryBrowser _browser = new();
    private readonly FileOperationEngine _operations;
    private NavigationHistory<string> _history = new(StringComparer.OrdinalIgnoreCase);
    private readonly ModernCommandButton _backButton = new(FluentGlyph.Back, "Back", iconOnly: true);
    private readonly ModernCommandButton _forwardButton = new(FluentGlyph.Forward, "Forward", iconOnly: true);
    private readonly ModernCommandButton _upButton = new(FluentGlyph.Up, "Up", iconOnly: true);
    private readonly ModernCommandButton _refreshButton = new(FluentGlyph.Refresh, "Refresh", iconOnly: true);
    private readonly ModernCommandButton _newFolderButton = new(FluentGlyph.Add, "New") { TrailingGlyph = FluentGlyph.ChevronDown };
    private readonly ModernCommandButton _cutButton = new(FluentGlyph.Cut, "Cut", iconOnly: true);
    private readonly ModernCommandButton _renameButton = new(FluentGlyph.Rename, "Rename", iconOnly: true);
    private readonly ModernCommandButton _copyButton = new(FluentGlyph.Copy, "Copy", iconOnly: true);
    private readonly ModernCommandButton _pasteButton = new(FluentGlyph.Paste, "Paste", iconOnly: true);
    private readonly ModernCommandButton _shareButton = new(FluentGlyph.Share, "Share", iconOnly: true);
    private readonly ModernCommandButton _deleteButton = new(FluentGlyph.Delete, "Delete", iconOnly: true);
    private readonly ModernCommandButton _cancelButton = new(FluentGlyph.Cancel, "Cancel") { Enabled = false, Visible = false };
    private readonly ModernCommandButton _sortButton = new(FluentGlyph.Sort, "Sort") { TrailingGlyph = FluentGlyph.ChevronDown };
    private readonly ModernCommandButton _viewButton = new(FluentGlyph.View, "View") { TrailingGlyph = FluentGlyph.ChevronDown };
    private readonly ModernCommandButton _moreButton = new(FluentGlyph.More, "More", iconOnly: true);
    private readonly ModernCommandButton _detailsButton = new(FluentGlyph.Details, "Details");
    private readonly ModernAddressBar _addressBox = new() { Dock = DockStyle.Fill };
    private readonly ModernSearchBox _searchBox = new() { Dock = DockStyle.Fill };
    private ExplorerTabHeader _tabHeader = new() { Dock = DockStyle.Fill };
    private readonly CaptionButton _minimizeButton = new(FluentGlyph.Minimize);
    private readonly CaptionButton _maximizeButton = new(FluentGlyph.Maximize);
    private readonly CaptionButton _closeButton = new(FluentGlyph.Close, closeButton: true);
    private readonly FlowLayoutPanel _navigationPane = new()
    {
        AutoScroll = true,
        BackColor = ModernPalette.Surface,
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        Padding = new Padding(6, 8, 6, 8),
        WrapContents = false
    };
    private readonly ModernFileListView _fileList = new();
    private readonly ImageList _smallImages = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(24, 24) };
    private readonly Dictionary<string, Image> _fileIconSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Image> _imageSources = [];

    /// <summary>Drive root ("D:\") to its drive icon's key, for This PC and the navigation tree.</summary>
    private readonly Dictionary<string, string> _driveImageKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Drive root to its type as Windows names it ("Local Disk"), for the Type column.</summary>
    private readonly Dictionary<string, string> _driveTypeTexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemEntry> _allEntries = [];
    private readonly Label _statusText = new()
    {
        Dock = DockStyle.Fill,
        Font = ModernPalette.CreateTextFont(10.5f),
        ForeColor = ModernPalette.MutedText,
        Padding = new Padding(8, 0, 0, 0),
        TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly Label _modeText = new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        Font = ModernPalette.CreateTextFont(7.5f, FontStyle.Bold),
        Margin = new Padding(8, 5, 10, 5),
        TextAlign = ContentAlignment.MiddleCenter
    };
    private readonly ModernProgressBar _progressBar = new() { Dock = DockStyle.Fill, Margin = new Padding(4, 10, 4, 10), Visible = false };
    private readonly ModernMenu _viewMenu = new();
    private readonly ModernMenu _sortMenu = new();
    private readonly ModernMenu _moreMenu = new();
    private readonly ModernMenu _fileMenu = new();
    private readonly NewItemMenu _newMenu;
    private readonly NewItemMenu _contextNewMenu;
    private readonly ToolStripMenuItem _contextOpen = new("Open");
    private readonly ToolStripMenuItem _contextHash = new("Calculate hashes...");
    private readonly ToolStripMenuItem _contextVerifyHash = new("Verify hash...");
    private readonly ToolStripMenuItem _contextCut = new("Cut");
    private readonly ToolStripMenuItem _contextCopy = new("Copy");
    private readonly ToolStripMenuItem _contextCopyPath = new("Copy as path");
    private readonly ToolStripMenuItem _contextCopyTo = new("Copy to...");
    private readonly ToolStripMenuItem _contextMoveTo = new("Move to...");
    private readonly ToolStripMenuItem _contextRename = new("Rename");
    private readonly ToolStripMenuItem _contextDelete = new("Delete permanently");
    private readonly ToolStripMenuItem _contextProperties = new("Properties");
    private readonly ToolStripMenuItem _contextNew = new("New");
    private readonly ToolStripMenuItem _contextPaste = new("Paste");
    private readonly ToolStripMenuItem _verifyMenuItem = new("Verify copies") { Checked = true, CheckOnClick = true };
    private readonly ToolStripMenuItem _showHiddenMenuItem = new("Show hidden items") { CheckOnClick = true };
    private readonly ToolTip _toolTip = new();
    private readonly string? _requestedInitialPath;
    private CancellationTokenSource? _navigationCancellation;
    private CancellationTokenSource? _operationCancellation;
    private FileSystemLocation? _currentLocation;
    private long _navigationGeneration;
    private int _sortColumn;
    private SortOrder _sortOrder = SortOrder.Ascending;
    private FileSystemEntry[] _stagedEntries = [];
    private bool _stagedMove;
    private bool _transferInProgress;
    private TableLayoutPanel? _contentLayout;
    private Panel? _detailsPane;
    private Label? _detailsTitle;
    private Label? _detailsBody;
    private Point _dragStart;
    private Point _windowStart;
    private bool _draggingTitle;
    private bool _layoutReady;

    public ExplorerForm(string? initialPath)
    {
        _requestedInitialPath = initialPath;
        _operations = new FileOperationEngine(_policy);
        _newMenu = new NewItemMenu(CreateFolderAsync, CreateTextFileAsync);
        _contextNewMenu = new NewItemMenu(CreateFolderAsync, CreateTextFileAsync);

        BackColor = ModernPalette.Surface;
        ClientSize = new Size(1420, 900);
        Font = ModernPalette.CreateTextFont(9f);
        FormBorderStyle = FormBorderStyle.None;
        MinimumSize = new Size(800, 480);
        using (var iconStream = typeof(ExplorerForm).Assembly.GetManifestResourceStream("WinPEExplorer.ico")
            ?? throw new InvalidOperationException("The embedded File Explorer icon is missing."))
        using (var icon = new Icon(iconStream))
        {
            Icon = (Icon)icon.Clone();
        }
        ShowIcon = true;
        StartPosition = FormStartPosition.Manual;
        Location = Screen.FromPoint(Cursor.Position).WorkingArea.Location;
        Text = "File Explorer";
        KeyPreview = true;

        ConfigureToolbar();
        ConfigureFileList();
        ConfigureContextMenu();
        ConfigureLayout();
        ConfigureEvents();
        _modeText.BackColor = Color.FromArgb(253, 231, 233);
        _modeText.ForeColor = ModernPalette.ReadOnly;
        UpdateCommandState();
        InitializeTabs();
        RefreshNavigationTree();
        CompleteLayout();
        _layoutReady = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _navigationCancellation?.Cancel();
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _driveRefreshTimer.Dispose();
            _navigationCancellation?.Dispose();
            _operationCancellation?.Cancel();
            _operationCancellation?.Dispose();
            _operations.Dispose();
            _viewMenu.Dispose();
            _sortMenu.Dispose();
            _moreMenu.Dispose();
            _fileMenu.Dispose();
            _newMenu.Dispose();
            _contextNewMenu.Dispose();
            _toolTip.Dispose();
            _smallImages.Dispose();
            foreach (var image in _imageSources)
            {
                image.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    protected override void WndProc(ref Message message)
    {
        const int wmNcHitTest = 0x0084;
        const int htLeft = 10;
        const int htRight = 11;
        const int htTop = 12;
        const int htTopLeft = 13;
        const int htTopRight = 14;
        const int htBottom = 15;
        const int htBottomLeft = 16;
        const int htBottomRight = 17;

        if (message.Msg == wmNcHitTest && WindowState == FormWindowState.Normal)
        {
            var packed = message.LParam.ToInt64();
            var screenPoint = new Point((short)(packed & 0xffff), (short)((packed >> 16) & 0xffff));
            var point = PointToClient(screenPoint);
            var grip = LogicalToDeviceUnits(7);
            var left = point.X <= grip;
            var right = point.X >= ClientSize.Width - grip;
            var top = point.Y <= grip;
            var bottom = point.Y >= ClientSize.Height - grip;
            if (left || right || top || bottom)
            {
                message.Result = (nint)(top
                    ? left ? htTopLeft : right ? htTopRight : htTop
                    : bottom
                        ? left ? htBottomLeft : right ? htBottomRight : htBottom
                        : left ? htLeft : htRight);
                return;
            }
        }

        base.WndProc(ref message);
    }

    private void ConfigureEvents()
    {
        Shown += (_, _) =>
        {
            var screen = Screen.FromHandle(Handle);
            Bounds = screen.WorkingArea;
            MaximizedBounds = screen.WorkingArea;
            WindowState = FormWindowState.Maximized;
            // Without Explorer, Windows PE may start a window minimised or behind the desktop.
            Activate();
            UpdateMaximizeGlyph();
            UpdateDpiResources();
            UiTask.Run(this, NavigateInitialAsync);
        };
        _backButton.Click += (_, _) => UiTask.Run(this, () => GoBackAsync());
        _forwardButton.Click += (_, _) => UiTask.Run(this, () => GoForwardAsync());
        _upButton.Click += (_, _) => UiTask.Run(this, () => GoUpAsync());
        _refreshButton.Click += (_, _) => UiTask.Run(this, () => RefreshCurrentAsync());
        _newFolderButton.Click += (_, _) =>
        {
            _newMenu.SetCanCreate(CanWriteHere);
            _newMenu.Show(_newFolderButton, new Point(0, _newFolderButton.Height));
        };
        _renameButton.Click += (_, _) => UiTask.Run(this, () => RenameSelectedAsync());
        _cutButton.Click += (_, _) => StageSelected(move: true);
        _copyButton.Click += (_, _) => StageSelected(move: false);
        _pasteButton.Click += (_, _) => UiTask.Run(this, () => PasteStagedAsync());
        _shareButton.Click += (_, _) => CopySelectedPath();
        _deleteButton.Click += (_, _) => UiTask.Run(this, () => DeleteSelectedAsync());
        _cancelButton.Click += (_, _) => _operationCancellation?.Cancel();
        _detailsButton.Click += (_, _) => ToggleDetailsPane();
        _addressBox.Editor.KeyDown += AddressBoxOnKeyDown;
        _addressBox.NavigateRequested += (_, path) => UiTask.Run(this, () => NavigateAsync(path, recordHistory: true));
        _searchBox.Editor.TextChanged += (_, _) =>
        {
            _searchCancellation?.Cancel();
            if (_searchBox.Editor.TextLength == 0 && _searchActive)
            {
                _searchActive = false;
                _ = RefreshCurrentAsync();
            }
            else if (!_searchActive)
            {
                ApplySearchFilter();
            }
        };
        _searchBox.Editor.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                UiTask.Run(this, SearchAsync);
            }
            else if (eventArgs.KeyCode == Keys.Escape)
            {
                _searchBox.Editor.Clear();
                _fileList.Focus();
                eventArgs.SuppressKeyPress = true;
            }
        };
        _fileList.ItemActivate += (_, _) => UiTask.Run(this, () => OpenSelectedAsync());
        _fileList.ItemDrag += (_, _) => DragSelectedFiles();
        _fileList.ColumnClick += FileListOnColumnClick;
        _fileList.MouseDown += FileListOnMouseDown;
        _fileList.SelectedIndexChanged += (_, _) =>
        {
            UpdateCommandState();
            UpdateDetailsPane();
        };
        _navigationPane.Resize += (_, _) => ResizeNavigationButtons();
        _minimizeButton.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _maximizeButton.Click += (_, _) => ToggleMaximize();
        _closeButton.Click += (_, _) => Close();
        Resize += (_, _) => UpdateMaximizeGlyph();
        KeyDown += ExplorerFormOnKeyDown;
        _driveRefreshTimer.Tick += (_, _) => RefreshDriveListIfChanged();
        _driveRefreshTimer.Start();
    }

    private void ShowError(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
}
