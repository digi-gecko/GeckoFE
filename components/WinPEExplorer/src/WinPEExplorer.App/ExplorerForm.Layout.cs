using WinPEExplorer.FileSystem;
using WinPEExplorer.Hashing;

namespace WinPEExplorer.App;

/// <summary>Building the window: toolbar, file list, context menu and layout, and their DPI-dependent sizes.</summary>
internal sealed partial class ExplorerForm
{
    private void ConfigureToolbar()
    {
        _newFolderButton.Width = 96;
        _sortButton.Width = 96;
        _viewButton.Width = 96;
        _detailsButton.Width = 106;
        _viewMenu.Font = ModernPalette.CreateTextFont(9.5f);
        _viewMenu.Items.Add("Details", null, (_, _) => SetView(View.Details));
        _viewMenu.Items.Add("List", null, (_, _) => SetView(View.List));
        _viewButton.Click += (_, _) => _viewMenu.Show(_viewButton, new Point(0, _viewButton.Height));

        _sortMenu.Font = ModernPalette.CreateTextFont(9.5f);
        _sortMenu.Items.Add("Name", null, (_, _) => SetSort(0));
        _sortMenu.Items.Add("Date modified", null, (_, _) => SetSort(1));
        _sortMenu.Items.Add("Type", null, (_, _) => SetSort(2));
        _sortMenu.Items.Add("Size", null, (_, _) => SetSort(3));
        _sortMenu.Items.Add(new ToolStripSeparator());
        _sortMenu.Items.Add("Ascending", null, (_, _) => SetSortDirection(SortOrder.Ascending));
        _sortMenu.Items.Add("Descending", null, (_, _) => SetSortDirection(SortOrder.Descending));
        _sortButton.Click += (_, _) => _sortMenu.Show(_sortButton, new Point(0, _sortButton.Height));

        _moreMenu.Font = ModernPalette.CreateTextFont(9.5f);
        _moreMenu.Items.Add("Copy to...", null, (_, _) => UiTask.Run(this, () => CopyOrMoveSelectedAsync(move: false)));
        _moreMenu.Items.Add("Move to...", null, (_, _) => UiTask.Run(this, () => CopyOrMoveSelectedAsync(move: true)));
        _moreMenu.Items.Add(new ToolStripSeparator());
        _moreMenu.Items.Add(_verifyMenuItem);
        _moreMenu.Items.Add(_showHiddenMenuItem);
        _moreMenu.Items.Add("Refresh", null, (_, _) => UiTask.Run(this, () => RefreshCurrentAsync()));
        _moreButton.Click += (_, _) => _moreMenu.Show(_moreButton, new Point(0, _moreButton.Height));
        _showHiddenMenuItem.CheckedChanged += (_, _) => UiTask.Run(this, () => RefreshCurrentAsync());

        _toolTip.SetToolTip(_backButton, "Back (Alt+Left)");
        _toolTip.SetToolTip(_forwardButton, "Forward (Alt+Right)");
        _toolTip.SetToolTip(_upButton, "Up one level (Alt+Up)");
        _toolTip.SetToolTip(_refreshButton, "Refresh (F5)");
        _toolTip.SetToolTip(_newFolderButton, "Create a folder or text document");
        _toolTip.SetToolTip(_cutButton, "Cut (Ctrl+X)");
        _toolTip.SetToolTip(_copyButton, "Copy (Ctrl+C)");
        _toolTip.SetToolTip(_pasteButton, "Paste (Ctrl+V)");
        _toolTip.SetToolTip(_shareButton, "Copy the selected item's path");
        _toolTip.SetToolTip(_renameButton, "Rename selected item (F2)");
        _toolTip.SetToolTip(_deleteButton, "Permanently delete selected item (Delete)");
        _toolTip.SetToolTip(_detailsButton, "Show or hide the details pane");
    }

    private void ConfigureFileList()
    {
        var folderImage = ShellIconLoader.LoadPath("__winpeexplorer_folder__", isDirectory: true);
        var fileImage = SystemIcons.Application.ToBitmap();
        _imageSources.Add(folderImage);
        _imageSources.Add(fileImage);
        _smallImages.Images.Add("folder", folderImage);
        _smallImages.Images.Add("file:", fileImage);
        _fileIconSources.Add("folder", folderImage);
        _fileIconSources.Add("file:", fileImage);
        _fileList.SmallImageList = _smallImages;
        _fileList.Columns.Add("Name", 310);
        _fileList.Columns.Add("Date modified", 210);
        _fileList.Columns.Add("Type", 140);
        _fileList.Columns.Add("Size", 100, HorizontalAlignment.Right);
        _fileList.Resize += (_, _) => ResizeNameColumn();
        _fileList.FontChanged += (_, _) => ResizeNameColumn();
    }

