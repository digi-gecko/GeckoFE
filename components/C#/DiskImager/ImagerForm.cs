using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>Acquires one read-only disk to RAW or E01 on a writable output volume through geckoimager.</summary>
internal sealed class ImagerForm : Form
{
	private const string Instructions =
		"Enter the case details, choose the source disk and output volume, then click Acquire. " +
		"Click the question mark icon or press F1 for help.";

	private sealed class SourceChoice
	{
		public SourceChoice(Disk disk)
		{
			Disk = disk;
		}

		public Disk Disk { get; }

		public override string ToString() => "Disk " + Disk.Number + " | " + Disk.Model + " | " + Disk.Serial + " | " + Disk.CapacityText + " | " + Disk.AccessText;
	}

	internal sealed class SegmentChoice
	{
		public SegmentChoice(long bytes)
		{
			Bytes = bytes;
		}

		/// <summary>Maximum segment size in bytes; zero means a single-file E01.</summary>
		public long Bytes { get; }

		public bool SingleFile => Bytes == 0;

		public override string ToString() => SingleFile ? "Single-file Flat E01" : Bytes / (1024L * 1024 * 1024) + " GiB";
	}

	internal readonly ComboBox source = DropDown();
	internal readonly ComboBox output = DropDown();
	internal readonly ComboBox imageFormat = DropDown();
	internal readonly ComboBox readPolicy = DropDown();
	internal readonly ComboBox compression = DropDown();
	internal readonly ComboBox segmentSize = DropDown();
	internal readonly CheckBox verifySource = new CheckBox
	{
		Text = "Re-read the whole source afterwards and confirm its hashes are unchanged (doubles the time)",
		AutoSize = true,
		Anchor = AnchorStyles.Left
	};
	private readonly DiskService storage = new DiskService();

	private readonly TextBox caseNumber = Field();
	private readonly TextBox evidenceNumber = Field();
	private readonly TextBox uniqueDescription = Field();
	private readonly TextBox examiner = Field();
	private readonly TextBox notes = Field();
	private readonly TextBox imageName = Field();

