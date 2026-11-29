using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// Usage: GeckoFE.Preview.exe &lt;output folder&gt;. Renders each dialog at this computer's DPI to
/// &lt;name&gt;.png and lists the window sizes in sizes.txt. Set Windows to 200% to check high-DPI
/// layout. No disk is queried or changed; fixtures (INF files, GeckoFE Builder) are made in %TEMP%.
/// WinPEExplorer's dialogs are included when its Release build exists.
/// </summary>
internal static class Program
{
	private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	[STAThread]
	private static int Main(string[] args)
	{
		UiStartup.Run();
		if (args.Length != 1)
		{
			MessageBox.Show("Usage: GeckoFE.Preview.exe <output folder>", "GeckoFE Preview");
			return 1;
		}
		string output = Directory.CreateDirectory(args[0]).FullName;
		string fixtures = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "GeckoFE-Preview-" + Guid.NewGuid().ToString("N"))).FullName;
		string report = Path.Combine(output, "sizes.txt");
		File.WriteAllText(report, "");
		try
		{
			string drivers = DriverFixture(fixtures);
			string builder = BuilderFixture(fixtures, drivers);
			List<(string Name, Func<Form> Create)> forms = new List<(string, Func<Form>)>
			{
				Dialog("StartupWarning", StartupWarning.Create),
				Dialog("MountReadWriteWarning", () => WriteConfirm.Create("Disk 2: Samsung Portable SSD T5", "S0000000000000", "931.5 GiB")),
				Dialog("DiskTool", () => new ManagerForm(preview: true)),
				Dialog("DiskImager", () => new ImagerForm(preview: true)),
				Dialog("AcquisitionComplete", () => CompletionWindow.Create(new AcquisitionResult { SourceMatched = true, ImagePath = @"F:\CASE0001_ABC1_HDD0\CASE0001_ABC1_HDD0.E01", ReportPath = @"F:\CASE0001_ABC1_HDD0\CASE0001_ABC1_HDD0.txt", Bytes = 41020260352, Started = "2026-11-15T14:33:47Z", Ended = "2026-11-15T14:51:17Z", AcquisitionHashes = new BackendHashes { MD5 = "c1240dce7ea157e03bed0de87906f9a7", SHA1 = "a9111b6c6f5ed719ebb8905bc7cce4805fae6119", SHA256 = "ae1837b5518168f4eab37359762f72e583aaea57ae58ca37d12d02f346988b1a" }, VerificationHashes = new BackendHashes { MD5 = "c1240dce7ea157e03bed0de87906f9a7", SHA1 = "a9111b6c6f5ed719ebb8905bc7cce4805fae6119", SHA256 = "ae1837b5518168f4eab37359762f72e583aaea57ae58ca37d12d02f346988b1a" } }, "Disk 1: Kingston DataTraveler 3.0, serial 0000000005, 57.7 GiB")),
				Dialog("DriverResults", DriverResults),
				Dialog("InfPicker", () => new InfPicker()),
				Dialog("LoadDriver", () => new InfPicker("Load driver", "Load", "Drivers load into this boot session only. Keep each INF with its .sys and .cat files.")),
				Dialog("InfPickerSearched", () => Searched(drivers)),
				Dialog("BuilderAddDriver", () => new InfPicker(browse: true)),
				Dialog("BuilderAddDriverSearched", () => Searched(drivers, browse: true)),
				Dialog("DesktopIcons", Icons),
				Dialog("TaskButtons", TaskButtons),
				Dialog("SystemInfoDialog", () => new SystemInfoDialog()),
				Dialog("Help", () => new HelpForm("manager")),
				Dialog("HelpLoadDriver", () => HelpAt("manager", "Load Driver")),
				Dialog("HelpExtractDriver", () => HelpAt("manager", "Extracting a driver download")),
				Dialog("HelpFtk", () => new HelpForm("ftk")),
				Dialog("HelpFtkAcquire", () => HelpAt("ftk", "Acquire an image")),
				Dialog("HelpExplorer", () => new HelpForm("explorer")),
				Dialog("HelpImager", () => new HelpForm("imager")),
				Dialog("HelpBitLocker", () => new HelpForm("bitlocker")),
				Dialog("HelpDiagnostics", () => new HelpForm("diagnostics")),
				Dialog("HelpDesktop", () => new HelpForm("desktop")),
				Dialog("Builder1Checks", () => Builder(builder, 0)),
				Dialog("Builder1Missing", () => Builder(builder, 0, "missing")),
				Dialog("Builder2Drivers", () => Builder(builder, 1)),
				Dialog("Builder3Ftk", () => Builder(builder, 2)),
				Dialog("Builder4Build", () => Builder(builder, 3)),
				Dialog("Builder4Building", () => Builder(builder, 3, "building")),
				// The smallest window, where long step results must wrap.
				Dialog("Builder4BuildingSmall", () => Builder(builder, 3, "building-small")),
				Dialog("Builder4Complete", () => Builder(builder, 3, "done")),
				// Lists this computer's real USB disks (read only); nothing is written.
				Dialog("Builder5Usb", () => Builder(builder, 4)),
				Dialog("Builder5Written", () => Builder(builder, 4, "done"))
			};
			forms.AddRange(ExplorerDialogs());
			foreach ((string name, Func<Form> create) in forms)
			{
				try
				{
					using Form form = create();
					form.Opacity = 0;
					form.ShowInTaskbar = false;
					form.Show();
					Application.DoEvents();
					using Bitmap bitmap = new Bitmap(form.Width, form.Height);
					form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
					HelpAccess.DrawOnPreview(form, bitmap);
					bitmap.Save(Path.Combine(output, name + ".png"));
					File.AppendAllText(report, name + " " + form.Size + " at " + form.DeviceDpi + " dpi" + Environment.NewLine);
					form.Hide();
				}
				catch (Exception ex) when (ex is not OutOfMemoryException)
				{
					File.AppendAllText(report, name + " FAILED " + ex.GetBaseException().Message + Environment.NewLine);
				}
			}
			return 0;
		}
		finally
		{
			Directory.Delete(fixtures, recursive: true);
		}
	}

	private static (string, Func<Form>) Dialog(string name, Func<Form> create) => (name, create);

	/// <summary>The driver load results after one driver loaded and one did not.</summary>
	private static Form DriverResults() => DriverResultsWindow.CreateResults(new[]
	{
		new DriverLoadResult { Path = @"D:\Drivers\HP\Win11_22H2\iaStorVD.inf", Loaded = true, Message = "Loaded for this session.",
			Output = @"DrvLoad: Successfully loaded D:\Drivers\HP\Win11_22H2\iaStorVD.inf." },
		new DriverLoadResult { Path = @"D:\Drivers\Other\Win10\iaStorAC.inf",
			Message = "drvload reported an error (exit code 2).\r\nCheck that the driver is for x64 and that its .sys and .cat files are beside the INF.",
			Output = "DrvLoad: Failed to load D:\\Drivers\\Other\\Win10\\iaStorAC.inf.\r\nThe system cannot find the file specified." }
	});

	/// <summary>Taskbar buttons at each width, on the taskbar's colours.</summary>
	private static Form TaskButtons()
	{
		Form form = new Form { BackColor = Color.FromArgb(32, 44, 54) };
		form.SuspendLayout();
		Ui.Prepare(form, "Task buttons");
		Ui.SizeDialog(form, 900, 120, 400, 100);
		FlowLayoutPanel row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(4) };
		int side = form.LogicalToDeviceUnits(24);
		foreach ((string title, int width) in new[] { ("FTK Imager", 120), ("", 44), ("", 44), ("", 44) })
		{
			TaskButton button = new TaskButton(side) { Title = title, Size = new Size(form.LogicalToDeviceUnits(width), form.LogicalToDeviceUnits(40)), Picture = SystemIcons.Application.ToBitmap() };
			row.Controls.Add(button);
		}
		form.Controls.Add(row);
		form.ResumeLayout(performLayout: false);
		return form;
	}

	/// <summary>Two driver packages in nested folders, as a vendor download would have them.</summary>
	private static string DriverFixture(string root)
	{
		string folder = Path.Combine(root, "Drivers");
		foreach ((string path, string inf, string cls, string version, string provider) in new[]
		{
			(@"Dell\RAID", "megasas.inf", "SCSIAdapter", "7.719.06.00", "Broadcom"),
			(@"Intel\VMD", "iaStorVD.inf", "SCSIAdapter", "19.5.1.1040", "Intel Corporation")
		})
		{
			string package = Directory.CreateDirectory(Path.Combine(folder, path)).FullName;
			File.WriteAllText(Path.Combine(package, inf), "[Version]\r\nClass=" + cls + "\r\nProvider=" + provider + "\r\nCatalogFile=driver.cat\r\nDriverVer=01/01/2026," + version + "\r\n[Manufacturer]\r\n%V%=Models,NTamd64\r\n");
			File.WriteAllText(Path.Combine(package, "driver.cat"), "preview");
		}
		return folder;
	}

	/// <summary>GeckoFE Builder with no applications, enough for the Builder window, with one extra driver.</summary>
	private static string BuilderFixture(string root, string drivers)
	{
		string builder = Directory.CreateDirectory(Path.Combine(root, "GeckoFE Builder")).FullName;
		Directory.CreateDirectory(Path.Combine(builder, "engine", "app-bundle"));
		File.WriteAllText(Path.Combine(builder, "engine", "app-bundle", "bundle.json"), "{\"Schema\":1,\"Version\":\"1.0\",\"Architecture\":\"x64\",\"DotNet\":\"10.0.13\",\"Files\":[]}");
		File.WriteAllText(Path.Combine(builder, "engine", "Build-GeckoFE.ps1"), "# preview");
		Directory.CreateDirectory(Path.Combine(builder, "engine", "components", "build"));
		File.WriteAllText(Path.Combine(builder, "engine", "components", "build", "CleanImage.ps1"), "# preview");
		File.WriteAllText(Path.Combine(builder, "engine", "components", "build", "clean-inputs.json"),
			"{\"Schema\":1,\"WindowsVersion\":\"10.0.26100.1\",\"AdkRelease\":\"10.1.26100.9457\",\"Files\":[]}");
		foreach (string ftk in BuilderFolder.FtkNames)
		{
			Directory.CreateDirectory(Path.Combine(builder, "engine", "components", ftk));
			// The repository's FTK Imager.exe, so the page shows its real version.
			string real = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..", ftk, "FTK Imager.exe"));
			string copy = Path.Combine(builder, "engine", "components", ftk, "FTK Imager.exe");
			if (File.Exists(real))
			{
				File.Copy(real, copy);
			}
			else
			{
				File.WriteAllText(copy, "preview");
			}
		}
		BuilderFolder.Open(builder).AddDriver(Path.Combine(drivers, "Dell", "RAID", "megasas.inf"));
		Directory.CreateDirectory(Path.Combine(builder, "media", "sources"));
		File.WriteAllText(Path.Combine(builder, "media", "sources", "boot.wim"), "preview");
		return builder;
	}

	/// <summary>The INF picker after a search, with the first result ticked.</summary>
	private static Form Searched(string folder, bool browse = false)
	{
		InfPicker picker = new InfPicker(browse: browse) { Opacity = 0, ShowInTaskbar = false };
		picker.Show();
		Application.DoEvents();
		if (browse)
		{
			picker.folder.Text = folder;
		}
		else
		{
			picker.location.Text = folder;
		}
		picker.StartSearch();
		DateTime until = DateTime.UtcNow.AddSeconds(20);
		while (picker.searching != null && DateTime.UtcNow < until)
		{
			Application.DoEvents();
			Thread.Sleep(20);
		}
		if (picker.results.Items.Count > 0)
		{
			picker.results.Items[0].Checked = true;
		}
		Application.DoEvents();
		return picker;
	}

	/// <summary>
	/// The Builder wizard for the fixture builder on <paramref name="page"/> (0 to 4). On the Build page,
	/// <paramref name="state"/> "building" is part-way through a build and "done" shows the result
	/// (both fed sample output); on the USB page, "done" shows a written disk.
	/// </summary>
	private static Form Builder(string builderPath, int page, string state = null)
	{
		BuilderForm form = new BuilderForm(BuilderFolder.Open(builderPath));
		form.Shown += (s, e) =>
		{
			form.GoTo(page);
			if (state == "missing")
			{
				// Sample results: three prerequisites missing, one of them administrator rights.
				form.ShowChecks(new List<Check>
				{
					new Check { Name = "Administrator rights", State = CheckState.Failed, NeedsRestart = true, Detail = "Close GeckoFE Builder, then right-click it and choose Run as administrator." },
					new Check { Name = "Windows ADK Deployment Tools", State = CheckState.Passed, Detail = "Version 10.1.26100.9457." },
					new Check { Name = "Windows PE add-on", State = CheckState.Failed, Link = Prerequisites.AdkPage, Detail = "Not installed. Install the Windows PE add-on 10.1.26100.9457 (after the ADK)." },
					new Check { Name = Prerequisites.FreeSpaceName, State = CheckState.Failed, Detail = Prerequisites.FreeSpaceDetail(9L << 30, "C:\\") + "  (Rechecked at 18:52: still failing.)" }
				});
			}
			else if (state == "building" || state == "building-small")
			{
				form.output = new BuildOutput();
				foreach (string line in new[]
				{
					@"GeckoFE x64 build - log: C:\GeckoFE Builder\build\logs\GeckoFE-x64-build-1.log",
					"[1/5] Preflight checks",
					"      414 pinned inputs verified; ADK 10.1.26100.9457, WinPE 10.0.26100.1; 1 extra driver package (14 s)",
					"[2/5] Verifying the prebuilt application bundle",
					"      GeckoFE 1.0 for x64; 249 files match bundle.json; .NET 10.0.13 (6 s)",
					"[3/5] Creating a fresh ADK workspace"
				})
				{
					form.OnLine(line);
				}
				form.status.Text = "Step 3 of 5: Creating a fresh ADK workspace... (00:41)";
				// As Build() does: the existing-build note goes once a build starts.
				form.buildSummary.Visible = false;
				if (state == "building-small")
				{
					form.Size = form.MinimumSize;
				}
			}
			else if (state == "done" && page == 3)
			{
				form.output = new BuildOutput();
				foreach (string line in new[]
				{
					"Build complete in 06:12.",
					@"  Media:      C:\GeckoFE Builder\media",
					@"  ISO:        C:\GeckoFE Builder\GeckoFE_x64.iso",
					"  SHA-256:    3f5c0e2a9b7d4c1e8f6a0b2d4e6f8a1c3e5b7d9f0a2c4e6b8d0f1a3c5e7b9d2f",
					"  Additions: 1 extra driver package (recorded in GeckoFE-Build.json on the media)."
				})
				{
					form.output.Read(line);
				}
				form.ShowPublished(TimeSpan.FromSeconds(372));
			}
			else if (state == "done" && page == 4)
			{
				form.usbPage.ShowWritten(TimeSpan.FromSeconds(214), "Disk 3: Kingston DataTraveler 3.0 (57.8 GiB, serial 0000000000005)", @"E:\", "GPT");
			}
		};
		return form;
	}

	/// <summary>A Help page scrolled so <paramref name="heading"/> is at the top.</summary>
	private static Form HelpAt(string id, string heading)
	{
		HelpForm form = new HelpForm(id);
		form.Shown += (s, e) =>
		{
			(Panel page, HelpPage content) = form.PageParts;
			HelpSection section = HelpContent.Sections[HelpContent.IndexOf(id)];
			// The height of everything above the heading, measured the way the page lays it out.
			using HelpPage above = new HelpPage { Font = content.Font };
			form.Controls.Add(above);
			above.SetSection(new HelpSection(section.Id, section.Title, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.TakeWhile(section.Blocks, b => b.Heading != heading))));
			int top = above.HeightFor(content.Width);
			form.Controls.Remove(above);
			page.AutoScrollPosition = new Point(0, Math.Max(0, top - form.LogicalToDeviceUnits(40)));
		};
		return form;
	}

	/// <summary>
	/// The desktop's shortcut tiles over the left of the wallpaper, as a 1920 x 1080 screen shows it
	/// (the real icons are in the image only).
	/// </summary>
	private static Form Icons()
	{
		Form form = new Form { BackColor = Color.FromArgb(20, 40, 70), FormBorderStyle = FormBorderStyle.None };
		string wallpaper = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\Desktop\wallpaper.jpg"));
		if (File.Exists(wallpaper))
		{
			using Image source = Image.FromFile(wallpaper);
			Bitmap screen = new Bitmap(1920, 1080);
			using (Graphics graphics = Graphics.FromImage(screen))
			{
				graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
				graphics.DrawImage(source, 0, 0, 1920, 1080);
			}
			form.BackgroundImage = screen;
			form.BackgroundImageLayout = ImageLayout.None;
		}
		Ui.Prepare(form, "Desktop icons");
		FlowLayoutPanel panel = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
		form.Controls.Add(panel);
		form.Load += (s, e) =>
		{
			int iconSize = form.LogicalToDeviceUnits(48);
			int height = DesktopIcon.HeightFor(form, iconSize, form.Font);
			foreach (Shortcut shortcut in Shortcut.All())
			{
				panel.Controls.Add(new DesktopIcon(shortcut, new Bitmap(SystemIcons.Application.ToBitmap(), iconSize, iconSize), new Size(form.LogicalToDeviceUnits(92), height))
				{
					Margin = new Padding(form.LogicalToDeviceUnits(2))
				});
			}
			form.ClientSize = new Size(form.LogicalToDeviceUnits(96) * 4 + 20, height * 2 + 40);
		};
		return form;
	}

	/// <summary>WinPEExplorer's dialogs, from its Release build beside this solution, if built.</summary>
	private static IEnumerable<(string, Func<Form>)> ExplorerDialogs()
	{
		string bin = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\WinPEExplorer\src\WinPEExplorer.App\bin\Release\net10.0-windows"));
		string app = Path.Combine(bin, "WinPEExplorer.dll");
		if (!File.Exists(app))
		{
			yield break;
		}
		Assembly explorer = Assembly.LoadFrom(app);
		Assembly core = Assembly.LoadFrom(Path.Combine(bin, "WinPEExplorer.Core.dll"));
		Type result = Assembly.LoadFrom(Path.Combine(bin, "WinPEExplorer.Hashing.dll")).GetType("WinPEExplorer.Hashing.ManifestVerificationResult", throwOnError: true);
		Form Create(string type, params object[] arguments) =>
			(Form)Activator.CreateInstance(explorer.GetType(type, throwOnError: true), Any, null, arguments, null);
		yield return ("ExplorerRename", () => Create("WinPEExplorer.App.PromptDialog", "Rename", "New name:", "example.txt", false));
		yield return ("ExplorerManifestVerification", () => Create("WinPEExplorer.App.ManifestVerificationDialog", @"D:\manifest.json", Array.CreateInstance(result, 0)));
		yield return ("ExplorerHashResults", () => Create("WinPEExplorer.App.HashResultsDialog", new List<string>(), Path.GetTempPath(),
			Activator.CreateInstance(core.GetType("WinPEExplorer.Core.ForensicAccessPolicy")), null));
	}
}
