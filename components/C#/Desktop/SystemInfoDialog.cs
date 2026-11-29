using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// The examined machine's identity (manufacturer, model, serial numbers, firmware) and its clock,
/// for the examiner's notes. Read from WMI; nothing on any disk is touched.
/// </summary>
internal sealed class SystemInfoDialog : Form
{
	private readonly TextBox text = new TextBox
	{
		Multiline = true,
		ReadOnly = true,
		ScrollBars = ScrollBars.Both,
		WordWrap = false,
		Dock = DockStyle.Fill,
		Font = new Font("Consolas", 10f * Ui.FallbackScale),
		Text = "Reading system information..."
	};

	internal SystemInfoDialog()
	{
		SuspendLayout();
		Ui.Prepare(this, "System information");
		Ui.SizeDialog(this, 760, 520, 480, 320);
		Button save = Ui.Button("Save to file...", (s, e) => Save());
		Button close = Ui.Button("Close", (s, e) => Close());
		FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
		buttons.Controls.AddRange(new Control[] { close, save });
		Controls.Add(text);
		Controls.Add(buttons);
		CancelButton = close;
		ResumeLayout(performLayout: false);
		Shown += async (s, e) => text.Text = await Task.Run(Collect);
	}

	public static void ShowFor(IWin32Window owner)
	{
		using SystemInfoDialog dialog = new SystemInfoDialog();
		dialog.ShowDialog(owner);
	}

	internal static string Collect()
	{
		StringBuilder report = new StringBuilder();
		DateTime local = DateTime.Now;
		report.AppendLine("GeckoFE system information");
		report.AppendLine("==========================");
		Line(report, "Recorded (machine clock)", local.ToString("dd/MM/yyyy HH:mm:ss") + " " + Clock.ZoneName(local, TimeZoneInfo.Local));
		Line(report, "Recorded (UTC)", local.ToUniversalTime().ToString("dd/MM/yyyy HH:mm:ss") + " UTC");
		report.AppendLine("  The machine clock is the computer's firmware clock read as UK local time; compare it with a reference clock.");
		report.AppendLine().AppendLine("GeckoFE image").AppendLine("-------------");
		BuildRecord record = BuildRecord.Load();
		Line(report, "Build", record?.Summary() ?? "No build record (GeckoFE-Build.json) found");
		if (record != null)
		{
			Line(report, "Additions", record.AdditionsSummary());
			Line(report, "Windows ADK", record.Adk == "" ? "Not recorded" : record.Adk);
		}
		Section(report, "Computer", "Win32_ComputerSystem", new[] { ("Manufacturer", "Manufacturer"), ("Model", "Model"), ("System type", "SystemType"), ("Memory (bytes)", "TotalPhysicalMemory") });
		Section(report, "Product", "Win32_ComputerSystemProduct", new[] { ("Serial number", "IdentifyingNumber"), ("UUID", "UUID"), ("SKU", "SKUNumber") });
		Section(report, "Baseboard", "Win32_BaseBoard", new[] { ("Manufacturer", "Manufacturer"), ("Product", "Product"), ("Serial number", "SerialNumber") });
		Section(report, "Firmware", "Win32_BIOS", new[] { ("Manufacturer", "Manufacturer"), ("Version", "SMBIOSBIOSVersion"), ("Release date", "ReleaseDate"), ("Serial number", "SerialNumber") });
		Section(report, "Processor", "Win32_Processor", new[] { ("Name", "Name"), ("Cores", "NumberOfCores"), ("Logical processors", "NumberOfLogicalProcessors") });
		return report.ToString();
	}

	private static void Section(StringBuilder report, string title, string wmiClass, IEnumerable<(string Label, string Property)> fields)
	{
		report.AppendLine().AppendLine(title).AppendLine(new string('-', title.Length));
		try
		{
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT * FROM " + wmiClass);
			using ManagementObjectCollection results = searcher.Get();
			foreach (ManagementObject item in results)
			{
				using (item)
				{
					foreach ((string label, string property) in fields)
					{
						object value = item[property];
						string shown = value == null ? "Not reported" : Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
						if (property == "ReleaseDate" && value != null)
						{
							shown = ManagementDateTimeConverter.ToDateTime(shown).ToString("dd/MM/yyyy");
						}
						Line(report, label, shown == "" ? "Not reported" : shown);
					}
				}
			}
		}
		catch (Exception ex) when (ex is ManagementException || ex is System.Runtime.InteropServices.COMException || ex is UnauthorizedAccessException)
		{
			Line(report, "Unavailable", ex.Message);
		}
	}

	private static void Line(StringBuilder report, string label, string value)
	{
		report.Append("  ").Append((label + ":").PadRight(26)).AppendLine(value);
	}

	private void Save()
	{
		using SaveFileDialog dialog = new SaveFileDialog
		{
			Title = "Save system information",
			Filter = "Text files (*.txt)|*.txt",
			FileName = "SystemInformation-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
			AutoUpgradeEnabled = false
		};
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		try
		{
			File.WriteAllText(dialog.FileName, text.Text.Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.UTF8);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Ui.ShowError(this, "Desktop", ex);
		}
	}
}
