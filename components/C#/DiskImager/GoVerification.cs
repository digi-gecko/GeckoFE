using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>
/// Checks an existing RAW or E01 image with geckoimager's verify mode: every byte is read again
/// (bypassing the file cache) and the hashes are compared with those the E01 stores and those in
/// the acquisition report beside the image. Nothing is written.
/// </summary>
public static class GoVerification
{
	private sealed class Event
	{
		public int protocol { get; set; }
		public string type { get; set; }
		public long bytes { get; set; }
		public long total { get; set; }
		public BackendVerification verification { get; set; }
		public string error { get; set; }
	}

	public static BackendVerification Run(string imagePath, CancellationToken cancel, Action<long, long> progress, string executablePath = null)
	{
		executablePath ??= GoAcquisition.ExecutablePath;
		Require.That(File.Exists(executablePath), "The acquisition backend (geckoimager.exe) is missing.");
		Require.That(File.Exists(imagePath), "The image file does not exist: " + imagePath);
		using Process process = Process.Start(new ProcessStartInfo(executablePath)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardInputEncoding = new UTF8Encoding(false),
			StandardOutputEncoding = Encoding.UTF8
		});
		Task<string> stderr = process.StandardError.ReadToEndAsync();
		process.StandardInput.WriteLine(Json.Serialize(new BackendRequest { mode = "verify", imagePath = Path.GetFullPath(imagePath) }));
		process.StandardInput.Flush();
		using CancellationTokenRegistration stop = cancel.Register(() =>
		{
			try
			{
				process.StandardInput.WriteLine("{\"type\":\"cancel\"}");
				process.StandardInput.Flush();
			}
			catch (IOException)
			{
				// It has already finished.
			}
		});
		BackendVerification result = null;
		string failure = null;
		string line;
		while ((line = process.StandardOutput.ReadLine()) != null)
		{
			Event e = Json.Deserialize<Event>(line);
			Require.That(e != null && e.protocol == 1, "Unsupported acquisition backend protocol.");
			switch (e.type)
			{
			case "progress":
				progress(e.bytes, e.total);
				break;
			case "result":
				result = e.verification;
				break;
			case "error":
				failure = e.error;
				break;
			}
		}
		if (!process.WaitForExit(10000))
		{
			process.Kill();
		}
		cancel.ThrowIfCancellationRequested();
		Require.That(result != null, "The image could not be verified: " + (failure ?? stderr.Result));
		return result;
	}

	/// <summary>The outcome as text for the examiner (and to save as a verification record).</summary>
	public static string Describe(BackendVerification v)
	{
		StringBuilder text = new StringBuilder();
		void Line(string label, string value) => text.Append((label + ":").PadRight(26)).AppendLine(value);
		text.AppendLine("GeckoFE image verification").AppendLine("==========================");
		Line("Checked (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
		Line("Image", v.image);
		Line("Format", v.format + ", " + v.bytes.ToString("N0") + " bytes" + (v.sectorSize > 0 ? ", " + v.sectorSize + "-byte sectors" : ""));
		if (v.metadata != null)
		{
			foreach ((string key, string label) in new[] { ("c", "Case Number"), ("n", "Evidence Number"), ("a", "Unique Description"), ("e", "Examiner") })
			{
				if (v.metadata.TryGetValue(key, out string value) && value != "")
				{
					Line(label, value);
				}
			}
		}
		if (v.substitutedSectors > 0)
		{
			Line("Substituted sectors", v.substitutedSectors + " (zero-filled when acquired)");
		}
		text.AppendLine();
		Line("Calculated MD5", v.computed?.MD5 ?? "");
		Line("Calculated SHA-1", v.computed?.SHA1 ?? "");
		Line("Calculated SHA-256", v.computed?.SHA256 ?? "");
		text.AppendLine();
		Line("Hashes stored in E01", v.storedMatch == null ? "Not applicable (RAW)" : v.storedMatch.Value ? "MATCH" : "DIFFERENT - the image does not match the hashes it recorded");
		Line("Acquisition report", v.report == null ? "Not found beside the image" : v.report);
		Line("Report hashes", v.reportMatch == null ? (v.report == null ? "Not compared" : "No hashes found in the report") :
			v.reportMatch.Value ? "MATCH" : "DIFFERENT - the image does not match its acquisition report");
		text.AppendLine();
		Line("Result", v.verified ? "VERIFIED - every recorded hash matches" : "NOT VERIFIED - " + v.error);
		return text.ToString();
	}
}
