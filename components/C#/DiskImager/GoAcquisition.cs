using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>
/// Runs geckoimager.exe: sends the request on stdin, answers its periodic disk-safety requests with
/// <c>guard</c>, relays progress, and validates the terminal result before reporting success.
/// </summary>
public static class GoAcquisition
{
	private sealed class BackendEvent
	{
		public int protocol { get; set; }
		public string type { get; set; }
		public long id { get; set; }
		public string phase { get; set; }
		public long bytes { get; set; }
		public long total { get; set; }
		public BackendResult result { get; set; }
		public string error { get; set; }
	}

	private static readonly string[] Phases = { "Acquiring", "Finalizing", "Verifying", "Rehashing", "Completing" };

	/// <summary>How long the backend may take to write its final report after a cancel.</summary>
	private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

	private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(10);

	public static string ExecutablePath => Path.Combine(Paths.ToolsDirectory, "geckoimager.exe");

	public static BackendResult Run(BackendRequest request, CancellationToken cancel, Action guard, Action<long, long, string> progress,
		string executablePath = null, bool allowFileSource = false)
	{
		return RunAsync(request, cancel, guard, progress, executablePath ?? ExecutablePath, allowFileSource).GetAwaiter().GetResult();
	}

	private static async Task<BackendResult> RunAsync(BackendRequest request, CancellationToken cancel, Action guard, Action<long, long, string> progress,
		string executablePath, bool allowFileSource)
	{
		Require.That(request != null && request.source != null && request.source.size > 0 && guard != null && progress != null, "An acquisition request and safety callbacks are required.");
		Require.That((request.source.sectorSize == 512 || request.source.sectorSize == 4096) && request.source.size % request.source.sectorSize == 0,
			"Acquisition requires valid logical-sector geometry.");
		Require.That(request.sourceMode == "physical" || (allowFileSource && request.sourceMode == "file-test"), "Synthetic source mode must be explicitly enabled.");
		Require.That(File.Exists(executablePath), "Acquisition backend is missing: " + executablePath + ". Rebuild and deploy GeckoFE before acquiring.");
		cancel.ThrowIfCancellationRequested();
		guard();
		using Process process = new Process
		{
			StartInfo = new ProcessStartInfo(executablePath)
			{
				Arguments = allowFileSource ? "--allow-file-source" : "",
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8
			}
		};
		Require.That(process.Start(), "Could not start the acquisition backend.");
		using StreamWriter input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
		Task<string> stderr = process.StandardError.ReadToEndAsync();
		Exception failure = null;
		BackendResult result = null;
		try
		{
			await input.WriteLineAsync(Json.Serialize(request)).ConfigureAwait(false);
			(result, Exception guardFailure, bool cancelled) = await ReadEvents(process, input, request, cancel, guard, progress).ConfigureAwait(false);
			Require.That(process.WaitForExit((int)ExitTimeout.TotalMilliseconds), "Acquisition backend did not exit after closing its output.");
			string diagnostics = await stderr.ConfigureAwait(false);
			Require.That(result != null, "Acquisition backend exited without a terminal result. " + diagnostics);
			string report = string.IsNullOrEmpty(result.fallbackReport) ? " Report: " + result.reportPath
				: " The output directory could not be reached, so the report was saved to " + result.fallbackReport +
				  " on the boot drive (X:). Copy it to another drive before shutting down: X: is not kept.";
			if (guardFailure != null && process.ExitCode != BackendExit.Interrupted)
			{
				// A failed safety check stops the acquisition whatever the backend reports.
				throw new InvalidOperationException("Acquisition stopped by a disk safety check: " + guardFailure.Message + report, guardFailure);
			}
			switch (process.ExitCode)
			{
			case BackendExit.Interrupted:
				throw new OperationCanceledException("Acquisition interrupted. " + result.error + report, cancelled ? cancel : CancellationToken.None);
			case BackendExit.SafetyStopped:
				throw new InvalidOperationException("Acquisition stopped by a disk safety check: " + (guardFailure?.Message ?? result.error) + report, guardFailure);
			case BackendExit.Verified:
			case BackendExit.Recovered:
				Require.That(string.IsNullOrEmpty(result.error), "Acquisition failed: " + result.error + report);
				ValidateResult(request, result, process.ExitCode);
				break;
			default:
				throw new InvalidOperationException("Acquisition failed: " + result.error + report + " " + diagnostics);
			}
		}
		catch (Exception ex)
		{
			failure = ex;
		}
		finally
		{
			failure = Stop(process, input, stderr, failure);
		}
		if (failure != null)
		{
			System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
		}
		return result;
	}

