using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// GeckoFE Builder's build wizard: 1 checks this computer, 2 adds extra drivers, 3 chooses FTK Imager
/// copies (extras\), 4 runs the build with step-by-step progress and Cancel, 5 writes the build to a
/// USB disk. Back and Next move between the pages; the result of a build or a write is shown in the page.
/// </summary>
internal sealed class BuilderForm : Form
{
	private static readonly Color Passed = Color.FromArgb(16, 124, 16);

	private static readonly Color Warning = Color.FromArgb(157, 93, 0);

	internal static readonly string[] StepNames = { "Prerequisites", "Drivers", "FTK Imager", "Build", "Write to USB" };

	private static readonly string[] Headings =
	{
		"Step 1 of 5: Prerequisites",
		"Step 2 of 5: Extra drivers (optional)",
		"Step 3 of 5: FTK Imager (optional)",
		"Step 4 of 5: Build",
		"Step 5 of 5: Write to USB"
	};

	private static readonly string[] Intros =
	{
		"GeckoFE Builder has several prerequisites that must be available on this computer before it can build GeckoFE. Please resolve any failing prerequisites before a build can continue.",
		"Add drivers that GeckoFE does not support as standard.",
		"To use a different FTK Imager version, install it on this computer first, then choose its installed folder (in C:\\Program Files\\AccessData or C:\\Program Files\\Exterro).",
		"Builds the GeckoFE image from your selections.",
		null
	};

	private readonly BuilderFolder builder;