    private void ConfigureContextMenu()
    {
        _fileMenu.BackColor = ModernPalette.Surface;
        _fileMenu.Font = ModernPalette.CreateTextFont(9.5f);
        _fileMenu.ForeColor = ModernPalette.Text;
        _fileMenu.Padding = new Padding(4);

        _contextOpen.Font = ModernPalette.CreateTextFont(9.5f, FontStyle.Bold);
        _contextOpen.Click += (_, _) => UiTask.Run(this, () => OpenSelectedAsync());
        _contextHash.Click += (_, _) => ShowHashes();
        _contextVerifyHash.Click += (_, _) => VerifySelectedHash();
        var hashing = new ToolStripMenuItem("Hashing")
        {
            DropDownItems =
            {
                _contextHash,
                _contextVerifyHash,
                new ToolStripSeparator(),
                new ToolStripMenuItem("Verify hash manifest...", null, (_, _) => UiTask.Run(this, () => VerifyManifestAsync()))
            }
        };
        _contextCut.Click += (_, _) => StageSelected(move: true);
        _contextCopy.Click += (_, _) => StageSelected(move: false);
        _contextCopyPath.Click += (_, _) => CopySelectedPath();
        _contextCopyTo.Click += (_, _) => UiTask.Run(this, () => CopyOrMoveSelectedAsync(move: false));
        _contextMoveTo.Click += (_, _) => UiTask.Run(this, () => CopyOrMoveSelectedAsync(move: true));
        _contextRename.Click += (_, _) => UiTask.Run(this, () => RenameSelectedAsync());
        _contextDelete.Click += (_, _) => UiTask.Run(this, () => DeleteSelectedAsync());
        _contextProperties.Click += (_, _) => ShowSelectedProperties();
        _contextNew.DropDown = _contextNewMenu;
        _contextPaste.Click += (_, _) => UiTask.Run(this, () => PasteStagedAsync());

        _fileMenu.Items.AddRange([
            _contextOpen,
            new ToolStripSeparator(),
            hashing,
            new ToolStripSeparator(),
            _contextCut,
            _contextCopy,
            _contextPaste,
            _contextCopyPath,
            new ToolStripSeparator(),
            _contextCopyTo,
            _contextMoveTo,
            new ToolStripSeparator(),
            _contextRename,
            _contextDelete,
            new ToolStripSeparator(),
            _contextNew,
            new ToolStripMenuItem("Refresh", null, (_, _) => UiTask.Run(this, () => RefreshCurrentAsync())),
            new ToolStripSeparator(),
            _contextProperties
        ]);
        _fileMenu.Opening += (_, _) => UpdateContextMenuState();
        _fileList.ContextMenuStrip = _fileMenu;
    }