	/// <summary>
	/// Reads events until the backend closes its output. A failed guard is answered "not ok" so the
	/// backend stops and still writes its report; after a cancel, guard requests are left unanswered.
	/// </summary>
	private static async Task<(BackendResult, Exception, bool)> ReadEvents(Process process, StreamWriter input, BackendRequest request,
		CancellationToken cancel, Action guard, Action<long, long, string> progress)
	{
		BackendResult result = null;
		Exception guardFailure = null;
		DateTime? stopRequestedAt = null;
		DateTime? terminalAt = null;
		long lastGuard = 0;
		Task<string> read = process.StandardOutput.ReadLineAsync();
		while (true)
		{
			if (cancel.IsCancellationRequested && !stopRequestedAt.HasValue)
			{
				stopRequestedAt = DateTime.UtcNow;
				await input.WriteLineAsync("{\"type\":\"cancel\"}").ConfigureAwait(false);
			}
			if (stopRequestedAt.HasValue && result == null && DateTime.UtcNow - stopRequestedAt.Value > StopTimeout)
			{
				throw new OperationCanceledException("The acquisition backend did not stop within thirty seconds; any partial acquisition is not verified.", cancel);
			}
			if (terminalAt.HasValue && DateTime.UtcNow - terminalAt.Value > ExitTimeout)
			{
				throw new TimeoutException("Acquisition backend did not close its output after the terminal result.");
			}
			if (await Task.WhenAny(read, Task.Delay(100)).ConfigureAwait(false) != read)
			{
				continue;
			}
			string line = await read.ConfigureAwait(false);
			if (line == null)
			{
				return (result, guardFailure, stopRequestedAt.HasValue);
			}
			Require.That(line.Length <= Json.MaxLength && result == null, "Invalid acquisition protocol output after completion or oversized event.");
			BackendEvent message = Json.Deserialize<BackendEvent>(line);
			Require.That(message != null && message.protocol == 1, "Unsupported acquisition backend protocol.");
			switch (message.type)
			{
			case "guard":
				Require.That(message.id == lastGuard + 1 && request.sourceMode == "physical", "Unexpected backend safety request.");
				lastGuard = message.id;
				if (stopRequestedAt.HasValue)
				{
					break; // The backend is stopping; it does not wait for this answer.
				}
				// A safety failure is final: later requests are refused without re-checking.
				bool ok = guardFailure == null;
				try
				{
					if (ok)
					{
						guard();
					}
				}
				catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception || ex is IOException)
				{
					guardFailure = ex;
					ok = false;
					Log.Error("Acquisition", "Disk safety check failed during acquisition.", ex);
				}
				await input.WriteLineAsync(Json.Serialize(new { type = "guard-result", id = message.id, ok })).ConfigureAwait(false);
				break;
			case "progress":
				Require.That(message.total == request.StreamSize && message.bytes >= 0 && message.bytes <= message.total && Phases.Contains(message.phase),
					"Invalid backend progress.");
				progress(message.bytes, message.total, message.phase);
				break;
			case "error":
				throw new InvalidOperationException("Acquisition backend: " + (message.error ?? "Unspecified error"));
			case "result":
				Require.That(message.result != null, "Backend returned no acquisition result.");
				Require.That(string.IsNullOrEmpty(message.error) || !string.IsNullOrEmpty(message.result.error), "Backend returned inconsistent error details.");
				result = message.result;
				terminalAt = DateTime.UtcNow;
				break;
			default:
				throw new InvalidOperationException("Unknown acquisition backend event: " + message.type);
			}
			read = process.StandardOutput.ReadLineAsync();
		}
	}

	/// <summary>Closes the backend's input and ensures the process has exited, adding any failure to the first.</summary>
	private static Exception Stop(Process process, StreamWriter input, Task<string> stderr, Exception failure)
	{
		try
		{
			input.Close();
		}
		catch (IOException)
		{
			// The backend has already exited and closed its input; nothing remains to tell it.
		}
		try
		{
			if (!process.WaitForExit((int)ExitTimeout.TotalMilliseconds))
			{
				process.Kill();
				Require.That(process.WaitForExit((int)ExitTimeout.TotalMilliseconds), "Acquisition backend could not be stopped.");
			}
			stderr.GetAwaiter().GetResult();
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
		{
			return failure == null ? ex : new AggregateException(failure, ex);
		}
		return failure;
	}

	private static void ValidateResult(BackendRequest request, BackendResult result, int exitCode)
	{
		bool recovered = result.recovery != null && result.recovery.Length > 0;
		Require.That(result.verified && result.bytes == request.StreamSize && result.expectedBytes == request.StreamSize, "Backend did not verify the complete acquisition.");
		Require.That((!recovered && result.sourceMatched && result.state == "CompletedAndVerified" && exitCode == BackendExit.Verified) ||
			(recovered && request.readPolicy == "recovery" && !result.sourceMatched && result.state == "AcquiredWithReadErrors" && exitCode == BackendExit.Recovered),
			"Inconsistent acquisition/recovery verification status.");
		if (recovered)
		{
			Require.That(result.recovery.Length <= 4096, "Backend exceeded the supported recovery range limit.");
			ulong end = 0;
			ulong sectors = (ulong)(request.StreamSize / request.source.sectorSize);
			foreach (RecoveredRange range in result.recovery)
			{
				Require.That(range != null && range.Count > 0 && range.Start >= end && range.Start < sectors && range.Count <= sectors - range.Start,
					"Backend returned invalid recovered sector ranges.");
				end = range.Start + range.Count;
			}
		}
		Require.That(result.streamHashes != null && result.imageHashes != null, "Backend omitted verification hashes.");
		foreach ((string source, string image, int length) in new[] {
			(result.streamHashes.MD5, result.imageHashes.MD5, 32),
			(result.streamHashes.SHA1, result.imageHashes.SHA1, 40),
			(result.streamHashes.SHA256, result.imageHashes.SHA256, 64) })
		{
			Require.That(source != null && Regex.IsMatch(source, "^[0-9a-f]{" + length + "}$") && source == image, "Backend verification digests are missing or inconsistent.");
		}
		string directory = Path.GetFullPath(Path.Combine(request.outputRoot, request.imageName));
		Require.That(string.Equals(result.reportPath, Path.Combine(directory, request.imageName + ".txt"), StringComparison.OrdinalIgnoreCase) && File.Exists(result.reportPath),
			"Acquisition report is missing or outside the session directory.");
		Require.That(result.files != null && result.files.Length > 0 && result.files.All(path =>
			string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase) &&
			!Path.GetFileName(path).Contains(".partial.") && File.Exists(path)), "Backend returned missing, partial or misplaced image files.");
		string[] names = result.files.Select(Path.GetFileName).ToArray();
		Require.That(request.format == "RAW"
			? names.Length == 1 && names[0] == request.imageName + ".raw"
			: request.format == "E01" && names[0] == request.imageName + ".E01" && names.All(n => n.StartsWith(request.imageName + ".", StringComparison.Ordinal)),
			"Backend returned image filenames inconsistent with the requested format.");
	}
}
