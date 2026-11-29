using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// Saves the whole screen as a PNG on the writable destination (GeckoFE Screenshots\), with its
/// time and SHA-256 appended to screenshots.txt there, for documenting what was on screen.
/// Without a destination it saves to X:, which is lost at shutdown, and says so.
/// </summary>
internal static class Screenshot
{
	public const string Folder = "GeckoFE Screenshots";

	public static string Fallback => Path.Combine(Paths.WindowsDirectory, "Temp", Folder);

	/// <summary>The volumes on writable, online, non-boot disks: the acquisition destinations.</summary>
	public static List<string> Destinations(AccessSnapshot snapshot) =>
		snapshot.Disks.Where(d => d.Known && !d.NoMedia && d.Number != snapshot.BootNumber && d.Offline == false && d.ReadOnly == false)
			.SelectMany(d => d.Volumes).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();

	/// <summary>How a destination is shown in the choice: drive, volume label, disk model and size, e.g. "F:\  REPOSITORY  -  Samsung Portable SSD T5, 931.5 GiB".</summary>
	internal static string Describe(AccessSnapshot snapshot, string root)
	{
		Disk disk = snapshot.Disks.FirstOrDefault(d => d.Volumes.Contains(root, StringComparer.OrdinalIgnoreCase));
		string label = "";
		try
		{
			label = new DriveInfo(root).VolumeLabel;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			// A label is a convenience; the drive and disk still identify it.
		}
		return root + (label == "" ? "" : "  " + label) + (disk == null ? "" : "  -  " + disk.Model + ", " + disk.CapacityText);
	}

	/// <summary>Captures the screen now, then asks where to save only if there is a choice.</summary>
	public static void Take(IWin32Window owner)
	{
		Rectangle screen = SystemInformation.VirtualScreen;
		using Bitmap image = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb);
		using (Graphics graphics = Graphics.FromImage(image))
		{
			graphics.CopyFromScreen(screen.Location, Point.Empty, screen.Size);
		}
		DateTime taken = DateTime.Now;
		List<string> destinations;
		AccessSnapshot snapshot = null;
		try
		{
			snapshot = ManagerConnection.Call(IpcProtocol.Snapshot).Snapshot;
			destinations = Destinations(snapshot);
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is TimeoutException)
		{
			Log.Error("Desktop", "The destination for a screenshot could not be found.", ex);
			destinations = new List<string>();
		}
		string root = destinations.Count == 1 ? destinations[0] : destinations.Count > 1 ? Choose(owner, destinations.ToDictionary(r => Describe(snapshot, r), r => r)) : null;
		if (destinations.Count > 1 && root == null)
		{
			return; // the examiner cancelled
		}
		string folder = root == null ? Fallback : Path.Combine(root, Folder);
		try
		{
			string path = Save(image, folder, taken);
			MessageBox.Show(owner, (root == null
					? "No writable destination is mounted, so the screenshot was saved on the boot drive (X:), which is lost at shutdown. Copy it before shutting down:\n\n"
					: "Screenshot saved:\n\n") + path,
				"Screenshot", MessageBoxButtons.OK, root == null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.ExternalException)
		{
			Ui.ShowError(owner, "Desktop", new InvalidOperationException("The screenshot could not be saved to " + folder + ": " + ex.Message, ex));
		}
	}

	/// <summary>Writes the PNG under a new name and logs its time and SHA-256; returns its path.</summary>
	public static string Save(Image image, string folder, DateTime taken)
	{
		Directory.CreateDirectory(folder);
		string name = "Screenshot-" + taken.ToString("yyyyMMdd-HHmmss-fff") + ".png";
		string path = Path.Combine(folder, name);
		using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
		{
			image.Save(file, ImageFormat.Png);
		}
		string hash;
		using (FileStream file = File.OpenRead(path))
		{
			hash = Convert.ToHexString(SHA256.HashData(file));
		}
		File.AppendAllText(Path.Combine(folder, "screenshots.txt"),
			taken.ToString("dd/MM/yyyy HH:mm:ss") + " " + Clock.ZoneName(taken, TimeZoneInfo.Local) + " (" + taken.ToUniversalTime().ToString("HH:mm:ss") + " UTC)  " +
			name + "  SHA-256 " + hash + Environment.NewLine);
		Log.Info("Desktop", "Screenshot saved: " + path + " SHA-256 " + hash);
		return path;
	}

	/// <summary>Asks which destination to use; each is listed by its description and the chosen one's drive is returned.</summary>
	private static string Choose(IWin32Window owner, Dictionary<string, string> destinations)
	{
		using Form form = new Form();
		form.SuspendLayout();
		Ui.Prepare(form, "Save screenshot to");
		Ui.SizeDialog(form, 560, 260, 400, 200);
		ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
		list.Items.AddRange(destinations.Keys.Cast<object>().ToArray());
		list.SelectedIndex = 0;
		Button save = Ui.Button("Save", null, Ui.Accent);
		save.DialogResult = DialogResult.OK;
		Button cancel = Ui.Button("Cancel");
		cancel.DialogResult = DialogResult.Cancel;
		list.DoubleClick += (s, e) => form.DialogResult = DialogResult.OK;
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
		buttons.Controls.AddRange(new Control[] { cancel, save });
		Panel content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
		content.Controls.Add(list);
		content.Controls.Add(buttons);
		form.Controls.Add(content);
		form.AcceptButton = save;
		form.CancelButton = cancel;
		form.ResumeLayout(performLayout: false);
		return form.ShowDialog(owner) == DialogResult.OK ? destinations[(string)list.SelectedItem] : null;
	}

	/// <summary>A camera glyph for the taskbar button, drawn so no icon file is needed.</summary>
	public static Bitmap Glyph(int size, Color colour)
	{
		Bitmap glyph = new Bitmap(size, size);
		using Graphics g = Graphics.FromImage(glyph);
		g.SmoothingMode = SmoothingMode.AntiAlias;
		using Pen pen = new Pen(colour, Math.Max(1.5f, size / 12f));
		float u = size / 24f;
		g.DrawRectangle(pen, 3 * u, 7 * u, 18 * u, 12 * u);
		g.DrawLine(pen, 8 * u, 7 * u, 10 * u, 4 * u);
		g.DrawLine(pen, 10 * u, 4 * u, 14 * u, 4 * u);
		g.DrawLine(pen, 14 * u, 4 * u, 16 * u, 7 * u);
		g.DrawEllipse(pen, 8.5f * u, 9.5f * u, 7 * u, 7 * u);
		return glyph;
	}
}
