using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace GeckoFE;

/// <summary>
/// Runs the builder's Build-GeckoFE.ps1 in a hidden PowerShell and reports each output line.
/// Cancel asks the script to stop (its -CancelFile): the tool running at that moment finishes,
/// because stopping DISM part-way through servicing leaves a mount it cannot discard, and the
/// script then discards the image as on any failure. The runner confirms the image is unmounted
/// before deleting the workspace, and says so plainly if it is not.
/// </summary>
internal sealed class BuildRunner
{
	/// <summary>How long a cancelled build may take to finish its current DISM step.</summary>
	private static readonly TimeSpan StopTimeout = TimeSpan.FromMinutes(20);

	private readonly BuilderFolder builder;

	private Process process;

	private volatile bool cancelled;

	public BuildRunner(BuilderFolder builder)
	{
		this.builder = builder;
		string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
		Workspace = Path.Combine(builder.Engine, "build", "clean-" + stamp);
		CancelFile = Path.Combine(builder.Engine, "build", "cancel-" + stamp + ".flag");
	}

	/// <summary>The ADK workspace the build creates (deleted by the build after publishing).</summary>
	public string Workspace { get; }

	/// <summary>Created to ask the build script to stop (its -CancelFile).</summary>
	public string CancelFile { get; }

	public string Mount => Path.Combine(Workspace, "mount");

	public bool Cancelled => cancelled;

	/// <summary>After a cancel: null when everything was cleaned up, else what is left and how to clear it.</summary>
	public string CleanupProblem { get; private set; }

	/// <summary>Raised on a worker thread for every line the build writes.</summary>
	public event Action<string> Line;