	private readonly Panel scroller;
	private readonly Label status = new Label { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Text = "Loading read-only source and mounted output volumes..." };
	private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Height = 24 };
	private readonly Button refresh;
	private readonly Button acquire;
	private readonly Button cancel;
	private readonly Button verifyImage;
	private readonly Dictionary<string, int> outputDisks = new Dictionary<string, int>();

	private AccessSnapshot snapshot;
	private CancellationTokenSource cancellation;
	internal bool busy;
	private DateTime lastProgress;
	private readonly Disk decryptedDisk;
	private readonly BitLockerSource decryptedSource;

	public ImagerForm(bool preview = false, Disk bitLockerDisk = null, BitLockerSource bitLocker = null)
	{
		decryptedDisk = bitLockerDisk;
		decryptedSource = bitLocker;
		SuspendLayout();
		Ui.Prepare(this, bitLocker == null ? "Disk Imager" : "Disk Imager - BitLocker decrypted partition");
		StartPosition = FormStartPosition.CenterScreen;
		refresh = Ui.Button("Refresh", async (s, e) => await RefreshDisks());
		acquire = Ui.Button("Acquire", async (s, e) => await Acquire(), Ui.Accent);
		cancel = Ui.Button("Cancel", (s, e) => cancellation?.Cancel());
		verifyImage = Ui.Button("Verify image...", async (s, e) => await VerifyImage());

		imageFormat.Items.AddRange(new object[] { "E01", "RAW" });
		imageFormat.SelectedIndex = 0;
		readPolicy.Items.AddRange(new object[] { "Strict - stop on a source read error", "Retry - retry once, then zero-fill unreadable sectors" });
		readPolicy.SelectedIndex = 0;
		compression.Items.AddRange(new object[] { "None", "Fast", "Balanced", "Best" });
		compression.SelectedIndex = 2;
		foreach (long gib in new long[] { 1, 2, 4, 8, 16, 32 })
		{
			segmentSize.Items.Add(new SegmentChoice(gib * 1024 * 1024 * 1024));
		}
		segmentSize.Items.Add(new SegmentChoice(0));
		segmentSize.SelectedIndex = 3;

		TableLayoutPanel fields = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		foreach ((string label, Control control) in new (string, Control)[]
		{
			("Case Number:", caseNumber), ("Evidence Number:", evidenceNumber), ("Unique Description:", uniqueDescription),
			("Examiner:", examiner), ("Notes:", notes), ("Image Name:", imageName), ("Source disk:", source), (null, null),
			("Output volume:", output), ("Image Format:", imageFormat), ("Read Policy:", readPolicy), ("Compression:", compression),
			("Segment Size:", segmentSize), ("Source re-read:", verifySource)
		})
		{
			if (label == null)
			{
				// A line between the source and the output settings, so the two parts read separately.
				Label line = Ui.Divider();
				fields.Controls.Add(line);
				fields.SetColumnSpan(line, 2);
				continue;
			}
			fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
			fields.Controls.Add(control);
		}

		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
		buttons.Controls.AddRange(new Control[] { refresh, acquire, cancel, verifyImage });

		TableLayoutPanel layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, Padding = new Padding(18) };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		string intro = File.Exists(GoAcquisition.ExecutablePath) ? Instructions : "The acquisition backend (geckoimager.exe) is missing. Rebuild and deploy GeckoFE before acquiring.";
		if (bitLocker != null)
		{
			intro = "BITLOCKER DECRYPTED PARTITION\n" +
				"Acquires only the unlocked partition, decrypted; its hashes will not match an image of the encrypted disk. " +
				"Keep a separate physical-disk image when required.\n\n" + intro;
		}
		layout.Controls.Add(new Label { Text = intro, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, HelpAccess.TextMargin, 2) });
		layout.Controls.Add(Ui.Divider());
		layout.Controls.Add(fields);
		layout.Controls.Add(buttons);
		layout.Controls.Add(progress);
		layout.Controls.Add(status);
		scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
		scroller.Controls.Add(layout);
		Controls.Add(scroller);
		HelpAccess.Attach(this, HelpSections.DiskImager);
		ResumeLayout(performLayout: false);

		foreach (ComboBox box in new[] { source, output, imageFormat })
		{
			box.SelectedIndexChanged += (s, e) => UpdateButtons();
		}
		foreach (TextBox box in new[] { caseNumber, evidenceNumber, uniqueDescription, examiner, imageName })
		{
			box.TextChanged += (s, e) => UpdateButtons();
		}
		FormClosing += (s, e) =>
		{
			if (busy)
			{
				e.Cancel = true;
				cancellation?.Cancel();
				status.Text = "Cancelling safely; wait for acquisition to stop.";
			}
		};
		if (!preview)
		{
			Shown += async (s, e) => await RefreshDisks();
		}
		// The window is fitted while the status is one short line; a longer status (the Ready text
		// wraps to two lines) would otherwise leave the content a few pixels taller than the window.
		status.SizeChanged += (s, e) => { if (IsHandleCreated) { BeginInvoke(GrowToFit); } };
		UpdateButtons();
	}

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		Rectangle area = Screen.FromControl(this).WorkingArea;
		MinimumSize = new Size(Math.Min(area.Width, Ui.Px(this, 720)), Math.Min(area.Height, Ui.Px(this, 400)));
		Width = Math.Min(area.Width, Ui.Px(this, 1000));
		Height = FittingHeight(area);
		CenterToScreen();
	}

	/// <summary>The window height that shows all of the content, capped at the screen's working area.</summary>
	private int FittingHeight(Rectangle area)
	{
		Control content = scroller.Controls[0];
		return Math.Min(area.Height, content.GetPreferredSize(new Size(ClientSize.Width, 0)).Height + Height - ClientSize.Height + Ui.Px(this, 8));
	}

	/// <summary>Grows the window (never shrinks it) when the content gets taller, keeping it on screen.</summary>
	private void GrowToFit()
	{
		if (IsDisposed || !IsHandleCreated)
		{
			return;
		}
		Rectangle area = Screen.FromControl(this).WorkingArea;
		int height = FittingHeight(area);
		if (height > Height)
		{
			Height = height;
			Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
		}
	}

	private static ComboBox DropDown() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };

	private static TextBox Field(string text = "") => new TextBox { Dock = DockStyle.Fill, Text = text };

	internal void UpdateButtons()
	{
		bool idle = !busy;
		refresh.Enabled = idle;
		acquire.Enabled = idle && File.Exists(GoAcquisition.ExecutablePath) && snapshot != null && source.SelectedItem != null && output.SelectedItem != null &&
			new[] { caseNumber, evidenceNumber, uniqueDescription, examiner, imageName }.All(box => !string.IsNullOrWhiteSpace(box.Text));
		cancel.Enabled = busy && cancellation != null;
		verifyImage.Enabled = idle && File.Exists(GoAcquisition.ExecutablePath);
		verifySource.Enabled = idle;
		bool e01 = imageFormat.SelectedItem as string == "E01";
		foreach (Control control in new Control[] { source, output, imageName, imageFormat, readPolicy, caseNumber, evidenceNumber, uniqueDescription, examiner, notes })
		{
			control.Enabled = idle;
		}
		compression.Enabled = idle && e01;
		segmentSize.Enabled = idle && e01;
		if (decryptedSource != null)
		{
			source.Enabled = false;
			readPolicy.Enabled = false;
		}
	}

	internal async Task RefreshDisks()
	{
		busy = true;
		progress.Value = 0;
		UpdateButtons();
		try
		{
			int? previousSource = (source.SelectedItem as SourceChoice)?.Disk.Number;
			string previousOutput = output.SelectedItem as string;
			snapshot = await Task.Run(() => ManagerConnection.Call(IpcProtocol.Snapshot).Snapshot);
			source.Items.Clear();
			foreach (Disk disk in snapshot.Disks.Where(d => d.Known && DiskRoles.Of(d, snapshot.BootNumber) == DiskRole.Evidence))
			{
				if (decryptedDisk != null && (disk.Number != decryptedDisk.Number || disk.Identity != decryptedDisk.Identity)) { continue; }
				source.Items.Add(new SourceChoice(disk));
			}
			int sourceIndex = source.Items.Cast<SourceChoice>().ToList().FindIndex(c => c.Disk.Number == previousSource);
			source.SelectedIndex = source.Items.Count == 0 ? -1 : Math.Max(0, sourceIndex);
			output.Items.Clear();
			outputDisks.Clear();
			foreach (string root in Directory.GetLogicalDrives())
			{
				int[] extents;
				try
				{
					extents = storage.Extents(root);
				}
				catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
				{
					continue; // Optical, RAM and network drives have no disk extents.
				}
				if (extents.Length == 1 && snapshot.Disks.Any(d => d.Number == extents[0] && DiskRoles.Of(d, snapshot.BootNumber) == DiskRole.Destination))
				{
					output.Items.Add(root);
					outputDisks[root] = extents[0];
				}
			}
			int outputIndex = previousOutput == null ? -1 : output.Items.IndexOf(previousOutput);
			output.SelectedIndex = output.Items.Count == 0 ? -1 : Math.Max(0, outputIndex);
			status.Text = output.Items.Count == 0 ? "Mount an output disk read/write in Disk Tool, then refresh here."
				: source.Items.Count == 0 ? "No read-only source disks are available. Mount a source read-only, then refresh."
				: "Ready. Enter Case Number, Evidence Number, Unique Description, Examiner and Image Name (all required), then choose the source disk and output volume.";
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is TimeoutException || ex is System.ComponentModel.Win32Exception)
		{
			snapshot = null;
			source.Items.Clear();
			output.Items.Clear();
			status.Text = ex.Message;
			Ui.ShowError(this, "Imager", ex);
		}
		finally
		{
			busy = false;
			UpdateButtons();
		}
	}

	private AcquisitionOptions ReadOptions()
	{
		SegmentChoice segment = (SegmentChoice)segmentSize.SelectedItem;
		return new AcquisitionOptions
		{
			Root = output.SelectedItem as string,
			ImageName = imageName.Text,
			CaseNumber = caseNumber.Text.Trim(),
			EvidenceNumber = evidenceNumber.Text.Trim(),
			UniqueDescription = uniqueDescription.Text.Trim(),
			Examiner = examiner.Text.Trim(),
			Notes = notes.Text.Trim(),
			Format = imageFormat.SelectedItem as string == "E01" ? AcquisitionFormat.E01 : AcquisitionFormat.Raw,
			ReadPolicy = readPolicy.SelectedIndex == 1 ? "recovery" : "strict",
			Compression = ((string)compression.SelectedItem).ToLowerInvariant(),
			SegmentSize = segment.SingleFile ? AcquisitionOptions.DefaultSegmentSize : segment.Bytes,
			SingleFile = segment.SingleFile,
			VerifySource = verifySource.Checked
		};
	}

	internal async Task Acquire()
	{
		if (busy)
		{
			return;
		}
		SourceChoice choice = source.SelectedItem as SourceChoice;
		AcquisitionOptions options = ReadOptions();
		busy = true;
		cancellation = new CancellationTokenSource();
		lastProgress = DateTime.MinValue;
		progress.Value = 0;
		UpdateButtons();
		try
		{
			Require.That(choice != null && options.Root != null, "Select one source disk and an output volume.");
			options.Validate();
			string directory = Path.Combine(options.Root, options.ImageName);
			Require.That(!Directory.Exists(directory) && !File.Exists(directory), "The output folder or file already exists. Choose a different Image Name; existing evidence is never overwritten.");
			int sourceNumber = choice.Disk.Number;
			int destination = outputDisks[options.Root];
			AccessSnapshot displayed = snapshot;
			CancellationToken token = cancellation.Token;
			AcquisitionResult result = await Task.Run(() =>
			{
				using ManagerLease lease = new ManagerLease();
				using (Power.PreventSleep())
				{
					Require.Unchanged(displayed, lease.Snapshot, new[] { sourceNumber, destination });
					if (decryptedDisk != null) { Require.SameDisk(decryptedDisk, choice.Disk); }
					Require.That(storage.Extents(options.Root).SequenceEqual(new[] { destination }), "Output volume changed. Refresh before acquisition.");
					return FlatWorkflow.Run(storage, lease.Snapshot, sourceNumber, options, token, ReportProgress, lease.Check, decryptedSource);
				}
			});
			if (result.SourceMatched)
			{
				status.Text = "Verified image: " + result.ImagePath + " | Report: " + result.ReportPath;
			}
			else
			{
				status.Text = "Acquired WITH READ ERRORS - substituted image verified; NOT an exact source match. Report: " + result.ReportPath;
			}
			if (result.SourceRecheck != null)
			{
				status.Text += Environment.NewLine + "Source re-read: " + result.SourceRecheck;
			}
			// One window with the final status and every hash, so the result cannot be missed (it also
			// carries the read-error and source re-read warnings that used to be separate message boxes).
			Disk acquired = choice.Disk;
			CompletionWindow.Show(this, result, "Disk " + acquired.Number + ": " + acquired.Model + ", serial " + (acquired.Serial == "" ? "unavailable" : acquired.Serial) +
				", " + acquired.CapacityText + (decryptedDisk != null ? " (BitLocker decrypted partition)" : ""));
		}
		catch (Exception ex)
		{
			progress.Value = 0;
			status.Text = "Stopped: " + ex.Message.Split('\r', '\n')[0];
			Ui.ShowError(this, "Imager", ex);
		}
		finally
		{
			cancellation.Dispose();
			cancellation = null;
			busy = false;
			UpdateButtons();
		}
	}

	/// <summary>Re-reads an existing image and compares it with its stored and reported hashes.</summary>
	internal async Task VerifyImage()
	{
		if (busy)
		{
			return;
		}
		using OpenFileDialog dialog = new OpenFileDialog
		{
			Title = "Choose the image to verify",
			InitialDirectory = output.SelectedItem is string root && Directory.Exists(root) ? root : "",
			Filter = "Disk images (*.E01;*.raw;*.dd;*.img;*.001)|*.E01;*.raw;*.dd;*.img;*.001|All files (*.*)|*.*",
			CheckFileExists = true
		};
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		busy = true;
		cancellation = new CancellationTokenSource();
		progress.Value = 0;
		UpdateButtons();
		status.Text = "Verifying " + dialog.FileName + "...";
		try
		{
			CancellationToken token = cancellation.Token;
			string path = dialog.FileName;
			BackendVerification result = await Task.Run(() => GoVerification.Run(path, token, (done, total) => ReportProgress(done, total, "Verifying image")));
			progress.Value = progress.Maximum;
			string text = GoVerification.Describe(result);
			status.Text = (result.verified ? "Image verified: " : "Image NOT verified: ") + path;
			VerificationWindow.Show(this, text, path, result.verified);
		}
		catch (OperationCanceledException)
		{
			progress.Value = 0;
			status.Text = "Verification cancelled.";
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is System.ComponentModel.Win32Exception)
		{
			progress.Value = 0;
			status.Text = "Verification failed: " + ex.Message.Split('\r', '\n')[0];
			Ui.ShowError(this, "Imager", ex);
		}
		finally
		{
			cancellation.Dispose();
			cancellation = null;
			busy = false;
			UpdateButtons();
		}
	}

	private void ReportProgress(long bytes, long size, string phase)
	{
		if (DateTime.UtcNow - lastProgress < TimeSpan.FromMilliseconds(150) && bytes != size)
		{
			return;
		}
		lastProgress = DateTime.UtcNow;
		if (IsHandleCreated && !IsDisposed)
		{
			BeginInvoke(new Action(() =>
			{
				progress.Value = (int)Math.Min(100, bytes * 100.0 / size);
				status.Text = phase + ": " + bytes.ToString("N0") + " bytes";
			}));
		}
	}

	/// <summary>Renders the window with synthetic values to a PNG; no disk is queried.</summary>
	public void RenderPreview(string path)
	{
		caseNumber.Text = "CASE-2026-001";
		evidenceNumber.Text = "EVIDENCE-001";
		uniqueDescription.Text = "Laptop SSD";
		examiner.Text = "Jane Examiner";
		notes.Text = "Optional acquisition notes";
		source.Items.Add(new SourceChoice(new Disk { Number = 1, Model = "NVMe source", Serial = "SOURCE-001", Identity = "preview", Size = 549755813888L, SectorSize = 512, Offline = false, ReadOnly = true }));
		source.SelectedIndex = 0;
		output.Items.Add("D:\\");
		output.SelectedIndex = 0;
		snapshot = new AccessSnapshot();
		status.Text = "Preview only. No disks queried or changed.";
		Opacity = 0;
		ShowInTaskbar = false;
		Show();
		UpdateButtons();
		Application.DoEvents();
		using (Bitmap bitmap = new Bitmap(Width, Height))
		{
			DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
			bitmap.Save(path, ImageFormat.Png);
		}
		Hide();
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			storage.Dispose();
		}
		base.Dispose(disposing);
	}
}
