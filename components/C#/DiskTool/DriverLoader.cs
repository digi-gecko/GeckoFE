using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>The outcome of loading one driver INF.</summary>
internal sealed class DriverLoadResult
{
	public string Path = "";

	public bool Loaded;

	/// <summary>One plain sentence: what happened and, on failure, what to check.</summary>
	public string Message = "";

	/// <summary>drvload's own output, blank lines removed; empty if it did not run.</summary>
	public string Output = "";
}

/// <summary>Loads an extracted INF driver package into the running Windows PE session with drvload.</summary>
internal static class DriverLoader
{
	private const int TimeoutMilliseconds = 120000;

	/// <summary>True after a load timed out: drvload may still be running and the session must be restarted.</summary>
	public static bool Incomplete { get; private set; }

	/// <summary>Loads one INF. A problem with the driver is returned as a failed result, not thrown.</summary>
	public static DriverLoadResult Load(string path)
	{
		DriverLoadResult result = new DriverLoadResult { Path = path };
		string refusal = Refusal(path);
		if (refusal != null)
		{
			result.Message = refusal;
			Log.Info("Driver", path + ": " + refusal);
			return result;
		}
		using Process process = Process.Start(new ProcessStartInfo(Paths.Drvload, "\"" + path + "\"")
		{
			WorkingDirectory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)),
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true
		});
		Task<string> output = process.StandardOutput.ReadToEndAsync();
		Task<string> errors = process.StandardError.ReadToEndAsync();
		if (!process.WaitForExit(TimeoutMilliseconds))
		{
			Incomplete = true;
			result.Message = "Not finished after two minutes; drvload is still running. Do not load another driver. " +
				@"Check X:\Windows\INF\setupapi.dev.log, then restart before continuing.";
			Log.Info("Driver", "Not finished: " + path + ": " + result.Message);
			return result;
		}
		result.Output = Tidy(output.Result + "\n" + errors.Result);
		// drvload has been seen to exit 0 for a driver it did not load, so its own words count too.
		result.Loaded = process.ExitCode == 0 && result.Output.IndexOf("fail", StringComparison.OrdinalIgnoreCase) < 0;
		result.Message = result.Loaded
			? "Loaded for this session."
			: "drvload reported an error (exit code " + process.ExitCode + ").\r\nCheck that the driver is for x64 and that its .sys and .cat files are beside the INF; drvload's own words follow.";
		string entry = path + ": " + result.Message + (result.Output == "" ? "" : "\r\n" + result.Output);
		Log.Info("Driver", (result.Loaded ? "Loaded: " : "Not loaded: ") + entry);
		return result;
	}

	private static string Refusal(string path)
	{
		if (Incomplete)
		{
			return "Not loaded: a previous driver load has not finished. Restart before loading more drivers.";
		}
		if (!WindowsPE.IsRunning())
		{
			return "Not loaded: drivers can be loaded only in Windows PE.";
		}
		if (!File.Exists(path) || !string.Equals(System.IO.Path.GetExtension(path), ".inf", StringComparison.OrdinalIgnoreCase))
		{
			return "Not loaded: this is not an INF file that exists. Choose the driver's .inf file, kept with its .sys and .cat files.";
		}
		if (!File.Exists(Paths.Drvload))
		{
			return "Not loaded: the Windows PE driver loader (drvload.exe) is missing.";
		}
		try
		{
			if (!System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(path), "(?i)NTamd64"))
			{
				return "Not loaded: this driver is not for 64-bit (x64) Windows.";
			}
			// drvload can report success when the driver's files are missing, so check them first.
			List<string> missing = InfSearch.MissingFiles(path);
			return missing.Count == 0 ? null
				: "Not loaded: files the INF needs are not beside it: " + string.Join(", ", missing) + ".\r\nKeep the .inf with its .sys and .cat files, as extracted from the driver package.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return "Not loaded: the INF could not be read: " + ex.Message;
		}
	}

	/// <summary>drvload's output without blank lines or trailing spaces.</summary>
	internal static string Tidy(string text) => string.Join("\r\n", (text ?? "")
		.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
		.Select(line => line.TrimEnd())
		.Where(line => line.Trim() != ""));
}
