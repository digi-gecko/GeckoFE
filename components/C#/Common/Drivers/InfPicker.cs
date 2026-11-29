using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// Chooses driver INF files by searching a drive or folder: every INF under it is listed with its
/// class, version and provider, and the ticked ones are kept in a Selected list across searches.
/// It replaces the Windows file dialog, which in Windows PE can show no icons at high DPI because
/// it depends on shell components the image lacks. Used by Disk Tool and GeckoFE Builder.
/// </summary>
public sealed class InfPicker : Form
{
	/// <summary>Stops a search of a large drive from running away.</summary>
	private const int MaximumResults = 2000;

	internal readonly ComboBox location = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Anchor = AnchorStyles.Left | AnchorStyles.Right };

	/// <summary>The chosen folder, in browse mode (GeckoFE Builder).</summary>
	internal readonly TextBox folder = new TextBox { ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right };

	/// <summary>
	/// Browse mode: a folder is chosen with the Windows folder dialog (as for FTK Imager in GeckoFE
	/// Builder) and then searched. Otherwise a drive is chosen from a list or a folder typed in
	/// (Disk Tool in Windows PE, which lacks the shell parts the modern folder dialog needs).
	/// </summary>
	private readonly bool browse;

	/// <summary>Where the chosen .zip, .cab or .msi was unpacked (browse mode), or null when a folder was chosen.</summary>
	private string unpacked;

	private Button browseButton;

	private readonly Button search;

	internal readonly ListView results = new ListView
	{
		Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, ShowItemToolTips = true
	};

	private readonly Label status = new WrapLabel { Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6) };

	private readonly Label selectedTitle = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 0, 4) };

	private readonly ListBox selected = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false, HorizontalScrollbar = true };

	private readonly Button add;

	/// <summary>The accept button's text: Add in GeckoFE Builder, Load in Disk Tool.</summary>
	private readonly string accept;

	/// <summary>The running search, or null when none is running.</summary>
	internal CancellationTokenSource searching;

	private int generation;

	/// <summary>True while results are filled in, so their ticks do not change the selection.</summary>
	private bool filling;

	internal InfPicker(string title = "Select driver INF files", string accept = "Add", string intro = null, bool browse = false)
	{
		this.accept = accept;
		this.browse = browse;
		SuspendLayout();
		Ui.Prepare(this, title);
		Ui.SizeDialog(this, 860, 560, 600, 420);

		foreach (DriveInfo drive in DriveInfo.GetDrives().Where(d => d.IsReady))
		{
			location.Items.Add(new DriveChoice(drive));
		}
		location.SelectionChangeCommitted += (s, e) => BeginInvoke(new Action(StartSearch));
		location.KeyDown += (s, e) =>
		{
			if (e.KeyCode == Keys.Enter)
			{
				e.SuppressKeyPress = true;
				StartSearch();
			}
		};
		search = Ui.Button("Search", (s, e) =>
		{
			if (searching != null)
			{
				searching.Cancel();
			}
			else
			{
				StartSearch();
			}
		});
		search.Margin = new Padding(8, 0, 0, 0);
		TableLayoutPanel top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 0, 0, 8) };
		top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		if (browse)
		{
			browseButton = Ui.Button("Browse...", (s, e) => Browse());
			search.Enabled = false;
			folder.TextChanged += (s, e) => search.Enabled = searching != null || folder.Text != "";
			// The chosen folder or file gets the whole width. Below it, the status line (Unpacking...,
			// Searching... and their results) sits beside Browse... and Search, where the user just pressed.
			top.Controls.Add(new Label { Text = "Drivers in", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) }, 0, 0);
			top.Controls.Add(folder, 1, 0);
			top.SetColumnSpan(folder, 3);
			browseButton.Margin = new Padding(0, 8, 0, 0);
			search.Margin = new Padding(8, 8, 0, 0);
			FlowLayoutPanel actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
			actions.Controls.AddRange(new Control[] { browseButton, search });
			TableLayoutPanel statusRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
			statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			status.Margin = new Padding(0, 12, 12, 0);
			statusRow.Controls.Add(status, 0, 0);
			statusRow.Controls.Add(actions, 1, 0);
			top.Controls.Add(statusRow, 0, 1);
			top.SetColumnSpan(statusRow, 4);
		}
		else
		{
			top.Controls.Add(new Label { Text = "Search in", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) }, 0, 0);
			top.Controls.Add(location, 1, 0);
			top.Controls.Add(search, 2, 0);
		}

		results.Columns.Add("INF file");
		results.Columns.Add("Class");
		results.Columns.Add("Version");
		results.Columns.Add("Provider");
		results.ItemChecked += (s, e) =>
		{
			if (!filling)
			{
				SetSelected(((InfInfo)e.Item.Tag).Path, e.Item.Checked);
			}
		};

		Button remove = Ui.Button("Remove", (s, e) =>
		{
			foreach (string path in selected.SelectedItems.Cast<string>().ToArray())
			{
				SetSelected(path, false);
			}
		});
		remove.Anchor = AnchorStyles.Top | AnchorStyles.Right;
		remove.Margin = new Padding(8, 0, 0, 0);
		TableLayoutPanel chosen = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
		chosen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		chosen.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		chosen.Controls.Add(selected, 0, 0);
		chosen.Controls.Add(remove, 1, 0);

		Button selectAll = Ui.Button("Tick all", (s, e) =>
		{
			foreach (ListViewItem item in results.Items)
			{
				item.Checked = true;
			}
		});
		add = Ui.Button(accept, (s, e) => DialogResult = DialogResult.OK, Ui.Accent);
		Button cancel = Ui.Button("Cancel");
		cancel.DialogResult = DialogResult.Cancel;
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
		buttons.Controls.AddRange(new Control[] { selectAll, add, cancel });

		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7 };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 70f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.Controls.Add(Ui.Wrap(this, new Label { Text = intro ?? "", Visible = intro != null, Margin = new Padding(0, 0, 0, 10) }, 820), 0, 0);
		layout.Controls.Add(top, 0, 1);
		layout.Controls.Add(results, 0, 2);
		if (!browse)
		{
			// In browse mode the status line is beside Browse... and Search instead.
			layout.Controls.Add(status, 0, 3);
		}
		layout.Controls.Add(selectedTitle, 0, 4);
		layout.Controls.Add(chosen, 0, 5);
		layout.Controls.Add(buttons, 0, 6);
		Controls.Add(layout);
		CancelButton = cancel;

		// Column widths once the list has its final, DPI-scaled size.
		Load += (s, e) =>
		{
			int width = results.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
			results.Columns[0].Width = width * 46 / 100;
			results.Columns[1].Width = width * 16 / 100;
			results.Columns[2].Width = width * 16 / 100;
			results.Columns[3].Width = width - results.Columns[0].Width - results.Columns[1].Width - results.Columns[2].Width;
		};
		FormClosed += (s, e) => searching?.Cancel();
		status.Text = browse ? "Press Browse... and choose the folder the drivers are in (open it, then press Open) or a .zip, .cab or .msi download, then press Search: every INF file in it is listed."
			: "Choose a drive, or type a folder and press Search: every INF file under it is listed. Or type the full path of an .inf file and press Enter.";
		UpdateSelected();
		ResumeLayout(performLayout: false);
	}

	/// <summary>The chosen INF files, or none if cancelled. <paramref name="intro"/> is an optional note at the top.</summary>
	public static string[] Choose(IWin32Window owner, string title = "Select driver INF files", string accept = "Add", string intro = null, bool browse = false)
	{
		using InfPicker picker = new InfPicker(title, accept, intro, browse);
		return picker.ShowDialog(owner) == DialogResult.OK ? picker.selected.Items.Cast<string>().ToArray() : new string[0];
	}

	/// <summary>The File name the Browse dialog suggests: pressing Open with it chooses the folder being shown.</summary>
	internal const string UseThisFolder = "Use this folder";

	/// <summary>
	/// What a path from the Browse dialog means: a folder to search (a folder, the folder an .inf is
	/// in, or the folder shown when Open was pressed with "Use this folder"), or a download file.
	/// </summary>
	internal static (string Folder, string File) ResolveBrowse(string chosen)
	{
		if (Directory.Exists(chosen))
		{
			return (chosen, null);
		}
		if (File.Exists(chosen))
		{
			return string.Equals(Path.GetExtension(chosen), ".inf", StringComparison.OrdinalIgnoreCase) ? (Path.GetDirectoryName(chosen), null) : (null, chosen);
		}
		string parent = Path.GetDirectoryName(chosen);
		return parent != null && Directory.Exists(parent) && string.Equals(Path.GetFileName(chosen), UseThisFolder, StringComparison.OrdinalIgnoreCase)
			? (parent, null) : (null, null);
	}

	/// <summary>
	/// After a search of a folder finds no INF files: names the driver downloads (.zip, .cab, .msi, .exe)
	/// directly in it, which Search does not open, and says how to use one. Empty if there are none.
	/// </summary>
	internal static string DownloadsHint(string folder)
	{
		string[] downloads;
		try
		{
			downloads = Directory.GetFiles(folder)
				.Where(file => DriverArchive.CanUnpack(file) || DriverArchive.IsInstaller(file))
				.Select(Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			return "";
		}
		if (downloads.Length == 0)
		{
			return "";
		}
		string names = string.Join(", ", downloads.Take(3)) + (downloads.Length > 3 ? " and " + (downloads.Length - 3) + " more" : "");
		return " Search does not open downloads; this folder has " + (downloads.Length == 1 ? "one: " : downloads.Length + ": ") + names +
			". To use one, press Browse... and choose it.";
	}

	/// <summary>
	/// The path the Browse dialog chose: the folder it was showing when the name is "Use this folder"
	/// (any extension the dialog added is ignored), else the item it returned, else the name in that folder.
	/// </summary>
	internal static string BrowsePath(string name, string shownFolder, string result)
	{
		string typed = (name ?? "").Trim().Trim('"');
		if (string.Equals(typed, UseThisFolder, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(Path.GetFileNameWithoutExtension(typed), UseThisFolder, StringComparison.OrdinalIgnoreCase))
		{
			string folder = shownFolder ?? (string.IsNullOrEmpty(result) ? null : Path.GetDirectoryName(result));
			if (folder != null)
			{
				return folder;
			}
		}
		if (!string.IsNullOrEmpty(result))
		{
			return result;
		}
		return shownFolder != null && typed != "" ? Path.Combine(shownFolder, typed) : typed;
	}

	/// <summary>
	/// One Browse button for a folder or a download (browse mode). The Windows Open dialog picks a
	/// file; to choose a folder instead, the user opens it and presses Open with the suggested name
	/// "Use this folder". A .zip, .cab or .msi is unpacked into a temporary folder that Search then
	/// lists; a vendor .exe is not run, and its extract commands are shown instead.
	/// </summary>
	private async void Browse()
	{
		(string Name, string Folder, string Result)? picked = FileOrFolderDialog.Show(this,
			"Choose a driver folder (open it, then press Open) or a .zip, .cab or .msi download",
			"Driver folders and downloads (*.zip;*.cab;*.msi;*.exe;*.inf)", "*.zip;*.cab;*.msi;*.exe;*.inf",
			UseThisFolder, unpacked == null && Directory.Exists(folder.Text) ? folder.Text : "");
		if (picked == null)
		{
			return;
		}
		string path = BrowsePath(picked.Value.Name, picked.Value.Folder, picked.Value.Result);
		Log.Info("Builder", "Browse: name '" + picked.Value.Name + "', folder shown '" + picked.Value.Folder + "', result '" + picked.Value.Result + "' -> " + path);
		(string chosenFolder, string file) = ResolveBrowse(path);
		if (chosenFolder != null)
		{
			unpacked = null;
			folder.Text = chosenFolder;
			status.Text = "Press Search to list the INF files in " + chosenFolder + ".";
			return;
		}
		if (file == null)
		{
			status.Text = "Not found: " + path + ". Choose a file, or open a folder and press Open with \"" + UseThisFolder + "\".";
			return;
		}
		if (DriverArchive.IsInstaller(file))
		{
			MessageBox.Show(this, DriverArchive.ExeAdvice(file), "Vendor installer not run", MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}
		if (!DriverArchive.CanUnpack(file))
		{
			status.Text = "Choose a folder, or a .zip, .cab or .msi file.";
			return;
		}
		browseButton.Enabled = search.Enabled = false;
		status.Text = "Unpacking " + Path.GetFileName(file) + "...";
		try
		{
			string target = await Task.Run(() => DriverArchive.Unpack(file, CancellationToken.None));
			if (IsDisposed)
			{
				return;
			}
			unpacked = target;
			folder.Text = file;
			status.Text = "Unpacked " + Path.GetFileName(file) + ". Press Search to list its INF files.";
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ||
			ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
		{
			Log.Error("Driver", "Driver download could not be unpacked: " + file, ex);
			if (!IsDisposed)
			{
				status.Text = "Could not unpack " + Path.GetFileName(file) + ": " + ex.Message;
			}
		}
		finally
		{
			if (!IsDisposed)
			{
				browseButton.Enabled = true;
				search.Enabled = folder.Text != "";
			}
		}
	}

	/// <summary>The folder chosen with Browse..., or the drive chosen in the list, or the folder typed in.</summary>
	private string SearchRoot() => browse ? unpacked ?? folder.Text : location.SelectedItem is DriveChoice drive && location.Text == drive.ToString() ? drive.Root : location.Text.Trim().Trim('"');

	internal async void StartSearch()
	{
		searching?.Cancel();
		string root = SearchRoot();
		if (File.Exists(root) && string.Equals(Path.GetExtension(root), ".inf", StringComparison.OrdinalIgnoreCase))
		{
			// A typed INF path is added as it is, with no search.
			string inf = Path.GetFullPath(root);
			SetSelected(inf, true);
			status.Text = "Added " + inf + ".";
			return;
		}
		if (root == "" || !Directory.Exists(root))
		{
			status.Text = root == "" ? (browse ? "Press Browse... first." : "Choose a drive or type a folder.") : "Folder not found: " + root;
			return;
		}
		int current = ++generation;
		using CancellationTokenSource cancel = new CancellationTokenSource();
		searching = cancel;
		search.Text = "Stop";
		results.Items.Clear();
		status.Text = "Searching...";
		try
		{
			(List<InfInfo> files, bool truncated) = await Task.Run(() => InfSearch.Find(root, MaximumResults, cancel.Token,
				count => ShowProgress(current, "Searching... " + count + " found")));
			if (current != generation || IsDisposed)
			{
				return;
			}
			ShowResults(files);
			status.Text = files.Count == 0 ? "No INF files found here." + (browse && unpacked == null ? DownloadsHint(root) : "")
				: files.Count + " INF file" + (files.Count == 1 ? "" : "s") + " found" +
				  (truncated ? " (first " + MaximumResults + " shown; search a smaller folder)" : "") + ". Tick the ones to load.";
		}
		catch (OperationCanceledException)
		{
			if (current == generation && !IsDisposed)
			{
				status.Text = "Search stopped.";
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			Log.Error("Driver", "INF search failed: " + root, ex);
			if (current == generation && !IsDisposed)
			{
				status.Text = "Search failed: " + ex.Message;
			}
		}
		finally
		{
			if (current == generation && !IsDisposed)
			{
				searching = null;
				search.Text = "Search";
				search.Enabled = !browse || folder.Text != "";
			}
		}
	}

	/// <summary>Shows search progress from the worker thread, unless the window has closed or a newer search started.</summary>
	private void ShowProgress(int current, string text)
	{
		try
		{
			BeginInvoke(new Action(() =>
			{
				if (current == generation && !IsDisposed)
				{
					status.Text = text;
				}
			}));
		}
		catch (InvalidOperationException)
		{
			// The window closed during the search; there is nothing left to update.
		}
	}

	private void ShowResults(List<InfInfo> files)
	{
		HashSet<string> chosen = new HashSet<string>(selected.Items.Cast<string>(), StringComparer.OrdinalIgnoreCase);
		filling = true;
		results.BeginUpdate();
		try
		{
			foreach (InfInfo file in files)
			{
				ListViewItem item = new ListViewItem(new[] { file.Relative, file.Class, file.Version, file.Provider })
				{
					Tag = file,
					Checked = chosen.Contains(file.Path),
					ToolTipText = file.Path
				};
				results.Items.Add(item);
			}
		}
		finally
		{
			results.EndUpdate();
			filling = false;
		}
	}

	/// <summary>Adds or removes one INF from the selection and keeps its tick in the results in step.</summary>
	private void SetSelected(string path, bool on)
	{
		int index = selected.Items.Cast<string>().ToList().FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
		if (on && index < 0)
		{
			selected.Items.Add(path);
		}
		else if (!on && index >= 0)
		{
			selected.Items.RemoveAt(index);
		}
		filling = true;
		foreach (ListViewItem item in results.Items)
		{
			if (string.Equals(((InfInfo)item.Tag).Path, path, StringComparison.OrdinalIgnoreCase))
			{
				item.Checked = on;
			}
		}
		filling = false;
		UpdateSelected();
	}

	private void UpdateSelected()
	{
		int count = selected.Items.Count;
		selectedTitle.Text = count == 0 ? "Selected: none yet. Ticks are kept when you search another drive or folder." : "Selected (" + count + "):";
		add.Text = count == 0 ? accept : accept + " " + count;
		add.Enabled = count > 0;
	}

	private sealed class DriveChoice
	{
		public DriveChoice(DriveInfo drive)
		{
			Root = drive.RootDirectory.FullName;
			string label;
			try
			{
				label = drive.VolumeLabel;
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				label = "";
			}
			Text = Root + (label == "" ? "" : " (" + label + ")");
		}

		public string Root { get; }

		private string Text { get; }

		public override string ToString() => Text;
	}
}
