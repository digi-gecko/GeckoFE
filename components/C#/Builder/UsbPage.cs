using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// The Builder wizard's last page: chooses a USB disk and writes the builder's built media to it
/// (<see cref="UsbWriter"/>), then shows the result in place of the disk list.
/// </summary>
internal sealed class UsbPage : UserControl
{
	private readonly BuilderFolder builder;

	private readonly Form owner;

	private readonly ListView disks = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };

	private readonly Panel area = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };

	private readonly TableLayoutPanel setup = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };

	private readonly ComboBox scheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420, Margin = new Padding(0, 8, 0, 0) };

	private readonly CheckBox understood = new CheckBox { AutoSize = true, Text = "I understand that everything on the chosen disk will be erased.", Margin = new Padding(0, 8, 0, 4) };

	private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000, Margin = new Padding(0, 6, 0, 2) };

	internal readonly Label status = new WrapLabel { Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 0, 4) };

	private readonly Button write;

	private readonly Button refresh;

	private readonly Button cancel;

	private CancellationTokenSource writing;

	private bool sized;

	/// <summary>Raised when a write starts or ends, so the wizard can lock or free its buttons.</summary>
	public event Action StateChanged;

	public bool Writing => writing != null;

	public UsbPage(BuilderFolder builder, Form owner)
	{
		this.builder = builder;
		this.owner = owner;
		Dock = DockStyle.Fill;
		Margin = Padding.Empty;

		Label intro = new WrapLabel
		{
			Text = "Write the build to an inserted USB. Select the appropriate partition scheme, based on the make, model and age " +
				"of the devices you plan to boot GeckoFE on.",
			Margin = new Padding(0, 0, 0, 8)
		};
		scheme.Items.AddRange(new object[] { "GPT - UEFI computers, including Surface (recommended)", "MBR - UEFI and legacy BIOS computers" });
		scheme.SelectedIndex = 0;
		FlowLayoutPanel schemeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
		schemeRow.Controls.Add(new Label { AutoSize = true, Text = "Partition scheme:", Margin = new Padding(0, 11, 8, 0) });
		schemeRow.Controls.Add(scheme);
		disks.Columns.Add("Disk");
		disks.Columns.Add("Model");
		disks.Columns.Add("Size");
		disks.Columns.Add("Serial number");
		disks.SelectedIndexChanged += (s, e) => UpdateButtons();
		understood.CheckedChanged += (s, e) => UpdateButtons();
		refresh = Ui.Button("Refresh", (s, e) => ListDisks());
		write = Ui.Button("Write", (s, e) => Write(), Ui.Danger);
		cancel = Ui.Button("Cancel", (s, e) => writing?.Cancel());
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 0) };
		buttons.Controls.AddRange(new Control[] { refresh, write, cancel });

		setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		setup.Controls.Add(schemeRow, 0, 0);
		setup.Controls.Add(understood, 0, 1);
		setup.Controls.Add(progress, 0, 2);
		setup.Controls.Add(status, 0, 3);
		setup.Controls.Add(buttons, 0, 4);
		area.Controls.Add(disks);

		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.Controls.Add(intro, 0, 0);
		layout.Controls.Add(area, 0, 1);
		layout.Controls.Add(setup, 0, 2);
		Controls.Add(layout);
		UpdateButtons();
	}

	/// <summary>Called each time the page is shown: sizes the columns once and lists the disks again.</summary>
	public void Activate()
	{
		if (!sized && disks.ClientSize.Width > 0)
		{
			int width = disks.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
			int[] percents = { 12, 48, 14, 26 };
			for (int i = 0; i < percents.Length; i++)
			{
				disks.Columns[i].Width = width * percents[i] / 100;
			}
			sized = true;
		}
		if (!Writing && disks.Parent == area)
		{
			ListDisks();
		}
	}

	/// <summary>Asks a running write to stop; the page shows the outcome when it has.</summary>
	public void CancelWrite() => writing?.Cancel();

	private void ListDisks()
	{
		disks.Items.Clear();
		try
		{
			long media = UsbWriter.MediaBytes(builder.Media);
			List<UsbDisk> eligible = UsbWriter.Eligible(UsbWriter.Disks(), UsbWriter.DiskOf(builder.Root), media);
			foreach (UsbDisk disk in eligible)
			{
				disks.Items.Add(new ListViewItem(new[] { disk.Number.ToString(), disk.Model, UsbWriter.FormatSize(disk.Size), disk.Serial }) { Tag = disk });
			}
			status.ForeColor = SystemColors.ControlText;
			status.Text = eligible.Count == 0 ? "No USB disk found. Insert a USB disk of at least " + UsbWriter.FormatSize(Math.Max(UsbWriter.MinimumSize, media)) + " and press Refresh."
				: "Choose the USB disk to write. The build is " + UsbWriter.FormatSize(media) + ".";
		}
		catch (Exception ex) when (ex is System.Management.ManagementException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
		{
			Log.Error("Builder", "USB disks could not be listed.", ex);
			status.ForeColor = Ui.Danger;
			status.Text = "The disks could not be listed: " + ex.Message;
		}
		UpdateButtons();
	}

	private void UpdateButtons()
	{
		bool idle = writing == null;
		write.Enabled = idle && understood.Checked && disks.SelectedItems.Count == 1;
		refresh.Enabled = idle;
		disks.Enabled = idle;
		understood.Enabled = idle;
		scheme.Enabled = idle;
		cancel.Enabled = !idle;
	}

	private async void Write()
	{
		UsbDisk disk = (UsbDisk)disks.SelectedItems[0].Tag;
		UsbLayout layout = scheme.SelectedIndex == 1 ? UsbLayout.Mbr : UsbLayout.Gpt;
		if (MessageBox.Show(owner, "Erase " + disk.Description + " and write GeckoFE to it (" + layout.ToString().ToUpperInvariant() + ")?\n\nEverything on this disk will be lost.", owner.Text,
			MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
		{
			return;
		}
		string adk = Prerequisites.AdkRoot();
		string bootsect = adk == null ? null : Path.Combine(adk, "Deployment Tools", "amd64", "BCDBoot", "bootsect.exe");
		writing = new CancellationTokenSource();
		UpdateButtons();
		StateChanged?.Invoke();
		status.ForeColor = SystemColors.ControlText;
		progress.Value = 0;
		Stopwatch taken = Stopwatch.StartNew();
		try
		{
			CancellationToken token = writing.Token;
			string root = await Task.Run(() => UsbWriter.Write(disk, builder.Media, layout, bootsect,
				(done, total, file) => BeginInvoke(new Action(() =>
				{
					progress.Value = total == 0 ? 0 : (int)(done * 1000 / total);
					status.Text = file;
				})),
				message => BeginInvoke(new Action(() => status.Text = message)), token));
			progress.Value = progress.Maximum;
			Log.Info("Builder", "Write to USB finished and verified: " + disk.Description + " (" + root + ").");
			ShowWritten(taken.Elapsed, disk.Description, root, layout.ToString().ToUpperInvariant());
		}
		catch (OperationCanceledException)
		{
			progress.Value = 0;
			status.ForeColor = Ui.Danger;
			status.Text = "Cancelled. The USB disk is incomplete and will not boot correctly; write it again before use.";
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException ||
			ex is System.Management.ManagementException || ex is System.ComponentModel.Win32Exception)
		{
			Log.Error("Builder", "Write to USB failed: " + disk.Description, ex);
			progress.Value = 0;
			ShowResult(ResultBlock.Create(owner, "WRITING FAILED", false,
				new List<(string, string)> { ("USB disk:", disk.Description), ("Reason:", ex.Message) },
				"The USB disk is incomplete and will not boot correctly. Write it again before use.",
				Ui.Button("Try again", (s, e) => ShowDisks())));
		}
		finally
		{
			writing.Dispose();
			writing = null;
			UpdateButtons();
			StateChanged?.Invoke();
		}
	}

	/// <summary>The green result for a finished, verified USB disk, in place of the disk list.</summary>
	internal void ShowWritten(TimeSpan taken, string disk, string root, string layout)
	{
		Button open = Ui.Button("Open drive", (s, e) =>
		{
			try
			{
				Process.Start(new ProcessStartInfo("explorer.exe", "\"" + root + "\"") { UseShellExecute = true });
			}
			catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
			{
				MessageBox.Show(owner, "Could not open " + root + ": " + ex.Message, owner.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
			}
		});
		ShowResult(ResultBlock.Create(owner, "USB DISK WRITTEN", true, ResultBlock.UsbDetails(taken, disk, root, layout), ResultBlock.Reminder,
			open, Ui.Button("Write another USB disk", (s, e) => ShowDisks())));
	}

	private void ShowResult(Control block)
	{
		area.Controls.Clear();
		area.Controls.Add(block);
		setup.Visible = false;
	}

	private void ShowDisks()
	{
		foreach (Control old in area.Controls.Cast<Control>().ToArray())
		{
			if (old != disks)
			{
				old.Dispose();
			}
		}
		area.Controls.Clear();
		area.Controls.Add(disks);
		setup.Visible = true;
		understood.Checked = false;
		progress.Value = 0;
		ListDisks();
	}
}
