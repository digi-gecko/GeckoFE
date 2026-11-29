using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>
/// A read-only hardware summary written to GeckoFE.log, so a missing disk or a device that does not
/// work can be diagnosed from the log alone: the computer and its clock, power, the disks as Windows
/// sees them, the storage controllers with the driver bound to each (the first thing to check when an
/// internal disk is missing) and every device with a Plug and Play problem. It only queries WMI; it
/// reads no disk contents and changes nothing.
/// </summary>
internal static class HardwareReport
{
	/// <summary>Writes the report on a background thread (WMI can take several seconds in WinPE).</summary>
	public static void LogInBackground(string occasion)
	{
		Task.Run(() =>
		{
			try
			{
				Log.Info("Hardware", Build(occasion));
			}
			catch (Exception ex)
			{
				// A diagnostic must never disturb the session.
				Log.Error("Hardware", "Hardware report failed.", ex);
			}
		});
	}

	internal static string Build(string occasion)
	{
		StringBuilder text = new StringBuilder("Hardware report (" + occasion + ")");
		Section(text, "Computer", () =>
		{
			List<string> lines = Query("Win32_ComputerSystem", "Manufacturer, Model", null)
				.Select(o => "Model: " + (Value(o, "Model").StartsWith(Value(o, "Manufacturer"), StringComparison.OrdinalIgnoreCase) ? "" : Value(o, "Manufacturer") + " ") + Value(o, "Model")).ToList();
			lines.AddRange(Query("Win32_BIOS", "SMBIOSBIOSVersion, ReleaseDate", null)
				.Select(o => "Firmware: " + Value(o, "SMBIOSBIOSVersion") + (Value(o, "ReleaseDate") == "" ? "" : ", " + Date(Value(o, "ReleaseDate")))));
			lines.Add("Windows: " + Environment.OSVersion.Version + (WindowsPE.IsRunning() ? " (Windows PE)" : ""));
			TimeZoneInfo zone = TimeZoneInfo.Local;
			lines.Add("Clock: local " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + ", UTC " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + ", time zone " + ZoneName(zone));
			return lines;
		});
		Section(text, "Power", () =>
		{
			List<string> lines = new List<string> { BatteryStatus.Read().Description };
			lines.AddRange(Query("Win32_Battery", "Name, Status, EstimatedChargeRemaining, PNPDeviceID", null)
				.Select(o => "Battery device: " + Value(o, "Name") + ", " + Value(o, "EstimatedChargeRemaining") + "%, status " + Value(o, "Status") + (Value(o, "PNPDeviceID") == "" ? "" : " (" + Value(o, "PNPDeviceID") + ")")));
			return lines;
		});
		Section(text, "Disks", () => Query("Win32_DiskDrive", "Index, Model, InterfaceType, Size, BytesPerSector, MediaLoaded, Status, PNPDeviceID", null)
			.OrderBy(o => Number(Value(o, "Index")))
			.Select(o => "Disk " + Value(o, "Index") + ": " + Value(o, "Model") + ", " + Value(o, "InterfaceType") + ", " +
				(ulong.TryParse(Value(o, "Size"), out ulong size) ? (size / 1_000_000_000.0).ToString("0.0") + " GB" : "size unknown") +
				", " + Value(o, "BytesPerSector") + "-byte sectors, media " + (Value(o, "MediaLoaded") == "True" ? "loaded" : "not loaded") +
				", status " + Value(o, "Status") + " (" + Value(o, "PNPDeviceID") + ")")
			.ToList());
		// Windows PE has no Win32_PnPSignedDriver, so the driver is found from the device's service and its file.
		Section(text, "Storage controllers and their drivers", () => Query("Win32_PnPEntity", "Name, DeviceID, Service, ConfigManagerErrorCode",
				"ClassGuid = '" + StorageControllers + "' OR ClassGuid = '" + DiskControllers + "'")
			.Select(o => (Value(o, "Name") == "" ? "(no name)" : Value(o, "Name")) + ": " + Value(o, "DeviceID") + "; " + Driver(Value(o, "Service")) +
				(Value(o, "ConfigManagerErrorCode") is "" or "0" ? "" : ", problem code " + Value(o, "ConfigManagerErrorCode") + Problem(Value(o, "ConfigManagerErrorCode"))))
			.ToList());
		Section(text, "Devices with problems", () =>
		{
			List<string> lines = Query("Win32_PnPEntity", "Name, DeviceID, PNPClass, ConfigManagerErrorCode", "ConfigManagerErrorCode <> 0")
				.Select(o => (Value(o, "Name") == "" ? "(no name)" : Value(o, "Name")) + ": " + Value(o, "DeviceID") + (Value(o, "PNPClass") == "" ? "" : ", class " + Value(o, "PNPClass")) +
					", problem code " + Value(o, "ConfigManagerErrorCode") + Problem(Value(o, "ConfigManagerErrorCode")))
				.ToList();
			return lines.Count == 0 ? new List<string> { "None." } : lines;
		});
		return text.ToString();
	}

