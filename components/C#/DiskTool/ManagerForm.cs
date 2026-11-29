using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GeckoFE;

/// <summary>
/// Disk Tool: lists every disk, keeps unmounted disks offline and read-only, lets the
/// examiner mount disks, and holds that protection for the whole session (desktop, FTK Imager and
/// Disk Imager all run under its monitoring).
/// </summary>
internal sealed partial class ManagerForm : Form
{
	private const string Instructions =
		"Review the disks below, then right-click a disk to mount as required. " +
		"Click the question mark icon or press F1 for help.";

	private const int MonitorIntervalMilliseconds = 5000;

	private static readonly TimeSpan FlatBeginWait = TimeSpan.FromSeconds(10);

	private readonly DataGridView grid = new DataGridView();

	private readonly Label status = new Label { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right };

	private readonly Label tpm = new Label { AutoSize = true, Text = "Loading...", ForeColor = Ui.Accent, Margin = Padding.Empty };

	/// <summary>The disk actions, shown when the examiner right-clicks a disk (or presses the menu key).</summary>
	private readonly ContextMenuStrip diskMenu = new ContextMenuStrip();

	private readonly List<ToolStripMenuItem> mountItems = new List<ToolStripMenuItem>();

	private readonly ToolStripMenuItem details;

	private readonly ToolStripMenuItem recheck;

	private readonly Button refresh;

	private readonly Button loadDriver;

	private readonly Button continueButton;

	private readonly Button shutDown;

	private readonly SemaphoreSlim operation = new SemaphoreSlim(1, 1);

	private readonly System.Windows.Forms.Timer monitor = new System.Windows.Forms.Timer { Interval = MonitorIntervalMilliseconds };

	/// <summary>Disk access for the session; the disk checks use their own, so a slow disk never delays a guard check.</summary>
	private readonly DiskService storage = new DiskService();

	private readonly DiskChecker checker = new DiskChecker();

	private readonly DesktopHost desktop;

	private readonly bool preview;

	private DiskSession session;

	private bool busy;

	private bool ending;

	private Process externalTool;