    private void ConfigureLayout()
    {
        var titleBar = new TableLayoutPanel
        {
            BackColor = ModernPalette.TitleBar,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 1
        };
        titleBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 138));
        var applicationImage = Icon!.ToBitmap();
        _imageSources.Add(applicationImage);
        var applicationIcon = new PictureBox
        {
            AccessibleName = "File Explorer",
            Dock = DockStyle.Fill,
            Image = applicationImage,
            SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(8, 10, 8, 10)
        };
        _toolTip.SetToolTip(_newTabButton, "New tab (Ctrl+T)");
        _newTabButton.Click += (_, _) => UiTask.Run(this, () => AddTabAsync());
        _tabStrip.Controls.Add(_newTabButton);
        _tabStrip.SizeChanged += (_, _) => ResizeTabs();
        _tabStrip.MouseDown += TitleBarOnMouseDown;
        _tabStrip.MouseMove += TitleBarOnMouseMove;
        _tabStrip.MouseUp += TitleBarOnMouseUp;
        _tabStrip.DoubleClick += (_, _) => ToggleMaximize();
        var captionButtons = new FlowLayoutPanel
        {
            BackColor = ModernPalette.TitleBar,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            WrapContents = false
        };
        captionButtons.Controls.AddRange([_minimizeButton, _maximizeButton, _closeButton]);
        titleBar.Controls.Add(applicationIcon, 0, 0);
        titleBar.Controls.Add(_tabStrip, 1, 0);
        titleBar.Controls.Add(captionButtons, 2, 0);
        titleBar.MouseDown += TitleBarOnMouseDown;
        titleBar.MouseMove += TitleBarOnMouseMove;
        titleBar.MouseUp += TitleBarOnMouseUp;
        titleBar.DoubleClick += (_, _) => ToggleMaximize();

        var navigationRow = new TableLayoutPanel
        {
            BackColor = ModernPalette.Chrome,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(9, 3, 7, 3),
            RowCount = 1
        };
        navigationRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        navigationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 192));
        navigationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navigationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));

        var navigationCommands = new FlowLayoutPanel
        {
            AutoSize = false,
            BackColor = ModernPalette.Chrome,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            WrapContents = false
        };
        navigationCommands.Controls.AddRange([_backButton, _forwardButton, _upButton, _refreshButton]);
        navigationRow.Controls.Add(navigationCommands, 0, 0);
        navigationRow.Controls.Add(_addressBox, 1, 0);
        navigationRow.Controls.Add(_searchBox, 2, 0);
        navigationRow.Resize += (_, _) =>
        {
            if (_layoutReady)
            {
                navigationRow.ColumnStyles[2].Width = Math.Clamp(
                    navigationRow.ClientSize.Width / 4, LogicalToDeviceUnits(160), LogicalToDeviceUnits(300));
            }
        };

        var commandBar = new TableLayoutPanel
        {
            BackColor = ModernPalette.Surface,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(6, 4, 4, 4),
            RowCount = 1
        };
        commandBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
        var primaryCommands = new FlowLayoutPanel
        {
            BackColor = ModernPalette.Surface,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            WrapContents = false
        };
        primaryCommands.Controls.Add(_newFolderButton);
        primaryCommands.Controls.Add(CreateSeparator());
        primaryCommands.Controls.Add(_cutButton);
        primaryCommands.Controls.Add(_copyButton);
        primaryCommands.Controls.Add(_pasteButton);
        primaryCommands.Controls.Add(_renameButton);
        primaryCommands.Controls.Add(_shareButton);
        primaryCommands.Controls.Add(_deleteButton);
        primaryCommands.Controls.Add(CreateSeparator());
        primaryCommands.Controls.Add(_sortButton);
        primaryCommands.Controls.Add(_viewButton);
        primaryCommands.Controls.Add(_moreButton);
        primaryCommands.Controls.Add(_cancelButton);
        var layingOutCommands = false;
        primaryCommands.Resize += (_, _) => FitCommands();
        _cancelButton.VisibleChanged += (_, _) => FitCommands();

        void FitCommands()
        {
            if (!_layoutReady || layingOutCommands)
            {
                return;
            }

            layingOutCommands = true;
            primaryCommands.SuspendLayout();
            try
            {
                Control[] optionalCommands = [_shareButton, _renameButton, _sortButton, _viewButton, _cutButton, _copyButton, _pasteButton, _deleteButton];
                var requiredWidth = primaryCommands.Controls.Cast<Control>()
                    .Where(control => control != _cancelButton || _operationCancellation is not null)
                    .Sum(static control => control.Width + control.Margin.Horizontal);
                foreach (var command in optionalCommands)
                {
                    var show = requiredWidth <= primaryCommands.ClientSize.Width;
                    command.Visible = show;
                    if (!show)
                    {
                        requiredWidth -= command.Width + command.Margin.Horizontal;
                    }
                }
            }
            finally
            {
                primaryCommands.ResumeLayout(performLayout: true);
                layingOutCommands = false;
            }
        }
        commandBar.Controls.Add(primaryCommands, 0, 0);
        commandBar.Controls.Add(_detailsButton, 1, 0);

        _detailsPane = new Panel
        {
            BackColor = ModernPalette.SurfaceSecondary,
            AutoScroll = true,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(16),
            Visible = false
        };
        _detailsTitle = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Top,
            Font = ModernPalette.CreateTextFont(12f, FontStyle.Bold),
            ForeColor = ModernPalette.Text,
            Height = 32,
            Text = "No item selected"
        };
        _detailsBody = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Top,
            Font = ModernPalette.CreateTextFont(9f),
            ForeColor = ModernPalette.MutedText,
            Height = 280,
            Text = "Select an item to see its details."
        };
        _detailsPane.Controls.Add(_detailsBody);
        _detailsPane.Controls.Add(_detailsTitle);

        _contentLayout = new TableLayoutPanel
        {
            BackColor = ModernPalette.Border,
            ColumnCount = 4,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 1
        };
        _contentLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
        _contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        _contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _contentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        _contentLayout.Controls.Add(_navigationPane, 0, 0);
        _contentLayout.Controls.Add(new Panel { BackColor = ModernPalette.Border, Dock = DockStyle.Fill, Margin = Padding.Empty }, 1, 0);
        _contentLayout.Controls.Add(_fileList, 2, 0);
        _contentLayout.Controls.Add(_detailsPane, 3, 0);

        var status = new TableLayoutPanel
        {
            BackColor = ModernPalette.SurfaceSecondary,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 1
        };
        status.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
        status.Controls.Add(_statusText, 0, 0);
        status.Controls.Add(_progressBar, 1, 0);
        var statusActions = new FlowLayoutPanel
        {
            BackColor = ModernPalette.SurfaceSecondary,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, 4, 0),
            WrapContents = false
        };
        var iconView = new ModernCommandButton(FluentGlyph.Folder, "Icons", iconOnly: true) { Height = 28, Width = 28, Margin = Padding.Empty };
        var detailsView = new ModernCommandButton(FluentGlyph.Details, "Details view", iconOnly: true) { Checked = true, Height = 28, Width = 28, Margin = Padding.Empty };
        iconView.Click += (_, _) =>
        {
            SetView(View.List);
            iconView.Checked = true;
            detailsView.Checked = false;
        };
        detailsView.Click += (_, _) =>
        {
            SetView(View.Details);
            detailsView.Checked = true;
            iconView.Checked = false;
        };
        statusActions.Controls.Add(iconView);
        statusActions.Controls.Add(detailsView);
        status.Controls.Add(statusActions, 2, 0);

        var root = new TableLayoutPanel
        {
            BackColor = ModernPalette.Surface,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 5
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.Controls.Add(titleBar, 0, 0);
        root.Controls.Add(navigationRow, 0, 1);
        root.Controls.Add(commandBar, 0, 2);
        root.Controls.Add(_contentLayout, 0, 3);
        root.Controls.Add(status, 0, 4);
        Controls.Add(root);
    }

    private void ResizeNavigationButtons()
    {
        var width = Math.Max(
            ScaleMetric(120),
            _navigationPane.ClientSize.Width -
            (_navigationPane.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0) -
            _navigationPane.Padding.Horizontal -
            ScaleMetric(8));
        foreach (Control control in _navigationPane.Controls)
        {
            control.Width = width;
            if (control is TreeView)
            {
                control.Height = Math.Max(ScaleMetric(180), _navigationPane.ClientSize.Height - ScaleMetric(24));
            }
        }
    }

    private void ResizeNameColumn()
    {
        if (_fileList.View != View.Details || _fileList.Columns.Count < 4)
        {
            return;
        }

        var available = _fileList.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - ScaleMetric(8);
        var modifiedWidth = Math.Max(ScaleMetric(190), TextRenderer.MeasureText("22/10/2026 12:59 PM", _fileList.Font).Width + ScaleMetric(20));
        var typeWidth = ScaleMetric(140);
        var sizeWidth = ScaleMetric(100);
        _fileList.Columns[0].Width = Math.Max(ScaleMetric(240), available - modifiedWidth - typeWidth - sizeWidth);
        _fileList.Columns[1].Width = modifiedWidth;
        _fileList.Columns[2].Width = typeWidth;
        _fileList.Columns[3].Width = sizeWidth;
    }

    private static Panel CreateSeparator() => new()
    {
        BackColor = ModernPalette.Border,
        Height = 24,
        Margin = new Padding(4, 10, 4, 8),
        Width = 1
    };

    private int ScaleMetric(int value) => _layoutReady ? LogicalToDeviceUnits(value) : value;

    protected override void OnDpiChanged(DpiChangedEventArgs eventArgs)
    {
        base.OnDpiChanged(eventArgs);
        if (IsHandleCreated)
        {
            BeginInvoke(UpdateDpiResources);
        }
    }

    private void UpdateDpiResources()
    {
        var iconSize = LogicalToDeviceUnits(24);
        if (_smallImages.ImageSize.Width != iconSize)
        {
            _smallImages.Images.Clear();
            _smallImages.ImageSize = new Size(iconSize, iconSize);
            foreach (var pair in _fileIconSources)
            {
                _smallImages.Images.Add(pair.Key, pair.Value);
            }
        }

        ResizeNavigationButtons();
        ResizeNameColumn();
        ResizeTabs();
    }
}
