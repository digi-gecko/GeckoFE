using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Text.Json;

namespace GeckoFE;

/// <summary>The machine's TPM as reported by WMI (root\CIMV2\Security\MicrosoftTpm).</summary>
public sealed class TpmInfo
{
	public const string VendorFile = "tpm-vendors.json";

	/// <summary>
	/// Windows does not report the TPM type, so it is inferred from the vendor ID, using the list
	/// BitQuery also reads. A vendor on neither list is reported as unknown, never guessed, as a
	/// wrong type could mislead an examiner.
	/// </summary>
	private static readonly Lazy<(HashSet<string> Discrete, HashSet<string> Firmware)> Vendors =
		new Lazy<(HashSet<string>, HashSet<string>)>(() => LoadVendors(Path.Combine(Paths.ToolsDirectory, VendorFile)));

	private static readonly Lazy<TpmInfo> System = new Lazy<TpmInfo>(Query);

	public bool Present { get; private set; }

	/// <summary>"Discrete", "Firmware", "Unknown" or "None".</summary>
	public string Type { get; private set; } = "None";

	public string SpecVersion { get; private set; } = "";

	public string ManufacturerId { get; private set; } = "";

	public string ManufacturerVersion { get; private set; } = "";

	/// <summary>For example "Discrete 2.0 (IFX 7.2)".</summary>
	public string Summary { get; private set; } = "Not present";

	/// <summary>The machine's TPM, queried once per session.</summary>
	public static TpmInfo Current => System.Value;

	private static TpmInfo Query()
	{
		TpmInfo info = new TpmInfo();
		try
		{
			ManagementScope scope = new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftTpm");
			scope.Connect();
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_Tpm"));
			using ManagementObjectCollection tpms = searcher.Get();
			foreach (ManagementObject tpm in tpms)
			{
				using (tpm)
				{
					info.Describe(tpm);
				}
				break;
			}
		}
		catch (Exception ex) when (ex is ManagementException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException)
		{
			info.Present = false;
			info.Summary = "Unavailable: " + ex.Message;
			Log.Error("TPM", "System TPM query failed.", ex);
		}
		return info;
	}

	private void Describe(ManagementObject tpm)
	{
		Present = true;
		string manufacturer = tpm["ManufacturerId"] == null ? "" : DecodeManufacturerId(Convert.ToUInt32(tpm["ManufacturerId"], CultureInfo.InvariantCulture));
		if (string.IsNullOrWhiteSpace(manufacturer) && tpm["ManufacturerIdTxt"] != null)
		{
			manufacturer = Convert.ToString(tpm["ManufacturerIdTxt"], CultureInfo.InvariantCulture).Trim();
		}
		ManufacturerId = manufacturer;
		ManufacturerVersion = Convert.ToString(tpm["ManufacturerVersion"], CultureInfo.InvariantCulture)?.Trim() ?? "";
		// SpecVersion is "2.0, 0, 1.59": the first value is the TPM family.
		SpecVersion = (Convert.ToString(tpm["SpecVersion"], CultureInfo.InvariantCulture) ?? "").Split(',')[0].Trim();
		Type = TypeOf(ManufacturerId);
		StringBuilder summary = new StringBuilder(Type == "Unknown" ? "Unknown type" : Type);
		if (SpecVersion != "")
		{
			summary.Append(' ').Append(SpecVersion);
		}
		if (ManufacturerId != "")
		{
			summary.Append(" (").Append(ManufacturerId);
			if (ManufacturerVersion != "")
			{
				summary.Append(' ').Append(ManufacturerVersion);
			}
			summary.Append(')');
		}
		Summary = summary.ToString();
	}

	/// <summary>"Discrete" or "Firmware" for a vendor known for that kind of TPM, otherwise "Unknown".</summary>
	public static string TypeOf(string manufacturerId) => TypeOf(manufacturerId, Vendors.Value);

	public static string TypeOf(string manufacturerId, (HashSet<string> Discrete, HashSet<string> Firmware) vendors) =>
		vendors.Discrete.Contains(manufacturerId) ? "Discrete" : vendors.Firmware.Contains(manufacturerId) ? "Firmware" : "Unknown";

	/// <summary>Reads the vendor lists; a missing or damaged file leaves them empty, so every TPM shows as unknown.</summary>
	public static (HashSet<string> Discrete, HashSet<string> Firmware) LoadVendors(string path)
	{
		HashSet<string> discrete = new HashSet<string>(StringComparer.OrdinalIgnoreCase), firmware = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
			foreach (JsonProperty vendor in document.RootElement.GetProperty("Discrete").EnumerateObject())
			{
				discrete.Add(vendor.Name);
			}
			foreach (JsonProperty vendor in document.RootElement.GetProperty("Firmware").EnumerateObject())
			{
				firmware.Add(vendor.Name);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException)
		{
			Log.Error("TPM", "The TPM vendor list could not be read: " + path, ex);
			discrete.Clear();
			firmware.Clear();
		}
		return (discrete, firmware);
	}

	/// <summary>Decodes the four ASCII characters packed into a TPM vendor ID.</summary>
	public static string DecodeManufacturerId(uint id)
	{
		if (id == 0)
		{
			return "";
		}
		byte[] bytes = BitConverter.GetBytes(id);
		Array.Reverse(bytes);
		StringBuilder text = new StringBuilder();
		foreach (byte b in bytes)
		{
			if (b >= 32 && b <= 126)
			{
				text.Append((char)b);
			}
		}
		return text.ToString().Trim();
	}
}