	public ManagerForm(bool preview = false)
	{
		this.preview = preview;
		desktop = new DesktopHost(message => OnUi(() => { SetStatus(message, problem: true); Show(); }));
		SuspendLayout();
		Ui.Prepare(this, "Disk Tool");
		StartPosition = FormStartPosition.CenterScreen;

		ConfigureGrid();
		ToolStripMenuItem mountReadOnly = new ToolStripMenuItem("Mount read only", null, async (s, e) => await Mount(writableAccess: false));
		ToolStripMenuItem mountWritable = new ToolStripMenuItem("Mount read/write", null, async (s, e) => await Mount(writableAccess: true)) { ForeColor = Ui.Danger };
		ToolStripMenuItem dismount = new ToolStripMenuItem("Dismount", null, async (s, e) => await Dismount());
		mountItems.AddRange(new[] { mountReadOnly, mountWritable, dismount });
		details = new ToolStripMenuItem("Disk details", null, (s, e) => ShowDetails());
		recheck = new ToolStripMenuItem("Re-check disk", null, (s, e) => Recheck());
		diskMenu.Font = Ui.Font;
		diskMenu.Items.AddRange(new ToolStripItem[] { mountReadOnly, mountWritable, dismount, new ToolStripSeparator(), details, recheck });
		refresh = Ui.Button("Refresh", async (s, e) => await RefreshDisks());
		loadDriver = Ui.Button("Load driver", async (s, e) => await LoadDrivers());
		continueButton = Ui.Button("Continue to desktop", async (s, e) => await CloseToDesktop(), Ui.Accent);
		shutDown = Ui.Button("Shut down", (s, e) => ShutDownClicked());

		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(16) };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.Controls.Add(new Label { Text = Instructions, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, HelpAccess.TextMargin, 2) }, 0, 0);
		layout.Controls.Add(Ui.Divider(), 0, 1);
		layout.Controls.Add(TpmPanel(), 0, 2);
		layout.Controls.Add(grid, 0, 3);
		SetStatus("Loading disks...");
		status.Margin = new Padding(0, 10, 0, 10);
		layout.Controls.Add(status, 0, 4);
		layout.Controls.Add(ButtonBar(), 0, 5);
		Controls.Add(layout);
		HelpAccess.Attach(this, HelpSections.DiskTool);
		ResumeLayout(performLayout: false);

		monitor.Tick += async (s, e) => await MonitorProtection();
		checker.Changed += (s, e) => OnUi(Populate);
		FormClosing += async (s, e) =>
		{
			if (!ending)
			{
				e.Cancel = true;
				await CloseToDesktop();
			}
		};
		if (!preview)
		{
			Shown += async (s, e) =>
			{
				StartPipeServer();
				ShowTpm();
				// A storage controller Windows PE left without the image's driver gets it now, before the
				// first refresh protects and lists the disks (see StartupDrivers).
				SetStatus("Checking storage controllers...");
				List<DriverLoadResult> loaded = await Task.Run(StartupDrivers.LoadForControllersWithoutDriver);
				if (loaded.Count > 0)
				{
					// Give Windows a moment to enumerate disks behind a newly loaded storage driver.
					await Task.Delay(500);
				}
				// Controllers, drivers and problem devices go into GeckoFE.log for diagnosis (see Help).
				HardwareReport.LogInBackground("startup");
				await RefreshDisks();
				if (loaded.Any(r => !r.Loaded))
				{
					SetStatus("A storage driver from this image did not load at start-up, so an internal disk may be missing: " +
						"use Load driver, and see GeckoFE.log for drvload's words.", problem: true);
				}
			};
		}
		UpdateButtons();
	}

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		Rectangle area = Screen.FromControl(this).WorkingArea;
		// Window sizes are set after DPI scaling; see Ui.SizeDialog.
		MinimumSize = new Size(Ui.Px(this, 760), Ui.Px(this, 720));
		SizeButtons();
		Size = new Size(Math.Max(MinimumSize.Width, area.Width * 4 / 5), Math.Max(MinimumSize.Height, area.Height * 4 / 5));
		Ui.FitToScreen(this);
		CenterToScreen();
	}

	private void ConfigureGrid()
	{
		grid.Dock = DockStyle.Fill;
		grid.ReadOnly = true;
		grid.AllowUserToAddRows = false;
		grid.AllowUserToDeleteRows = false;
		grid.AllowUserToResizeRows = false;
		grid.MultiSelect = true;
		grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
		grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
		grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
		grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
		grid.RowHeadersVisible = false;
		// No hover pop-ups over the disks: Disk details (right-click) shows the full information.
		grid.ShowCellToolTips = false;
		grid.BackgroundColor = Color.White;
		grid.DefaultCellStyle.Padding = new Padding(4);
		foreach ((string name, float weight) in new[] { ("Disk", 34f), ("Model", 135f), ("Serial", 115f), ("Bus", 50f), ("Size", 60f), ("Access", 115f), ("Encryption", 70f), ("Hidden", 50f), ("Health", 75f), ("Volumes", 75f) })
		{
			grid.Columns.Add(name, name);
			grid.Columns[name].FillWeight = weight;
		}
		grid.SelectionChanged += (s, e) => UpdateButtons();
		// A right-click selects the disk under the pointer, unless it is already part of a multiple
		// selection (so several disks can still be mounted together), then opens the disk menu.
		grid.CellMouseDown += (s, e) =>
		{
			if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && !grid.Rows[e.RowIndex].Selected)
			{
				grid.ClearSelection();
				grid.Rows[e.RowIndex].Selected = true;
				grid.CurrentCell = grid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
			}
		};
		grid.ContextMenuStrip = diskMenu;
		diskMenu.Opening += (s, e) =>
		{
			UpdateButtons();
			e.Cancel = SelectedDisks().Count == 0;
		};
	}

	/// <summary>Sizes the buttons to their text, so they fit on one line at the usual window width at any DPI.</summary>
	private void SizeButtons()
	{
		foreach (Button button in new[] { refresh, loadDriver, shutDown, continueButton })
		{
			button.AutoSize = false;
			button.MinimumSize = Size.Empty;
			button.Size = new Size(Math.Max(Ui.Px(this, 96), TextRenderer.MeasureText(button.Text, button.Font).Width + Ui.Px(this, 28)), Ui.Px(this, 36));
		}
	}

	/// <summary>Refresh and Load driver at the bottom left; Shut down and Continue to desktop at the bottom right.</summary>
	private Control ButtonBar()
	{
		TableLayoutPanel bar = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 5, Margin = Padding.Empty };
		bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		bar.Controls.Add(refresh, 0, 0);
		bar.Controls.Add(loadDriver, 1, 0);
		bar.Controls.Add(shutDown, 3, 0);
		continueButton.Margin = Padding.Empty;
		bar.Controls.Add(continueButton, 4, 0);
		return bar;
	}

	private Control TpmPanel()
	{
		FlowLayoutPanel tpmPanel = new FlowLayoutPanel
		{
			AutoSize = true,
			AutoSizeMode = AutoSizeMode.GrowAndShrink,
			Dock = DockStyle.Fill,
			BorderStyle = BorderStyle.FixedSingle,
			BackColor = Color.FromArgb(240, 246, 252),
			Padding = new Padding(10),
			Margin = new Padding(0, 0, 0, 10)
		};
		tpmPanel.Controls.Add(new Label { Text = "Detected TPM Type:", AutoSize = true, Font = new Font(Ui.Font, FontStyle.Bold), ForeColor = Color.Black, Margin = new Padding(0, 0, 4, 0) });
		tpmPanel.Controls.Add(tpm);
		return tpmPanel;
	}

	private void SetStatus(string text, bool problem = false) => Ui.ShowStatus(status, text, problem);

	/// <summary>Runs an action on the UI thread from any thread; ignored once the form is gone.</summary>
	private void OnUi(Action action)
	{
		if (IsHandleCreated && !IsDisposed)
		{
			BeginInvoke(action);
		}
	}

	private void ShowTpm()
	{
		Task.Run(() => TpmInfo.Current.Summary).ContinueWith(t => OnUi(() => tpm.Text = t.Result), TaskScheduler.Default);
	}

	private List<Disk> SelectedDisks()
	{
		if (session == null)
		{
			return new List<Disk>();
		}
		List<Disk> disks = session.Disks;
		return grid.SelectedRows.Cast<DataGridViewRow>()
			.Where(row => row.Tag is int)
			.Select(row => disks.Find(d => d.Number == (int)row.Tag))
			.Where(d => d != null)
			.OrderBy(d => d.Number)
			.ToList();
	}

	private List<Disk> SelectedManageableDisks()
	{
		RequireSession();
		List<Disk> selected = SelectedDisks();
		Require.That(selected.Count > 0 && selected.All(d => d.Known && !d.NoMedia && d.Number != session.BootNumber), "Select available non-boot disks.");
		return selected;
	}

	private void RequireSession()
	{
		Require.That(session != null, "Disk inventory is unavailable. Load the required driver, then refresh disks.");
		Require.That(!DriverLoader.Incomplete, "A driver install has not completed. Reboot before continuing.");
	}

	private void UpdateButtons()
	{
		bool idle = !busy && !DriverLoader.Incomplete;
		List<Disk> selected = SelectedDisks();
		bool manageable = idle && selected.Count > 0 && selected.All(d => d.Known && !d.NoMedia && d.Number != session.BootNumber);
		foreach (ToolStripMenuItem item in mountItems)
		{
			item.Enabled = manageable;
		}
		details.Enabled = selected.Count == 1;
		recheck.Enabled = idle && selected.Count == 1 && selected[0].Known && !selected[0].NoMedia && selected[0].Number != session.BootNumber;
		refresh.Enabled = idle;
		loadDriver.Enabled = idle;
		continueButton.Enabled = desktop.Running || (idle && session != null);
		shutDown.Enabled = !busy; // also when disks or drivers have failed: this is the way out
	}

	private void SetBusy(bool value)
	{
		busy = value;
		if (busy)
		{
			monitor.Stop();
		}
		else if (session != null && !ending)
		{
			monitor.Start();
		}
		UpdateButtons();
	}

	/// <summary>Runs a disk operation off the UI thread, then refreshes the inventory and protection.</summary>
	private async Task Work(Action action, string success, bool refreshAfter = true)
	{
		Require.That(!busy, "A tool or disk operation is running.");
		SetBusy(true);
		SetStatus("Working...");
		await operation.WaitAsync();
		try
		{
			await Task.Run(action);
			if (refreshAfter && session != null)
			{
				await Task.Run(() => session.Refresh(protectNew: true));
			}
			SetStatus(success);
		}
		catch (Exception failure)
		{
			if (session != null)
			{
				try
				{
					await Task.Run(() => session.Refresh(protectNew: false));
				}
				catch (Exception refreshFailure)
				{
					Log.Error("Manager", "Inventory refresh after a failed operation also failed.", refreshFailure);
				}
			}
			Fail(failure);
		}
		finally
		{
			operation.Release();
			SetBusy(false);
			Populate();
		}
	}

	private async Task Run(Func<Task> action)
	{
		try
		{
			await action();
		}
		catch (Exception ex)
		{
			Fail(ex);
		}
	}

	private void Fail(Exception ex)
	{
		Log.Error("Manager", "Operation failed.", ex);
		string firstLine = ex.Message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? ex.Message;
		SetStatus("Operation stopped: " + (firstLine.Length > 250 ? firstLine.Substring(0, 250) + "..." : firstLine), problem: true);
		MessageBox.Show(this, ex.Message, "GeckoFE - operation stopped", MessageBoxButtons.OK, MessageBoxIcon.Error);
	}

	private Task RefreshDisks() => Run(() => Work(() =>
	{
		VerifyBootDefaults();
		session ??= new DiskSession(storage);
		session.Refresh(protectNew: true);
	}, "Disks checked. Mount disks as needed, then choose Continue to desktop.", refreshAfter: false));

	private Task Mount(bool writableAccess) => Run(async () =>
	{
		List<Disk> selected = SelectedManageableDisks();
		if (writableAccess && !selected.All(ConfirmWrites))
		{
			return;
		}
		await Work(() =>
		{
			foreach (Disk disk in selected)
			{
				session.MountAccess(disk, writableAccess);
			}
		}, writableAccess ? "Selected disks mounted read/write." : "Selected disks mounted read-only.");
	});

	private bool ConfirmWrites(Disk disk)
	{
		return WriteConfirm.Ask(this, disk);
	}

	private Task Dismount() => Run(() =>
	{
		List<Disk> selected = SelectedManageableDisks();
		return Work(() =>
		{
			foreach (Disk disk in selected)
			{
				session.DismountAccess(disk);
			}
		}, "Selected disks are offline and read-only.");
	});

	private void ShowDetails()
	{
		List<Disk> selected = SelectedDisks();
		if (selected.Count != 1)
		{
			return;
		}
		Disk disk = selected[0];
		DiskChecks checks = checker.Get(disk);
		MessageBox.Show(this, disk.Description +
			"\nCapacity: " + (disk.Size > 0 || disk.NoMedia ? disk.Size.ToString("N0") + " bytes" : "Unknown (inspection incomplete)") +
			"\nBus: " + disk.Bus +
			"\nAccess: " + disk.AccessText +
			"\n\n" + (checks == null ? "Not checked." : checks.DetailText) +
			(checks != null && checks.HealthConcern ? "\n\nThe disk reports damage: image it with the Retry read policy." : "") +
			(disk.Error == "" ? "" : "\n\n" + disk.Error), "Disk details");
	}

	private void Recheck()
	{
		List<Disk> selected = SelectedDisks();
		if (selected.Count == 1 && session != null)
		{
			checker.Recheck(selected[0], session.BootNumber);
			Populate();
		}
	}

	private Task LoadDrivers() => Run(async () =>
	{
		Require.That(!busy && !DriverLoader.Incomplete, "Another operation is running.");
		string[] infs = InfPicker.Choose(this, "Load driver", "Load",
			"Drivers load into this boot session only. Keep each INF with its .sys and .cat files.");
		if (infs.Length == 0)
		{
			return;
		}
		// A driver that does not load is a result, not an error: the results window is the one place
		// its outcome is shown. Only an unexpected fault (drvload could not start) stops this step.
		List<DriverLoadResult> results = new List<DriverLoadResult>();
		await Work(() =>
		{
			foreach (string inf in infs)
			{
				results.Add(DriverLoader.Load(inf));
				if (DriverLoader.Incomplete)
				{
					break;
				}
			}
		}, "Driver loading finished.", refreshAfter: false);
		if (results.Count == 0)
		{
			return;
		}
		DriverResultsWindow.ShowResults(this, results);
		// Then protect and list any disk the drivers revealed; a problem here is reported as its own error.
		bool refreshed = false;
		await Work(() =>
		{
			// Give Windows a moment to enumerate disks behind a newly loaded storage driver.
			Thread.Sleep(500);
			session ??= new DiskSession(storage);
			session.Refresh(protectNew: true);
			refreshed = true;
		}, "Drivers loaded. Disk inventory and protection refreshed.", refreshAfter: false);
		// Record which controllers and devices the new drivers bound to, or still have problems.
		HardwareReport.LogInBackground("after Load driver");
		if (refreshed && results.Any(r => !r.Loaded))
		{
			SetStatus(DriverResultsWindow.Summary(results) + " The results window listed why. Disk inventory and protection refreshed.", problem: true);
		}
	});

	private async Task CloseToDesktop()
	{
		if (desktop.Running)
		{
			Hide();
			return;
		}
		if (busy)
		{
			SetStatus("Wait for disk setup to finish before opening the desktop.");
			return;
		}
		await Run(() => Work(() =>
		{
			RequireSession();
			VerifyBootDefaults();
			session.CheckAll();
			desktop.Start();
		}, "Protection monitoring remains active.", refreshAfter: false));
		if (desktop.Running)
		{
			Hide();
		}
	}

	private async Task MonitorProtection()
	{
		if (session == null || busy || !operation.Wait(0))
		{
			return;
		}
		monitor.Stop();
		try
		{
			await Task.Run(() => session.CheckAll());
		}
		catch (InvalidOperationException ex)
		{
			SetStatus("Protection check: " + ex.Message, problem: true);
		}
		catch (Win32Exception ex)
		{
			SetStatus("Protection check: " + ex.Message, problem: true);
		}
		finally
		{
			operation.Release();
			if (!ending && !busy)
			{
				monitor.Start();
			}
			UpdateButtons();
		}
	}

	private void Populate()
	{
		if (session == null)
		{
			return;
		}
		int[] selected = SelectedDisks().Select(d => d.Number).ToArray();
		List<Disk> disks = session.Disks;
		grid.Rows.Clear();
		foreach (Disk disk in disks)
		{
			bool boot = disk.Number == session.BootNumber;
			string model = boot ? "GeckoFE USB (" + (string.IsNullOrWhiteSpace(disk.Model) ? "Unknown model" : disk.Model) + ")" : disk.Model;
			DiskChecks checks = boot ? null : checker.Get(disk);
			int index = grid.Rows.Add(disk.Number, model, disk.Serial, string.IsNullOrWhiteSpace(disk.Bus) ? "Unknown" : disk.Bus,
				disk.CapacityText, disk.AccessText, checks?.Encryption ?? "", checks?.Hidden ?? "", checks?.Health ?? "", string.Join(" ", disk.Volumes));
			DataGridViewRow row = grid.Rows[index];
			row.Tag = disk.Number;
			if (checks != null)
			{
				// Hidden sectors and a damaged disk change how the disk should be imaged: show them.
				Color warn = Color.FromArgb(157, 93, 0);
				if (checks.HiddenFound || checks.Hidden == "Unknown")
				{
					row.Cells[7].Style.ForeColor = warn;
				}
				if (checks.HealthConcern)
				{
					row.Cells[8].Style.ForeColor = checks.Health == "Failing" ? Ui.Danger : warn;
				}
			}
			if (boot)
			{
				row.DefaultCellStyle.ForeColor = SystemColors.GrayText;
				row.DefaultCellStyle.SelectionForeColor = SystemColors.GrayText;
				row.DefaultCellStyle.SelectionBackColor = SystemColors.Control;
			}
			else if (!disk.Known)
			{
				row.DefaultCellStyle.ForeColor = Ui.Danger;
			}
			else if (!disk.NoMedia && disk.ReadOnly == false)
			{
				// The one state that lets a disk be changed: make it obvious at a glance.
				row.Cells[5].Style.ForeColor = Ui.Danger;
			}
		}
		grid.ClearSelection();
		foreach (DataGridViewRow row in grid.Rows)
		{
			row.Selected = selected.Contains((int)row.Tag);
		}
		checker.CheckNew(disks, session.BootNumber);
		UpdateButtons();
	}

	private static void VerifyBootDefaults()
	{
		using RegistryKey partmgr = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\partmgr\Parameters");
		using RegistryKey mountmgr = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mountmgr");
		Require.That(partmgr != null && Convert.ToInt32(partmgr.GetValue("SanPolicy", -1)) == 3 &&
			mountmgr != null && Convert.ToInt32(mountmgr.GetValue("NoAutoMount", -1)) == 1,
			"Boot SAN/automount defaults do not match the forensic configuration.");
	}

	/// <summary>Runs FTK Imager with disk access locked, and stops it if protection changes.</summary>
	internal async Task Launch()
	{
		RequireSession();
		string path = Paths.FtkImager;
		Require.That(File.Exists(path), "Requested imaging tool is unavailable: " + path);
		Require.That(!busy, "A tool or disk operation is already running.");
		SetBusy(true);
		SetStatus("Forensic tool is open. Close it before changing disk access.");
		await operation.WaitAsync();
		try
		{
			VerifyBootDefaults();
			await Task.Run(() => session.CheckAll());
			bool arrivals = await Task.Run(() => RunMonitored(path));
			SetStatus(arrivals
				? "FTK Imager closed. A disk was connected while it was open: press Refresh to list it."
				: "FTK Imager closed. Keep its own verification reports.");
		}
		catch (Exception ex)
		{
			Fail(ex);
		}
		finally
		{
			externalTool?.Dispose();
			externalTool = null;
			operation.Release();
			SetBusy(false);
		}
	}

	/// <summary>
	/// Runs the tool, checking protection every 2 seconds. A disk connected meanwhile arrives offline and
	/// read-only, so it is allowed; any other change closes the tool. Returns whether a disk was connected.
	/// </summary>
	private bool RunMonitored(string path)
	{
		using (Power.PreventSleep())
		{
			externalTool = Process.Start(new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = false });
			while (!externalTool.WaitForExit(2000))
			{
				try
				{
					session.CheckAll(allowArrivals: true);
				}
				catch (InvalidOperationException ex)
				{
					// Ask the tool to close; it keeps disk access locked until it actually exits.
					externalTool.CloseMainWindow();
					OnUi(() => SetStatus("Closing FTK Imager. " + ex.Message, problem: true));
					externalTool.WaitForExit();
					throw new InvalidOperationException("A disk was removed or its protection changed, so FTK Imager was closed. " + ex.Message + " Then reopen FTK Imager.", ex);
				}
			}
			session.CheckAll(allowArrivals: true);
			Require.That(externalTool.ExitCode == 0, "Tool exited with code " + externalTool.ExitCode + ". Check its report.");
			try
			{
				session.CheckAll();
				return false;
			}
			catch (InvalidOperationException)
			{
				return true; // only a newly connected disk can fail here, as the check above passed
			}
		}
	}

	private void ShutDownClicked()
	{
		try
		{
			Shutdown();
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
		{
			Fail(ex);
		}
	}

	private void Shutdown()
	{
		Require.That(!busy, "Finish the current tool or disk operation before shutdown.");
		if (MessageBox.Show(this, "Shut down GeckoFE?", "Shut down", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
		{
			return;
		}
		ending = true;
		monitor.Stop();
		desktop.Stop();
		// No console window: the examiner sees only the screen go off.
		using Process power = Process.Start(new ProcessStartInfo(Paths.Wpeutil, "Shutdown") { UseShellExecute = false, CreateNoWindow = true });
	}

	/// <summary>Renders the window with synthetic disks to a PNG; no disk is queried or changed.</summary>
	public void RenderPreview(string path, Size? size = null)
	{
		tpm.Text = "Firmware 2.0 (MSFT 6.4.1.390)";
		grid.Rows.Add(0, "WD PC SN5000S SDEPMSJ-1T00", "SOURCE-001", "NVMe", "953.9 GiB", "Read-only / offline", "BitLocker", "n/a", "OK", "");
		grid.Rows.Add(1, "GeckoFE USB (Kingston DataTraveler)", "BOOT-001", "USB", "57.7 GiB", "Read/write / mounted", "", "", "", "C:\\");
		grid.Rows.Add(2, "Samsung Portable SSD T5", "OUTPUT-001", "USB", "931.5 GiB", "Read/write / mounted", "None", "None", "OK", "D:\\");
		grid.Rows.Add(3, "Kingston DataTraveler Max", "SOURCE-002", "USB", "238.5 GiB", "Read-only / mounted", "BitLocker", "n/a", "Unavailable", "E:\\");
		grid.Rows[2].Cells[5].Style.ForeColor = Ui.Danger;
		SetStatus("Preview only. No disks queried or changed.");
		Opacity = 0;
		ShowInTaskbar = false;
		Show();
		if (size != null)
		{
			Size = size.Value;
		}
		refresh.Enabled = true;
		loadDriver.Enabled = true;
		Application.DoEvents();
		using (Bitmap bitmap = new Bitmap(Width, Height))
		{
			DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
			HelpAccess.DrawOnPreview(this, bitmap);
			bitmap.Save(path, ImageFormat.Png);
		}
		Hide();
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			monitor.Dispose();
			storage.Dispose();
			operation.Dispose();
			grid.Dispose();
		}
		base.Dispose(disposing);
	}
}
