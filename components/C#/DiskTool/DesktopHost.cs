using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace GeckoFE;

/// <summary>
/// Starts the GeckoFE desktop shell once disk protection is in place, and restarts it whenever
/// it exits: the shell exits deliberately to apply a display change, and a crash must not leave
/// the examiner without a desktop. Repeated crashes stop the restarts.
/// </summary>
internal sealed class DesktopHost
{
	private const int MaximumRestarts = 5;

	private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(1);

	private readonly Queue<DateTime> recentStarts = new Queue<DateTime>();

	private readonly Action<string> reportFailure;

	private Process shell;

	private bool stopping;

	public DesktopHost(Action<string> reportFailure)
	{
		this.reportFailure = reportFailure;
	}

	public bool Running => shell != null;

	public void Start()
	{
		Require.That(File.Exists(Paths.Desktop), "The desktop shell is missing: " + Paths.Desktop);
		Launch();
	}

	public void Stop()
	{
		stopping = true;
	}

	private void Launch()
	{
		DateTime now = DateTime.UtcNow;
		while (recentStarts.Count > 0 && now - recentStarts.Peek() > RestartWindow)
		{
			recentStarts.Dequeue();
		}
		if (recentStarts.Count >= MaximumRestarts)
		{
			string message = "The desktop shell exited " + MaximumRestarts + " times within a minute and will not be restarted. See " + Log.FilePath + ".";
			Log.Info("Desktop", message);
			shell = null;
			reportFailure(message);
			return;
		}
		recentStarts.Enqueue(now);
		Process process = new Process
		{
			StartInfo = new ProcessStartInfo(Paths.Desktop) { WorkingDirectory = Paths.ToolsDirectory, UseShellExecute = false },
			EnableRaisingEvents = true
		};
		process.Exited += (sender, e) =>
		{
			int exitCode = process.ExitCode;
			process.Dispose();
			if (stopping)
			{
				return;
			}
			Log.Info("Desktop", "Desktop shell exited with code " + exitCode + "; restarting.");
			try
			{
				Launch();
			}
			catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
			{
				Log.Error("Desktop", "Desktop shell restart failed.", ex);
				reportFailure("The desktop shell could not be restarted: " + ex.Message);
			}
		};
		process.Start();
		shell = process;
	}
}
