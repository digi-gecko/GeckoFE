using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

internal sealed class BitLockerForm : Form
{
	private sealed class SourceChoice
	{
		public Disk Disk;
		public override string ToString() => "Disk " + Disk.Number + " | " + Disk.Model + " | " + Disk.CapacityText;
	}

	private readonly ComboBox disks = DropDown();
	private readonly ComboBox partitions = DropDown();
	private readonly ComboBox credentialType = DropDown();
	private readonly TextBox credential = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
	private readonly Label status = new Label { Text = "Refresh to read the disks approved in Disk Tool.", AutoSize = true, Dock = DockStyle.Fill };
	private readonly Button refresh;
	private readonly Button scan;
	private readonly Button unlock;
	private readonly Button browse;
	private readonly Label credentialLabel;
	private readonly Label typeLabel;
	private readonly Button image;
	private readonly Button showKeys;
	private readonly Button export;
	private readonly Button forget;
	private readonly Button mount;
	private readonly Button lockDrive;
	private readonly DiskService storage = new DiskService();
	private AccessSnapshot snapshot;
	private UnlockReply keys;
	private Disk unlockedDisk;
	private BitLockerPartition unlockedPartition;
	/// <summary>The volume Windows has unlocked. It stays open after Forget keys, until it is locked or dismounted.</summary>
	private string mountedVolume;
	private bool busy;