	/// <summary>Runs the build to the end and returns its exit code (0 = published).</summary>
	public Task<int> RunAsync()
	{
		string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
		Encoding console = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
		ProcessStartInfo start = new ProcessStartInfo(powershell)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = console,
			StandardErrorEncoding = console,
			WorkingDirectory = builder.Engine
		};
		foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", builder.BuildScript,
			"-CleanOutputPath", Workspace, "-CancelFile", CancelFile })
		{
			start.ArgumentList.Add(argument);
		}
		process = new Process { StartInfo = start, EnableRaisingEvents = true };
		TaskCompletionSource<int> exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		process.OutputDataReceived += (s, e) => { if (e.Data != null) Line?.Invoke(e.Data); };
		process.ErrorDataReceived += (s, e) => { if (e.Data != null) Line?.Invoke(e.Data); };
		process.Exited += (s, e) =>
		{
			// Let the last redirected lines arrive before reporting the end.
			process.WaitForExit();
			exited.TrySetResult(process.ExitCode);
		};
		Log.Info("Builder", "Starting the build: " + builder.BuildScript + " -CleanOutputPath " + Workspace);
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		return exited.Task;
	}

	/// <summary>
	/// Stops the build safely and makes sure nothing is left mounted: the script finishes its
	/// current tool and discards the image itself; anything it could not discard is retried here.
	/// </summary>
	public async Task CancelAsync()
	{
		cancelled = true;
		await Task.Run(() =>
		{
			try
			{
				File.WriteAllText(CancelFile, "Cancel requested " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Line?.Invoke("The cancel request could not be written (" + ex.Message + ").");
			}
			Line?.Invoke("Cancelling: the step in progress finishes first (DISM cannot be stopped safely part-way), then the image is discarded.");
			bool stopped = process == null || process.WaitForExit((int)StopTimeout.TotalMilliseconds);
			if (!stopped)
			{
				// Last resort: the build did not stop. Stop it, then clean up after it here.
				Line?.Invoke("The build did not stop within " + StopTimeout.TotalMinutes + " minutes; stopping it.");
				try
				{
					process.Kill(entireProcessTree: true);
					process.WaitForExit(30000);
				}
				catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
				{
					Line?.Invoke("Could not stop the build: " + ex.Message);
				}
			}
			// Confirm with DISM itself; retry while it is still releasing files. A registry hive left
			// loaded from the image (by the build, or by DISM itself if it was stopped part-way)
			// keeps the mount busy, so those are unloaded first.
			for (int attempt = 1; attempt <= 4 && IsMounted(); attempt++)
			{
				if (attempt > 1)
				{
					Thread.Sleep(10000);
				}
				foreach (string hive in HivesUnder(Mount))
				{
					Run("reg.exe", "unload \"HKLM\\" + hive + "\"", "Unloading registry hive " + hive);
				}
				Run("dism.exe", "/English /Unmount-Image \"/MountDir:" + Mount + "\" /Discard", "Discarding the partly built image (attempt " + attempt + ")");
			}
			Run("dism.exe", "/English /Cleanup-Mountpoints", "Cleaning up DISM mount points");
			if (IsMounted())
			{
				CleanupProblem = "The partly built image is still mounted at " + Mount + ". Restart the computer, then in an administrator terminal run:" +
					Environment.NewLine + "    dism /Cleanup-Mountpoints" + Environment.NewLine + "and delete the folder " + Workspace + ".";
				Line?.Invoke(CleanupProblem);
				return;
			}
			try
			{
				if (Directory.Exists(Workspace))
				{
					Directory.Delete(Workspace, recursive: true);
				}
				File.Delete(CancelFile);
				Line?.Invoke("Cancelled and cleaned up: nothing is mounted and no new media or ISO was saved.");
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				CleanupProblem = "Nothing is mounted, but the workspace could not be deleted (" + ex.Message + "). Delete it after restarting: " + Workspace;
				Line?.Invoke(CleanupProblem);
			}
		});
	}

	/// <summary>
	/// The names (under HKLM) of registry hives loaded from files inside <paramref name="mount"/>,
	/// from Windows' list of loaded hives: GeckoFE's own (GeckoFE_*) and DISM's ({guid}path).
	/// </summary>
	public static string[] HivesUnder(string mount)
	{
		using RegistryKey list = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\hivelist");
		if (list == null)
		{
			return Array.Empty<string>();
		}
		return HivesUnder(mount, list.GetValueNames().Select(name => (name, list.GetValue(name) as string ?? "")));
	}

	/// <summary>Picks the hives whose file is inside the mount, from (\REGISTRY\MACHINE\name, \Device\...\path) pairs.</summary>
	public static string[] HivesUnder(string mount, System.Collections.Generic.IEnumerable<(string Name, string File)> hives)
	{
		// hivelist gives \Device\HarddiskVolumeN\path: compare the path without its drive.
		string inside = mount.Substring(Path.GetPathRoot(mount).Length - 1).TrimEnd('\\') + "\\";
		const string Machine = @"\REGISTRY\MACHINE\";
		return hives.Where(h => h.Name.StartsWith(Machine, StringComparison.OrdinalIgnoreCase) && h.File.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) &&
				h.File.Substring(h.File.IndexOf('\\', @"\Device\".Length)).StartsWith(inside, StringComparison.OrdinalIgnoreCase))
			.Select(h => h.Name.Substring(Machine.Length)).ToArray();
	}

	/// <summary>Whether DISM still lists this build's mount directory.</summary>
	public bool IsMounted() => MountListed(RunCapture("dism.exe", "/English /Get-MountedWimInfo"), Mount);

	/// <summary>Whether `dism /Get-MountedWimInfo` output lists <paramref name="mount"/>.</summary>
	public static bool MountListed(string mountedWimInfo, string mount) =>
		mountedWimInfo.Split('\n').Any(line => line.Trim().StartsWith("Mount Dir", StringComparison.OrdinalIgnoreCase) &&
			line.Substring(line.IndexOf(':') + 1).Trim().TrimEnd('\\').Equals(mount.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

	private void Run(string program, string arguments, string description)
	{
		Line?.Invoke(description + "...");
		int exit = RunTool(program, arguments, out string output);
		Log.Info("Builder", description + ": exit " + exit + Environment.NewLine + output);
		if (exit != 0)
		{
			Line?.Invoke(description + " failed (exit code 0x" + exit.ToString("X8") + "); details are in the Builder log.");
		}
	}

	private static string RunCapture(string program, string arguments)
	{
		RunTool(program, arguments, out string output);
		return output;
	}

	private static int RunTool(string program, string arguments, out string output)
	{
		using Process tool = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), arguments)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		});
		Task<string> stdout = tool.StandardOutput.ReadToEndAsync();
		Task<string> stderr = tool.StandardError.ReadToEndAsync();
		if (!tool.WaitForExit(600000))
		{
			tool.Kill();
			output = "did not finish in 10 minutes";
			return -1;
		}
		output = stdout.Result + stderr.Result;
		return tool.ExitCode;
	}
}