	private readonly TableLayoutPanel checkRows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };

	private readonly ListView drivers = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };

	private readonly TableLayoutPanel ftkRows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };

	// The build's steps, one row each: a mark, the step and its result. A table, not a list, so a
	// long result wraps to the window's width instead of running past the edge.
	private readonly Panel steps = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window };

	private readonly TableLayoutPanel stepRows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(4) };

	private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1 };

	internal readonly Label status = new WrapLabel { Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6) };

	private readonly TextBox details = new TextBox
	{
		// Long build lines wrap to the box's width rather than running off to the right.
		Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, Visible = false, Font = new Font("Consolas", 9f)
	};

	private readonly CheckBox showDetails = new CheckBox { Text = "Show details", AutoSize = true, Anchor = AnchorStyles.Right };

	private readonly Panel buildArea = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };

	internal readonly Label buildSummary = new WrapLabel { Margin = new Padding(0, 0, 0, 8) };

	private readonly FlowLayoutPanel stepBar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };

	private readonly Label heading = new Label { AutoSize = true, Font = new Font(Ui.Font.FontFamily, Ui.Font.Size * 1.25f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 4) };

	private readonly Label intro = new WrapLabel { Margin = new Padding(0, 0, 0, 10) };

	private readonly Control[] pages = new Control[5];

	internal readonly UsbPage usbPage;

	private readonly Button build;

	private readonly Button cancel;

	private readonly Button addDrivers;

	private readonly Button removeDrivers;

	private readonly Button back;

	private readonly Button next;

	private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 1000 };

	private readonly ToolTip recheckTips = new ToolTip();

	private readonly Stopwatch elapsed = new Stopwatch();

	private List<Check> checks = new List<Check>();

	private BuildRunner runner;

	internal BuildOutput output;

	private Task cancelling;

	/// <summary>The build's result block (green or red), or null before a build ends.</summary>
	private Control result;

	/// <summary>The page shown, 0 to 4.</summary>
	internal int Page { get; private set; }

	/// <summary>True once drivers or FTK Imager changed since the last build, so the builder's existing build is out of date.</summary>
	private bool extrasChanged;

	/// <summary>Close was pressed during a USB write: close once the write has stopped.</summary>
	private bool closeAfterWrite;

	/// <summary>True while files are copied or a build runs; the additions, Build and the page buttons are locked.</summary>
	private bool busy;

	public BuilderForm(BuilderFolder builder)
	{
		this.builder = builder;
		SuspendLayout();
		Ui.Prepare(this, "GeckoFE Builder");
		Ui.SizeDialog(this, 840, 620, 680, 520);

		// Page 1: prerequisites (mark, detail, Download link, recheck button)
		checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		Panel computer = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
		computer.Controls.Add(checkRows);
		pages[0] = computer;

		// Page 2: extra drivers
		drivers.Columns.Add("Extra driver (extras\\drivers)");
		drivers.Columns.Add("Class");
		drivers.Columns.Add("Version");
		drivers.Columns.Add("Provider");
		addDrivers = Ui.Button("Add drivers...", (s, e) => AddDrivers());
		removeDrivers = Ui.Button("Remove", (s, e) => RemoveDrivers());
		FlowLayoutPanel driverButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
		addDrivers.Margin = removeDrivers.Margin = new Padding(0, 0, 0, 6);
		driverButtons.Controls.AddRange(new Control[] { addDrivers, removeDrivers });
		drivers.SelectedIndexChanged += (s, e) => UpdateButtons();
		TableLayoutPanel driverPage = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
		driverPage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		driverPage.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		driverPage.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		driverPage.Controls.Add(drivers, 0, 0);
		driverPage.Controls.Add(driverButtons, 1, 0);
		pages[1] = driverPage;

		// Page 3: FTK Imager
		ftkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		ftkRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		ftkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		ftkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		Panel ftk = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
		ftk.Controls.Add(ftkRows);
		pages[2] = ftk;

		// Page 4: build
		build = Ui.Button("Build", (s, e) => Build(), Ui.Accent);
		cancel = Ui.Button("Cancel", (s, e) => CancelBuild());
		// The full output replaces the step list (or the result) while ticked.
		showDetails.CheckedChanged += (s, e) => ShowBuildArea();
		TableLayoutPanel buildBar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Margin = Padding.Empty };
		buildBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		buildBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		buildBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		buildBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		progress.Margin = new Padding(8, 4, 8, 4);
		buildBar.Controls.Add(build, 0, 0);
		buildBar.Controls.Add(cancel, 1, 0);
		buildBar.Controls.Add(progress, 2, 0);
		buildBar.Controls.Add(showDetails, 3, 0);
		stepRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		stepRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
		stepRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
		steps.Controls.Add(stepRows);
		buildArea.Controls.Add(steps);
		buildArea.Controls.Add(details);
		TableLayoutPanel buildPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
		buildPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		buildPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		buildPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		buildPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		buildPanel.Controls.Add(buildSummary, 0, 0);
		buildPanel.Controls.Add(buildBar, 0, 1);
		buildPanel.Controls.Add(buildArea, 0, 2);
		buildPanel.Controls.Add(status, 0, 3);
		pages[3] = buildPanel;

		// Page 5: write to USB
		usbPage = new UsbPage(builder, this);
		usbPage.StateChanged += () =>
		{
			UpdateButtons();
			if (closeAfterWrite && !usbPage.Writing)
			{
				Close();
			}
		};
		pages[4] = usbPage;

		Panel host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
		foreach (Control content in pages)
		{
			content.Visible = false;
			host.Controls.Add(content);
		}

		back = Ui.Button("< Back", (s, e) => GoTo(Page - 1));
		next = Ui.Button("Next >", (s, e) => GoTo(Page + 1), Ui.Accent);
		Button close = Ui.Button("Close", (s, e) => Close());
		close.Margin = Padding.Empty;
		TableLayoutPanel nav = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = Padding.Empty };
		nav.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		nav.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		nav.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		nav.Controls.Add(back, 0, 0);
		nav.Controls.Add(next, 1, 0);
		nav.Controls.Add(close, 3, 0);

		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), ColumnCount = 1, RowCount = 7 };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.Controls.Add(stepBar, 0, 0);
		layout.Controls.Add(Ui.Divider(), 0, 1);
		layout.Controls.Add(heading, 0, 2);
		layout.Controls.Add(intro, 0, 3);
		layout.Controls.Add(host, 0, 4);
		layout.Controls.Add(Ui.Divider(), 0, 5);
		layout.Controls.Add(nav, 0, 6);
		Controls.Add(layout);

		clock.Tick += (s, e) => ShowProgress();
		FormClosing += OnClosing;
		ResumeLayout(performLayout: false);
	}

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		removeDrivers.MinimumSize = new Size(addDrivers.Width, addDrivers.Height);
		RunChecks();
		ShowExtras();
		GoTo(0);
	}

	/// <summary>Shows page <paramref name="number"/> (0 to 4) with its heading, the step bar and the buttons.</summary>
	internal void GoTo(int number)
	{
		Page = Math.Max(0, Math.Min(pages.Length - 1, number));
		for (int i = 0; i < pages.Length; i++)
		{
			pages[i].Visible = i == Page;
		}
		heading.Text = Headings[Page];
		intro.Text = Intros[Page] ?? "";
		intro.Visible = Intros[Page] != null;
		// Columns are sized when their page is shown, so the list has its real width.
		if (Page == 1)
		{
			SetColumns(drivers, 44, 18, 16, 22);
		}
		else if (Page == 3)
		{
			ShowBuildSummary();
		}
		else if (Page == 4)
		{
			usbPage.Activate();
		}
		ShowStepBar();
		UpdateButtons();
	}

	/// <summary>True when Next may leave page <paramref name="number"/>.</summary>
	internal bool CanLeave(int number) => number switch
	{
		0 => !checks.Any(c => c.State == CheckState.Failed),
		// A build exists and nothing has changed since it was made.
		3 => builder.HasMedia && !extrasChanged,
		4 => false,
		_ => true
	};

	/// <summary>True while a build, a file copy or a USB write runs: the pages cannot change.</summary>
	private bool Locked => busy || runner != null || usbPage.Writing;

	private void ShowStepBar()
	{
		stepBar.SuspendLayout();
		foreach (Control old in stepBar.Controls.Cast<Control>().ToArray())
		{
			old.Dispose();
		}
		for (int i = 0; i < StepNames.Length; i++)
		{
			int target = i;
			bool done = i < Page;
			Label step = new Label
			{
				Text = (done ? "\u2714 " : (i + 1) + "  ") + StepNames[i],
				AutoSize = true,
				Margin = new Padding(0, 4, 0, 4),
				Font = i == Page ? new Font(Ui.Font, FontStyle.Bold) : Ui.Font,
				ForeColor = i == Page ? Ui.Accent : done ? Passed : SystemColors.GrayText
			};
			// An earlier step can be opened again by clicking it.
			if (done && !Locked)
			{
				step.Cursor = Cursors.Hand;
				step.Click += (s, e) => GoTo(target);
			}
			stepBar.Controls.Add(step);
			if (i < StepNames.Length - 1)
			{
				stepBar.Controls.Add(new Label { Text = "\u203A", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 4, 10, 4) });
			}
		}
		stepBar.ResumeLayout();
	}

	/// <summary>Whether the builder already has a build, and whether it is out of date.</summary>
	private void ShowBuildSummary()
	{
		buildSummary.Text = !builder.HasMedia || runner != null || result != null ? ""
			: extrasChanged ? "Your changes are not in the existing build: press Build."
			: "A build already exists. Press Build to build again, or Next to write the existing build to USB.";
		buildSummary.Visible = buildSummary.Text.Length > 0;
		if (runner == null && result == null)
		{
			status.ForeColor = SystemColors.ControlText;
			status.Text = "Press Build to start.";
		}
	}

	/// <summary>The step list, the result, or the full output while Show details is ticked.</summary>
	private void ShowBuildArea()
	{
		details.Visible = showDetails.Checked;
		steps.Visible = !showDetails.Checked && result == null;
		if (result != null)
		{
			result.Visible = !showDetails.Checked;
		}
		if (details.Visible)
		{
			details.SelectionStart = details.TextLength;
			details.ScrollToCaret();
		}
	}

	private void SetResult(Control block)
	{
		if (result != null)
		{
			buildArea.Controls.Remove(result);
			result.Dispose();
		}
		result = block;
		if (block != null)
		{
			buildArea.Controls.Add(block);
			block.BringToFront();
		}
		ShowBuildArea();
	}

	private static void SetColumns(ListView list, params int[] percents)
	{
		int width = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
		if (width <= 0)
		{
			return;
		}
		for (int i = 0; i < percents.Length; i++)
		{
			list.Columns[i].Width = width * percents[i] / 100;
		}
	}

	/// <summary>A panel holding <paramref name="body"/> with a button at its top right.</summary>
	private void RunChecks()
	{
		checks = Prerequisites.Run(builder);
		ShowChecks();
	}

	/// <summary>The square recheck button beside a failed prerequisite: a circular arrow, with the tooltip "Recheck".</summary>
	private Button RecheckButton(Action recheck)
	{
		Button button = Ui.Button("", (s, e) => recheck());
		button.Font = new Font("Segoe MDL2 Assets", Ui.Font.Size);
		button.AccessibleName = "Recheck";
		// Clear Ui.Button's 120-pixel minimum first, or the size below is held at it.
		button.AutoSize = false;
		button.MinimumSize = Size.Empty;
		button.Size = new Size(36, 30);
		button.Margin = new Padding(8, 0, 0, 4);
		recheckTips.SetToolTip(button, "Recheck");
		return button;
	}

	/// <summary>Runs one prerequisite again when the user presses its recheck button; says so if it still fails.</summary>
	private void Recheck(string name)
	{
		Check again = Prerequisites.Recheck(builder, name);
		if (again.State == CheckState.Failed)
		{
			again = new Check
			{
				Name = again.Name, State = again.State, Link = again.Link, NeedsRestart = again.NeedsRestart,
				Detail = again.Detail + "  (Rechecked at " + DateTime.Now.ToString("HH:mm") + ": still failing.)"
			};
		}
		checks[checks.FindIndex(c => c.Name == name)] = again;
		Log.Info("Builder", "Prerequisite checked again: " + name + " - " + again.State);
		ShowChecks();
	}

	/// <summary>Shows given results (for the previews).</summary>
	internal void ShowChecks(List<Check> sample)
	{
		checks = sample;
		ShowChecks();
	}

	private void ShowChecks()
	{
		checkRows.SuspendLayout();
		foreach (Control old in checkRows.Controls.Cast<Control>().ToArray())
		{
			old.Dispose();
		}
		checkRows.RowStyles.Clear();
		int row = 0;
		foreach (Check check in checks)
		{
			(string glyph, Color colour) = check.State switch
			{
				CheckState.Passed => ("\u2714", Passed),
				CheckState.Warning => ("!", Warning),
				_ => ("\u2716", Ui.Danger)
			};
			checkRows.Controls.Add(new Label { Text = glyph, ForeColor = colour, AutoSize = true, Font = new Font("Segoe UI Symbol", Ui.Font.Size), Margin = new Padding(0, 2, 8, 2) }, 0, row);
			checkRows.Controls.Add(new WrapLabel { Text = check.Name + ":  " + check.Detail, Margin = new Padding(0, 3, 8, 3) }, 1, row);
			if (check.Link != null)
			{
				LinkLabel link = new LinkLabel { Text = "Download", AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
				string target = check.Link;
				link.LinkClicked += (s, e) => Open(target);
				checkRows.Controls.Add(link, 2, row);
			}
			// Every missing prerequisite can be checked again, except administrator rights (reopen the Builder).
			if (check.State == CheckState.Failed && !check.NeedsRestart)
			{
				string name = check.Name;
				checkRows.Controls.Add(Scaled(RecheckButton(() => Recheck(name))), 3, row);
			}
			row++;
		}
		checkRows.ResumeLayout();
		UpdateButtons();
	}

	private void ShowExtras()
	{
		drivers.BeginUpdate();
		drivers.Items.Clear();
		foreach (InfInfo inf in builder.Drivers())
		{
			drivers.Items.Add(new ListViewItem(new[] { inf.Relative, inf.Class, inf.Version, inf.Provider }) { Tag = inf, ToolTipText = inf.Path });
		}
		drivers.EndUpdate();

		ftkRows.SuspendLayout();
		ftkRows.Controls.Clear();
		int row = 0;
		foreach (FtkChoice ftk in builder.FtkImagers())
		{
			string name = ftk.Name;
			ftkRows.Controls.Add(new Label { Text = "Using " + name + " version:", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font(Ui.Font, FontStyle.Bold), Margin = new Padding(0, 0, 8, 0) }, 0, row);
			ftkRows.Controls.Add(new Label
			{
				Text = ftk.ReplacementVersion == null ? ftk.StandardVersion + " (default)" : ftk.ReplacementVersion + " (replacement)",
				AutoSize = true, Anchor = AnchorStyles.Left
			}, 1, row);
			Button choose = Ui.Button("Choose folder...", (s, e) => ChooseFtk(name));
			Button standard = Ui.Button("Use default", (s, e) => ClearFtk(name));
			choose.Margin = standard.Margin = new Padding(8, 3, 0, 3);
			// "Use default" applies only when there is a replacement copy to remove.
			standard.Tag = ftk.ReplacementVersion != null;
			ftkRows.Controls.Add(Scaled(choose), 2, row);
			ftkRows.Controls.Add(Scaled(standard), 3, row);
			row++;
		}
		ftkRows.ResumeLayout();
		UpdateButtons();
	}

	/// <summary>A control made after the window has opened misses its DPI scaling: scale it here.</summary>
	private Control Scaled(Control control)
	{
		if (IsHandleCreated)
		{
			float factor = Ui.Px(this, 1000) / 1000f;
			control.Scale(new SizeF(factor, factor));
		}
		return control;
	}

	private void UpdateButtons()
	{
		if (back == null)
		{
			return;
		}
		bool ready = !checks.Any(c => c.State == CheckState.Failed);
		build.Enabled = !busy && ready;
		cancel.Enabled = runner != null && cancelling == null;
		addDrivers.Enabled = !busy;
		removeDrivers.Enabled = !busy && drivers.SelectedItems.Count > 0;
		foreach (Button button in ftkRows.Controls.OfType<Button>())
		{
			button.Enabled = !busy && (button.Tag is not bool hasSiteCopy || hasSiteCopy);
		}
		back.Enabled = !Locked && Page > 0;
		next.Visible = Page < pages.Length - 1;
		next.Enabled = !Locked && CanLeave(Page);
		ShowStepBar();
	}

	/// <summary>Records that the additions changed, so the builder's existing build is out of date.</summary>
	private void ExtrasChanged()
	{
		extrasChanged = true;
		SetResult(null);
	}

	private async void AddDrivers()
	{
		string[] chosen = InfPicker.Choose(this, browse: true);
		if (chosen.Length == 0)
		{
			DriverArchive.CleanUp();
			return;
		}
		List<string> problems = new List<string>();
		await WhileBusy("Copying drivers into the extras folder...", () =>
		{
			// Several INF files can come from one package folder: copy each folder once.
			foreach (IGrouping<string, string> package in chosen.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
			{
				try
				{
					foreach (string inf in package)
					{
						BuilderFolder.CheckDriver(inf);
					}
					builder.AddDriver(package.First());
				}
				catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
				{
					problems.Add(ex.Message);
					Log.Info("Builder", "Driver not added (" + package.Key + "): " + ex.GetType().Name + ": " + ex.Message);
				}
			}
			// Drivers from a .zip, .cab or .msi are now copied into extras\; the unpacked copy goes.
			DriverArchive.CleanUp();
		});
		ExtrasChanged();
		ShowExtras();
		if (problems.Count > 0)
		{
			MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, problems), "Drivers not added", MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	private async void RemoveDrivers()
	{
		InfInfo[] selected = drivers.SelectedItems.Cast<ListViewItem>().Select(i => (InfInfo)i.Tag).ToArray();
		if (MessageBox.Show(this, "Remove the selected driver package" + (selected.Length == 1 ? "" : "s") + " from the extras folder?", Text,
			MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
		{
			return;
		}
		await WhileBusy("Removing drivers...", () =>
		{
			foreach (InfInfo inf in selected)
			{
				try
				{
					builder.RemoveDriver(inf);
				}
				catch (DirectoryNotFoundException)
				{
					// Another selected INF was in the same package folder, already removed.
				}
			}
		});
		ExtrasChanged();
		ShowExtras();
	}

	private async void ChooseFtk(string name)
	{
		using FolderBrowserDialog dialog = new FolderBrowserDialog
		{
			Description = "Choose the installed " + name + " folder (the one that contains FTK Imager.exe)",
			UseDescriptionForTitle = true,
			// Where FTK Imager's installer puts it: AccessData, or Exterro for newer versions.
			InitialDirectory = new[] { @"C:\Program Files\AccessData", @"C:\Program Files\Exterro" }.FirstOrDefault(Directory.Exists) ?? ""
		};
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		await WhileBusy("Copying " + name + " into the extras folder...", () => builder.SetFtk(name, dialog.SelectedPath));
		ExtrasChanged();
		ShowExtras();
	}

	private async void ClearFtk(string name)
	{
		await WhileBusy("Removing the replacement copy of " + name + "...", () => builder.ClearFtk(name));
		ExtrasChanged();
		ShowExtras();
	}

	/// <summary>Runs a file operation off the window's thread with the controls locked; shows its error.</summary>
	private async Task WhileBusy(string message, Action work)
	{
		busy = true;
		UseWaitCursor = true;
		UpdateButtons();
		try
		{
			await Task.Run(work);
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
		{
			Log.Error("Builder", message, ex);
			MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
		finally
		{
			busy = false;
			UseWaitCursor = false;
			UpdateButtons();
		}
	}

	private async void Build()
	{
		RunChecks();
		if (checks.Any(c => c.State == CheckState.Failed))
		{
			GoTo(0);
			return;
		}
		busy = true;
		runner = new BuildRunner(builder);
		output = new BuildOutput();
		cancelling = null;
		stepRows.SuspendLayout();
		foreach (Control old in stepRows.Controls.Cast<Control>().ToArray())
		{
			old.Dispose();
		}
		stepRows.ResumeLayout();
		details.Clear();
		SetResult(null);
		buildSummary.Text = "";
		buildSummary.Visible = false;
		status.ForeColor = SystemColors.ControlText;
		progress.Value = 0;
		UpdateButtons();
		runner.Line += line => BeginInvoke(new Action(() => OnLine(line)));
		elapsed.Restart();
		clock.Start();
		ShowProgress();
		int exit;
		try
		{
			exit = await runner.RunAsync();
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
		{
			Log.Error("Builder", "The build could not be started.", ex);
			exit = -1;
			output.Read("Build failed: PowerShell could not be started: " + ex.Message);
		}
		if (cancelling != null)
		{
			await cancelling;
		}
		// Let the lines already posted to the window arrive before the outcome is shown.
		await Task.Delay(200);
		clock.Stop();
		elapsed.Stop();
		ShowOutcome(exit);
		runner = null;
		cancelling = null;
		busy = false;
		UpdateButtons();
	}

	internal void OnLine(string line)
	{
		if (IsDisposed)
		{
			return;
		}
		if (details.TextLength > 2_000_000)
		{
			details.Clear();
		}
		details.AppendText(line + Environment.NewLine);
		if (output != null && output.Read(line))
		{
			ShowSteps();
		}
	}

	private void ShowSteps()
	{
		stepRows.SuspendLayout();
		while (stepRows.Controls.Count / 3 < output.Steps.Count)
		{
			int row = stepRows.Controls.Count / 3;
			stepRows.Controls.Add(new Label { AutoSize = true, Margin = new Padding(0, 2, 6, 2) }, 0, row);
			stepRows.Controls.Add(new WrapLabel { Margin = new Padding(0, 2, 12, 2) }, 1, row);
			stepRows.Controls.Add(new WrapLabel { Margin = new Padding(0, 2, 0, 2) }, 2, row);
		}
		for (int i = 0; i < output.Steps.Count; i++)
		{
			BuildStep step = output.Steps[i];
			stepRows.GetControlFromPosition(0, i).Text = step.Result == null ? "\u25B6" : "\u2714";
			stepRows.GetControlFromPosition(1, i).Text = step.Title;
			stepRows.GetControlFromPosition(2, i).Text = step.Result ?? "running...";
		}
		stepRows.ResumeLayout();
		BuildStep current = output.Current;
		if (current != null)
		{
			progress.Maximum = current.Total;
			progress.Value = Math.Min(current.Total, output.Steps.Count(s => s.Result != null));
		}
		ShowProgress();
	}

	private void ShowProgress()
	{
		if (runner == null || output == null)
		{
			return;
		}
		BuildStep current = output.Current;
		string time = elapsed.Elapsed.ToString(@"mm\:ss");
		status.Text = cancelling != null ? "Cancelling: letting the current step finish, then discarding the partly built image... (" + time + ")"
			: current == null ? "Starting the build... (" + time + ")"
			: "Step " + current.Number + " of " + current.Total + ": " + current.Title + "... (" + time + ")";
	}

	private void ShowOutcome(int exit)
	{
		bool cancelled = runner.Cancelled;
		bool published = !cancelled && exit == 0 && output.Completed;
		if (published)
		{
			ShowPublished(elapsed.Elapsed);
		}
		else if (cancelled)
		{
			progress.Value = 0;
			// Say plainly if the clean-up did not finish, with what to do about it.
			status.ForeColor = runner.CleanupProblem == null ? SystemColors.ControlText : Ui.Danger;
			status.Text = runner.CleanupProblem == null
				? "Cancelled and cleaned up. No new media or ISO was saved; any previous build is unchanged."
				: "Cancelled, but the clean-up did not finish. " + runner.CleanupProblem;
		}
		else
		{
			status.Text = "";
			SetResult(ResultBlock.Create(this, "BUILD FAILED", false,
				new List<(string, string)> { ("Reason:", output.Error ?? "PowerShell ended with exit code " + exit + ".") },
				"No new media or ISO was saved; any previous build is unchanged. Open the log for the details, or send it to the GeckoFE maintainer.",
				Ui.Button("Open log", (s, e) => OpenLog())));
		}
		Log.Info("Builder", "Build finished: exit " + exit + (cancelled ? " (cancelled)" : published ? " (media and ISO saved)" : " (failed: " + output.Error + ")"));
	}

	/// <summary>The green result after a published build; Next then leads to Write to USB.</summary>
	internal void ShowPublished(TimeSpan taken)
	{
		progress.Value = progress.Maximum;
		extrasChanged = false;
		status.ForeColor = Passed;
		status.Text = "Press Next to write the build to a USB disk.";
		SetResult(ResultBlock.Create(this, "BUILD COMPLETE", true, ResultBlock.BuildDetails(taken, output), ResultBlock.Reminder,
			Ui.Button("Open output folder", (s, e) => ShowOutput()),
			Ui.Button("Copy SHA-256", (s, e) => { if (output?.IsoSha256 != null) Clipboard.SetText(output.IsoSha256); }),
			Ui.Button("Open log", (s, e) => OpenLog())));
		ShowBuildSummary();
		UpdateButtons();
		next.Focus();
	}

	private void OpenLog()
	{
		if (output?.LogPath != null)
		{
			Open(output.LogPath);
		}
	}

	private async void CancelBuild()
	{
		if (runner == null || cancelling != null ||
			MessageBox.Show(this, "Stop the build? The partly built image is discarded; no new media or ISO is saved.", Text,
				MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
		{
			return;
		}
		cancelling = runner.CancelAsync();
		UpdateButtons();
		ShowProgress();
		await cancelling;
	}

	private void OnClosing(object sender, FormClosingEventArgs e)
	{
		if (usbPage.Writing)
		{
			// Never leave a half-written disk behind silently: stop the write, then close.
			e.Cancel = true;
			if (!closeAfterWrite &&
				MessageBox.Show(this, "A USB disk is being written. Stop and close? The USB disk will be incomplete and will not boot.", Text,
					MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
			{
				closeAfterWrite = true;
				usbPage.CancelWrite();
			}
			return;
		}
		if (runner == null)
		{
			return;
		}
		e.Cancel = true;
		if (cancelling == null &&
			MessageBox.Show(this, "A build is running. Stop it and close? The partly built image is discarded.", Text,
				MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
		{
			cancelling = runner.CancelAsync();
			UpdateButtons();
			cancelling.ContinueWith(_ => BeginInvoke(new Action(() => { runner = null; Close(); })), TaskScheduler.Default);
		}
	}

	private void ShowOutput()
	{
		if (output?.Iso != null && File.Exists(output.Iso))
		{
			Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + output.Iso + "\"") { UseShellExecute = false });
		}
		else
		{
			Open(builder.Root);
		}
	}

	private void Open(string target)
	{
		try
		{
			Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
		{
			MessageBox.Show(this, "Could not open " + target + ": " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			clock.Dispose();
			recheckTips.Dispose();
		}
		base.Dispose(disposing);
	}
}