	public BitLockerForm(bool preview = false)
	{
		SuspendLayout();
		Ui.Prepare(this, "BitLocker Unlock");
		refresh = Ui.Button("Refresh disks", async (s, e) => await Run(RefreshDisks));
		scan = Ui.Button("Read metadata", async (s, e) => await Run(Scan));
		unlock = Ui.Button("Unlock", async (s, e) => await Run(Unlock), Ui.Accent);
		AcceptButton = unlock;
		browse = Ui.Button("Browse .BEK...", (s, e) => Browse());
		image = Ui.Button("Image partition...", (s, e) => ImageDecrypted());
		showKeys = Ui.Button("Show keys...", (s, e) => ShowKeys());
		export = Ui.Button("Export keys...", async (s, e) => await Run(Export));
		forget = Ui.Button("Forget keys", (s, e) => { Forget(); Log.Info("BitLocker", "Keys forgotten by the examiner."); UpdateButtons(); });
		mount = Ui.Button("Mount read-only", async (s, e) => await Run(Mount));
		lockDrive = Ui.Button("Lock drive", async (s, e) => await Run(LockDrive));
		credentialType.Items.AddRange(new object[] { "Recovery password (48 digits)", "User password", "VMK (hex)", "FVEK (hex)", ".BEK startup key", "Suspended / clear key" });
		credentialType.SelectedIndex = 0;
		TableLayoutPanel fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
		// The credential box, with Browse .BEK beside it (shown only for a .BEK file, whose path then fills the box).
		TableLayoutPanel credentialRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
		credentialRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
		credentialRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		credential.Anchor = AnchorStyles.Left | AnchorStyles.Right;
		credential.Dock = DockStyle.None;
		browse.Margin = new Padding(8, 0, 0, 0);
		credentialRow.Controls.Add(credential, 0, 0);
		credentialRow.Controls.Add(browse, 1, 0);
		foreach ((string name, Control control) in new (string, Control)[] {
			("Read-only source:", disks), ("BitLocker partition:", partitions), ("Credential type:", credentialType), ("Credential:", credentialRow) })
		{
			Label caption = new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 12, 8) };
			fields.Controls.Add(caption);
			fields.Controls.Add(control);
			if (control == credentialRow) { credentialLabel = caption; }
			if (control == credentialType) { typeLabel = caption; }
		}
		FlowLayoutPanel operations = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 12, 0, 12) };
		operations.Controls.AddRange(new Control[] { refresh, scan, unlock });
		FlowLayoutPanel results = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 12) };
		results.Controls.AddRange(new Control[] { image, mount, lockDrive });
		// The key buttons on their own row, shown once unlocked.
		// Fixed columns, so the order is always Show, Export, Forget (on a WinPE boot a flowing row showed Export first).
		TableLayoutPanel keyButtons = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 12) };
		Control[] keyOrder = { showKeys, export, forget };
		for (int column = 0; column < keyOrder.Length; column++)
		{
			keyButtons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			keyButtons.Controls.Add(keyOrder[column], column, 0);
		}
		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(18) };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
		layout.Controls.Add(new Label
		{
			Text = "Choose a read-only disk, read its metadata, then enter a credential and click Unlock. " +
				"Click the question mark icon or press F1 for help.",
			AutoSize = true,
			Dock = DockStyle.Fill,
			Margin = new Padding(0, 0, HelpAccess.TextMargin, 2)
		});
		layout.Controls.Add(Ui.Divider());
		layout.Controls.Add(fields);
		layout.Controls.Add(operations);
		layout.Controls.Add(results);
		layout.Controls.Add(keyButtons);
		layout.Controls.Add(status);
		Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
		scroll.Controls.Add(layout);
		Controls.Add(scroll);
		HelpAccess.Attach(this, HelpSections.BitLockerUnlock);
		ResumeLayout(false);
		Ui.SizeDialog(this, 1000, 640, 740, 460);
		disks.SelectedIndexChanged += (s, e) => { Forget(); partitions.Items.Clear(); UpdateButtons(); };
		partitions.SelectedIndexChanged += (s, e) => { Forget(); UpdatePartitionStatus(); UpdateButtons(); };
		credentialType.SelectedIndexChanged += (s, e) => { credential.Clear(); Forget(); UpdateButtons(); };
		credential.TextChanged += (s, e) => { Forget(); UpdateButtons(); };
		FormClosing += (s, e) =>
		{
			if (busy) { e.Cancel = true; SetStatus("Wait for the read-only operation to finish (two-minute limit)."); }
			else if (!OfferToLock()) { e.Cancel = true; }
		};
		FormClosed += (s, e) => { Forget(); storage.Dispose(); };
		if (!preview) { Shown += async (s, e) => await Run(RefreshDisks); }
		UpdateButtons();
	}

	private void SetStatus(string text, bool problem = false) => Ui.ShowStatus(status, text, problem);
	private static ComboBox DropDown() => new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
	private string Kind => new[] { "recovery", "password", "vmk", "fvek", "bek", "clear" }[credentialType.SelectedIndex];
	private void Forget()
	{
		keys?.Clear();
		keys = null;
		unlockedDisk = null;
		unlockedPartition = null;
	}
	private void UpdateButtons()
	{
		disks.Enabled = partitions.Enabled = credentialType.Enabled = credential.Enabled = !busy;
		refresh.Enabled = !busy;
		scan.Enabled = !busy && disks.SelectedItem != null;
		// Buttons appear only when they apply: Browse .BEK for a .BEK credential, the key and image buttons once unlocked.
		browse.Visible = Kind == "bek";
		browse.Enabled = !busy && Kind == "bek";
		credential.UseSystemPasswordChar = Kind != "bek";
		credential.Enabled = !busy && Kind != "clear";
		// The credential row names what to enter, and is hidden for a suspended (clear key) volume, which needs none.
		credentialLabel.Text = CredentialCaption(Kind);
		credentialLabel.Visible = credential.Parent.Visible = Kind != "clear";
		// A .BEK path comes only from Browse, so the box shows it rather than taking typing.
		credential.ReadOnly = Kind == "bek";
		// The label column keeps the width of the longest caption, so the boxes do not shift as the label changes.
		typeLabel.MinimumSize = new Size(TextRenderer.MeasureText(CredentialCaption("recovery"), typeLabel.Font).Width, 0);
		unlock.Enabled = !busy && partitions.SelectedItem is BitLockerPartition p && p.info != null && (Kind == "clear" || credential.Text.Length > 0);
		image.Visible = showKeys.Visible = export.Visible = forget.Visible = keys != null;
		image.Enabled = showKeys.Enabled = export.Enabled = forget.Enabled = !busy && keys != null;
		mount.Visible = mountedVolume == null && CanMount(keys);
		mount.Enabled = !busy;
		lockDrive.Visible = mountedVolume != null;
		lockDrive.Enabled = !busy;
	}
	/// <summary>The backend's reason ends without a full stop, so the next sentence would run into it.</summary>
	internal static string Sentence(string text)
	{
		text = (text ?? "").Trim();
		// A closing bracket after a full stop, as in "(Detail: ...)", also ends a sentence.
		string end = text.EndsWith(")", StringComparison.Ordinal) ? text.TrimEnd(')') : text;
		return text.Length == 0 || (end.Length > 0 && ".!?".IndexOf(end[^1]) >= 0) ? text : text + ".";
	}
	internal static string CredentialCaption(string kind) => kind switch
	{
		"recovery" => "Recovery password:",
		"password" => "Password:",
		"vmk" => "VMK (hex):",
		"fvek" => "FVEK (hex):",
		"bek" => ".BEK file:",
		_ => "Credential:"
	};
	/// <summary>Windows' unlock needs a recovery password, so an FVEK, or a volume without one, cannot use it.</summary>
	internal static bool CanMount(UnlockReply reply) => reply?.recovery?.Length > 0;
	private async Task Run(Func<Task> action)
	{
		if (busy) { return; }
		busy = true;
		UpdateButtons();
		try { await action(); }
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is TimeoutException ||
			ex is System.ComponentModel.Win32Exception || ex is System.Text.Json.JsonException || ex is FormatException ||
			ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
		{
			Forget();
			SetStatus("Stopped: " + ex.Message, problem: true);
			Ui.ShowError(this, "BitLocker", ex);
		}
		finally { busy = false; UpdateButtons(); }
	}
	private async Task RefreshDisks()
	{
		Forget();
		credential.Clear();
		partitions.Items.Clear();
		disks.Items.Clear();
		snapshot = await Task.Run(() => ManagerConnection.Call(IpcProtocol.Snapshot).Snapshot);
		if (mountedVolume != null && !snapshot.Disks.Exists(d => d.Volumes.Contains(mountedVolume + "\\", StringComparer.OrdinalIgnoreCase))) { mountedVolume = null; }
		foreach (Disk disk in snapshot.Disks.Where(d => d.Known && DiskRoles.Of(d, snapshot.BootNumber) == DiskRole.Evidence))
		{
			disks.Items.Add(new SourceChoice { Disk = disk });
		}
		if (disks.Items.Count > 0) { disks.SelectedIndex = 0; }
		SetStatus(disks.Items.Count == 0 ? "No approved read-only evidence disks. Configure access in Disk Tool." : "Select a disk and read its BitLocker metadata.");
	}
	private async Task<UnlockReply> Request(string operation, UnlockCredential supplied = null)
	{
		Require.That(disks.SelectedItem is SourceChoice, "Choose an approved read-only source.");
		Disk disk = ((SourceChoice)disks.SelectedItem).Disk;
		BitLockerPartition partition = partitions.SelectedItem as BitLockerPartition;
		return await Task.Run(() =>
		{
			using ManagerLease lease = new ManagerLease();
			Require.Unchanged(snapshot, lease.Snapshot, new[] { disk.Number });
			AcquisitionSession session = new AcquisitionSession(storage, lease.Snapshot);
			UnlockReply result = BitLockerBackend.Call(new UnlockRequest
			{
				op = operation,
				source = disk,
				inventory = session.Inventory(),
				bootDisk = lease.Snapshot.BootNumber,
				partition = partition?.number ?? 0,
				fingerprint = partition?.info?.fingerprint,
				credential = supplied
			}, lease);
			try { session.CheckAll(); }
			catch { result.Clear(); throw; }
			return result;
		});
	}
	private async Task Scan()
	{
		Forget();
		SetStatus("Reading and validating all three metadata copies...");
		UnlockReply reply = await Request("scan");
		partitions.Items.Clear();
		foreach (BitLockerPartition partition in reply.partitions ?? Array.Empty<BitLockerPartition>()) { partitions.Items.Add(partition); }
		if (partitions.Items.Count > 0) { partitions.SelectedIndex = 0; }
		UpdatePartitionStatus();
	}
	private void UpdatePartitionStatus()
	{
		SetStatus(partitions.SelectedItem is BitLockerPartition partition
			? partition.info == null
				? "Cannot unlock the selected partition. " + Sentence(partition.error)
				: "Metadata validated. Select a credential type, enter the credential, then click Unlock or press Enter."
			: "No recognised BitLocker partition selected. Select a source and read its metadata.");
	}
	private async Task Unlock()
	{
		Forget();
		SetStatus("Authenticating the supplied credential; source remains read-only...");
		UnlockCredential supplied = new UnlockCredential { type = Kind };
		if (Kind == "bek")
		{
			FileInfo file = new FileInfo(credential.Text);
			Require.That(file.Exists && file.Length <= 1024 * 1024, "Choose a .BEK file no larger than 1 MiB.");
			supplied.bek = File.ReadAllBytes(file.FullName);
		}
		else { supplied.text = credential.Text; }
		try
		{
			UnlockReply result = await Request("unlock", supplied);
			Require.That(!string.IsNullOrEmpty(result.fvek), "Backend returned no validated sector key.");
			credential.Clear();
			unlockedDisk = Json.Clone(((SourceChoice)disks.SelectedItem).Disk);
			unlockedPartition = (BitLockerPartition)partitions.SelectedItem;
			keys = result;
			Log.Info("BitLocker", "Partition " + unlockedPartition.number + " on disk " + unlockedDisk.Number + " unlocked in BitLocker Unlock with a " + Kind + " credential.");
			SetStatus((Kind == "fvek"
				? "Unlocked with the FVEK. The decrypted partition is ready to image; keys stay hidden."
				: "Unlocked. The decrypted partition is ready; keys stay hidden.") +
				(CanMount(result) ? "" : " To browse the files, choose Image partition, then open the completed image in FTK Imager. (Mount read-only needs the recovery password, which " +
					(Kind == "fvek" ? "an FVEK cannot derive" : "this credential cannot derive") + ".)"));
		}
		finally { supplied.text = null; if (supplied.bek != null) { Array.Clear(supplied.bek); } }
	}
	private async Task Mount()
	{
		if (MessageBox.Show(this, "Windows will unlock this volume so File Explorer and FTK Imager can read it. It stays read-only only because Disk Tool holds the disk read-only.\n\nContinue?",
			"Mount read-only", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }
		Disk disk = unlockedDisk;
		string[] passwords = (string[])keys.recovery.Clone();
		SetStatus("Windows is unlocking the volume...");
		try
		{
			await Task.Run(() =>
			{
				using ManagerLease lease = new ManagerLease();
				Disk current = lease.Snapshot.Disks.Find(d => d.Number == disk.Number);
				Require.SameDisk(disk, current);
				mountedVolume = ManageBde.UnlockAny(current, passwords);
				lease.Check();
			});
			SetStatus(mountedVolume + " is unlocked read-only. Browse it in File Explorer, or add it as a Logical Drive in FTK Imager. Use Lock drive when finished; Forget keys does not lock it.");
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is TimeoutException)
		{
			// Handled here, as Run would also forget the keys, which are still good for imaging.
			SetStatus("Not mounted: " + ex.Message, problem: true);
			Ui.ShowError(this, "BitLocker", ex);
		}
		finally { Array.Clear(passwords); }
	}
	private async Task LockDrive()
	{
		string volume = mountedVolume;
		try
		{
			await Task.Run(() => ManageBde.Lock(volume));
			mountedVolume = null;
			SetStatus(volume + " is locked.");
		}
		catch (InvalidOperationException ex)
		{
			SetStatus("Not locked: " + ex.Message, problem: true);
			Ui.ShowError(this, "BitLocker", ex);
		}
	}
	/// <summary>Closing does not lock a volume Windows has unlocked, so the examiner decides. Returns false to keep the window open.</summary>
	private bool OfferToLock()
	{
		if (mountedVolume == null || MessageBox.Show(this, mountedVolume + " is still unlocked. Lock it now?", "Lock drive", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { return true; }
		try
		{
			ManageBde.Lock(mountedVolume);
			mountedVolume = null;
			return true;
		}
		catch (InvalidOperationException ex)
		{
			SetStatus("Not locked: " + ex.Message, problem: true);
			Ui.ShowError(this, "BitLocker", ex);
			UpdateButtons();
			return false;
		}
	}
	private void Browse()
	{
		using OpenFileDialog dialog = new OpenFileDialog { Filter = "BitLocker startup key (*.BEK)|*.BEK|All files (*.*)|*.*", CheckFileExists = true };
		if (dialog.ShowDialog(this) == DialogResult.OK) { credential.Text = dialog.FileName; }
	}
	private string KeyText()
	{
		string nl = Environment.NewLine;
		string recovery = keys.recovery?.Length > 0
			? string.Join(nl + new string(' ', 22), keys.recovery)
			: "No authenticated cached recovery password recovered";
		return "BitLocker keys - SENSITIVE" + nl +
			"==========================" + nl + nl +
			"Disk:                 " + unlockedDisk.Number + nl +
			"Partition:            " + unlockedPartition.number + nl +
			"Source identity:      " + unlockedDisk.Identity + nl +
			"Metadata SHA-256:     " + unlockedPartition.info.fingerprint + nl + nl +
			"VMK:                  " + (keys.vmk ?? "Not available from FVEK-only access") + nl +
			"FVEK:                 " + keys.fvek + nl +
			"Recovery password(s): " + recovery + nl;
	}
	private void ShowKeys()
	{
		if (keys == null) { return; }
		if (MessageBox.Show(this, "Reveal sensitive key material on screen? It may be visible to observers or screenshots.", "Show keys", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }
		Log.Info("BitLocker", "Keys shown on screen for disk " + unlockedDisk.Number + ", partition " + unlockedPartition.number + ".");
		using Form dialog = new Form();
		using Font mono = new Font("Consolas", 10f);
		dialog.SuspendLayout();
		Ui.Prepare(dialog, "Sensitive BitLocker key material");
		TextBox text = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Text = KeyText(), WordWrap = false, Font = mono };
		dialog.Controls.Add(text);
		// Windows selects all the text when the box gets focus; start with nothing selected.
		dialog.Shown += (s, e) => { text.SelectionStart = 0; text.SelectionLength = 0; };
		dialog.ResumeLayout(false);
		Ui.SizeDialog(dialog, 850, 360, 600, 240);
		dialog.ShowDialog(this);
	}
	/// <summary>The first drive of a writable destination disk Disk Tool approved, or null to keep the Desktop.</summary>
	internal static string DestinationFolder(AccessSnapshot access) => access?.Disks?
		.Where(d => d.Known && DiskRoles.Of(d, access.BootNumber) == DiskRole.Destination)
		.OrderBy(d => d.Number)
		.SelectMany(d => d.Volumes)
		.FirstOrDefault(Directory.Exists);
	private async Task Export()
	{
		Require.That(keys != null, "Unlock a volume before exporting keys.");
		using SaveFileDialog dialog = new SaveFileDialog
		{
			Filter = "Sensitive key text (*.txt)|*.txt",
			FileName = "BitLocker-keys-disk" + unlockedDisk.Number + "-partition" + unlockedPartition.number + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
			OverwritePrompt = false
		};
		// Open on the writable destination Disk Tool mounted: the Desktop is on X:, which is lost at shutdown.
		string destination = DestinationFolder(snapshot);
		if (destination != null)
		{
			dialog.InitialDirectory = destination;
		}
		if (dialog.ShowDialog(this) != DialogResult.OK) { return; }
		if (File.Exists(dialog.FileName))
		{
			SetStatus("Not exported: choose a new key file; existing files are never overwritten.", problem: true);
			return;
		}
		if (MessageBox.Show(this, "Export the keys unencrypted to this file? Treat it as sensitive case material and protect it accordingly.", "Export keys", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }
		string path = Path.GetFullPath(dialog.FileName);
		string text = KeyText();
		Disk disk = unlockedDisk;
		bool diskChecked = false;
		try
		{
			await Task.Run(() =>
			{
				using ManagerLease lease = new ManagerLease();
				Require.SameDisk(disk, lease.Snapshot.Disks.Find(d => d.Number == disk.Number));
				diskChecked = true;
				AcquisitionSession session = new AcquisitionSession(storage, lease.Snapshot);
				session.SelectDestination(Path.GetPathRoot(path));
				for (string parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
				{
					Require.That((File.GetAttributes(parent) & FileAttributes.ReparsePoint) == 0, "Key export cannot traverse reparse points.");
				}
				lease.Check();
				session.CheckAll();
				using FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
				byte[] data = Encoding.UTF8.GetBytes(text);
				try { file.Write(data); file.Flush(true); } finally { Array.Clear(data); }
				session.CheckDestination(Path.GetPathRoot(path));
			});
			Log.Info("BitLocker", "Keys exported to " + path + " (disk " + disk.Number + ").");
			SetStatus("Sensitive keys exported by explicit request. No key values were added to the routine log.");
		}
		catch (Exception ex) when (diskChecked && (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException))
		{
			// The disk is unchanged, so the keys are still good: a bad destination should not lose them.
			SetStatus("Not exported: " + ex.Message, problem: true);
			Ui.ShowError(this, "BitLocker", ex);
		}
	}
	private void ImageDecrypted()
	{
		if (keys == null || busy) { return; }
		busy = true;
		UpdateButtons();
		BitLockerSource source = new BitLockerSource
		{
			offset = unlockedPartition.offset,
			size = unlockedPartition.size,
			fingerprint = unlockedPartition.info.fingerprint,
			method = unlockedPartition.info.method,
			fvek = keys.fvek
		};
		Log.Info("BitLocker", "Decrypted-partition imaging opened for disk " + unlockedDisk.Number + ", partition " + unlockedPartition.number + ".");
		try { BitLockerImaging.Show(this, unlockedDisk, source); }
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException ||
			ex is System.ComponentModel.Win32Exception)
		{
			Forget();
			SetStatus("Stopped: " + ex.Message, problem: true);
			Ui.ShowError(this, "BitLocker imaging", ex);
		}
		finally { source.fvek = null; busy = false; UpdateButtons(); }
	}
	/// <summary>Renders the window to a PNG. state: null, "bek", "clear", "unlocked" or "mounted"; placeholders only, no disk or key is touched.</summary>
	public void RenderPreview(string path, string state = null)
	{
		disks.Items.Add(new SourceChoice { Disk = new Disk { Number = 1, Model = "Synthetic BitLocker evidence", Size = 512L << 30 } });
		disks.SelectedIndex = 0;
		partitions.Items.Add(new BitLockerPartition { number = 1, size = 511L << 30, info = new BitLockerVolumeInfo { method = 0x8004 } });
		partitions.SelectedIndex = 0;
		if (state == "bek") { credentialType.SelectedIndex = 4; }
		if (state == "clear") { credentialType.SelectedIndex = 5; }
		if (state == "unlocked" || state == "mounted")
		{
			credential.Text = "preview";
			keys = new UnlockReply { ok = true, recovery = new[] { "preview" } };
			mountedVolume = state == "mounted" ? "E:" : null;
		}
		UpdateButtons();
		SetStatus("Preview only - no disk queried, unlocked or changed.");
		ShowInTaskbar = false;
		Show();
		Application.DoEvents();
		using Bitmap bitmap = new Bitmap(Width, Height);
		DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
		bitmap.Save(path, ImageFormat.Png);
		Hide();
	}
}