	/// <summary>Adds one titled section; a section that cannot be read says why instead of failing the report.</summary>
	private static void Section(StringBuilder text, string title, Func<List<string>> lines)
	{
		text.Append("\r\n  ").Append(title).Append(':');
		try
		{
			List<string> found = lines();
			foreach (string line in found.Count == 0 ? new List<string> { "None found." } : found)
			{
				text.Append("\r\n    ").Append(line);
			}
		}
		catch (Exception ex) when (ex is ManagementException || ex is System.Runtime.InteropServices.COMException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
		{
			text.Append("\r\n    Could not be read: ").Append(ex.Message);
		}
	}

	private static List<ManagementBaseObject> Query(string wmiClass, string properties, string where)
	{
		using ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\cimv2",
			"SELECT " + properties + " FROM " + wmiClass + (where == null ? "" : " WHERE " + where));
		using ManagementObjectCollection results = searcher.Get();
		return results.Cast<ManagementBaseObject>().ToList();
	}

	/// <summary>Device setup classes: SCSI and RAID controllers (NVMe, Intel VMD/RST), and IDE/ATA/AHCI controllers.</summary>
	private const string StorageControllers = "{4D36E97B-E325-11CE-BFC1-08002BE10318}", DiskControllers = "{4D36E96A-E325-11CE-BFC1-08002BE10318}";

	/// <summary>The driver a device is bound to: its service, and the version of the service's driver file.</summary>
	internal static string Driver(string service)
	{
		if (service == "")
		{
			return "no driver bound";
		}
		string file = System.IO.Path.Combine(Environment.SystemDirectory, "drivers", service + ".sys");
		string version = System.IO.File.Exists(file) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(file).FileVersion ?? "" : "";
		// Microsoft's versions end in a build label such as (WinBuild.160101.0800); the number is what matters.
		return "driver " + service + (version.Trim() == "" ? "" : " " + version.Trim().Split(' ')[0]);
	}

	/// <summary>The time zone's name where Windows has one (Windows PE often has none), and always its UTC offset.</summary>
	internal static string ZoneName(TimeZoneInfo zone)
	{
		string name = zone.Id == "Local" ? zone.StandardName : zone.Id;
		string offset = "UTC" + (zone.BaseUtcOffset < TimeSpan.Zero ? "-" : "+") + zone.BaseUtcOffset.ToString("hh\\:mm");
		return string.IsNullOrWhiteSpace(name) || name == "Local" ? offset : name + " (" + offset + ")";
	}

	private static string Value(ManagementBaseObject item, string property) => (item[property]?.ToString() ?? "").Trim();

	private static int Number(string value) => int.TryParse(value, out int number) ? number : int.MaxValue;

	/// <summary>A WMI date (yyyyMMdd...) as yyyy-MM-dd.</summary>
	private static string Date(string wmi) => wmi.Length >= 8 ? wmi.Substring(0, 4) + "-" + wmi.Substring(4, 2) + "-" + wmi.Substring(6, 2) : wmi;

	/// <summary>The meaning of the commonest Device Manager problem codes.</summary>
	internal static string Problem(string code) => code switch
	{
		"1" => " (not configured correctly)",
		"10" => " (cannot start)",
		"18" => " (driver needs reinstalling)",
		"22" => " (disabled)",
		"28" => " (no driver installed)",
		"31" => " (driver could not be loaded)",
		"39" => " (driver missing or damaged)",
		"43" => " (stopped after reporting a problem)",
		"52" => " (driver signature could not be verified)",
		_ => ""
	};
}
