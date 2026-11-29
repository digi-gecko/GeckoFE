using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>The named-pipe server through which the desktop shortcuts and Disk Imager reach Disk Tool.</summary>
internal sealed partial class ManagerForm
{
	private const int MaximumPipeInstances = 8;

	/// <summary>True while Disk Imager holds an acquisition lease; read by the pipe threads.</summary>
	private volatile bool flatLease;

	private void StartPipeServer()
	{
		Task.Run(async () =>
		{
			while (!ending)
			{
				NamedPipeServerStream pipe = null;
				try
				{
					pipe = new NamedPipeServerStream(IpcProtocol.PipeName, PipeDirection.InOut, MaximumPipeInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
					await pipe.WaitForConnectionAsync();
				}
				catch (IOException ex)
				{
					pipe?.Dispose();
					Log.Error("Pipe", "Pipe server could not accept a connection.", ex);
					await Task.Delay(100);
					continue;
				}
				_ = ServeAsync(pipe);
			}
		});
	}

	private async Task ServeAsync(NamedPipeServerStream pipe)
	{
		bool ownsLease = false;
		try
		{
			using (pipe)
			{
				using StreamReader reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1024, leaveOpen: true);
				using StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true) { AutoFlush = true };
				string command = await reader.ReadLineAsync();
				if (command == null)
				{
					return;
				}
				IpcReply reply = await DispatchOnUi(command);
				ownsLease = command == IpcProtocol.FlatBegin && reply.Ok;
				await writer.WriteLineAsync(Json.Serialize(reply));
				// The lease lasts as long as this connection; only safety checks are accepted on it.
				while (ownsLease && (command = await reader.ReadLineAsync()) != null)
				{
					reply = command == IpcProtocol.FlatCheck
						? await Task.Run(FlatCheck)
						: Failure("Only " + IpcProtocol.FlatCheck + " is accepted during an acquisition lease.");
					await writer.WriteLineAsync(Json.Serialize(reply));
				}
			}
		}
		catch (IOException ex)
		{
			Log.Info("Pipe", "Client disconnected: " + ex.Message);
		}
		finally
		{
			if (ownsLease)
			{
				OnUi(ReleaseFlat);
			}
		}
	}

	private Task<IpcReply> DispatchOnUi(string command)
	{
		TaskCompletionSource<IpcReply> done = new TaskCompletionSource<IpcReply>();
		BeginInvoke(new Action(async () => done.SetResult(await Dispatch(command))));
		return done.Task;
	}

	/// <summary>Handles a client command on the UI thread.</summary>
	private async Task<IpcReply> Dispatch(string command)
	{
		try
		{
			switch (command)
			{
			case IpcProtocol.ShowManager:
				WindowState = FormWindowState.Normal;
				Show();
				Activate();
				return Success();
			case IpcProtocol.Shutdown:
				Shutdown();
				return Success();
			case IpcProtocol.Snapshot:
				// An acquisition lease freezes disk state, so reading it (e.g. for a screenshot's destination) is safe.
				Require.That(!busy || flatLease, "A tool or disk operation is running.");
				return Success(await Task.Run(CheckedSnapshot));
			case IpcProtocol.FlatBegin:
				return await BeginFlat();
			case IpcProtocol.LaunchFtk:
				// Refuse here, so the desktop shortcut can show why; the tool then runs under monitoring until it exits.
				RequireSession();
				Require.That(!flatLease, "FTK Imager cannot open while Disk Imager is acquiring or verifying. Try again when it has finished.");
				Require.That(!busy, "FTK Imager cannot open while another tool or disk operation is running. Try again when it has finished.");
				_ = Launch();
				return Success();
			default:
				return Failure("Unknown Disk Tool command.");
			}
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
		{
			return Failure(ex.Message);
		}
	}

	private async Task<IpcReply> BeginFlat()
	{
		RequireSession();
		Require.That(!flatLease, "An acquisition is running. Try again when it has finished and been verified.");
		Require.That(!busy, "A tool or disk operation is running.");
		// Mark busy first so no disk operation can start while the lease waits for a monitor check to finish.
		SetBusy(true);
		if (!await operation.WaitAsync(FlatBeginWait))
		{
			SetBusy(false);
			return Failure("A disk protection check is still running. Try again.");
		}
		flatLease = true;
		try
		{
			return Success(await Task.Run(CheckedSnapshot));
		}
		catch
		{
			ReleaseFlat();
			throw;
		}
	}

	/// <summary>A lease safety check: identity and access only, so it stays fast during acquisition.</summary>
	private IpcReply FlatCheck()
	{
		try
		{
			Require.That(flatLease, "The acquisition lease is not active.");
			return Success(CheckedSnapshot());
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
		{
			return Failure(ex.Message);
		}
	}

	private AccessSnapshot CheckedSnapshot()
	{
		RequireSession();
		VerifyBootDefaults();
		return session.Snapshot();
	}

	private void ReleaseFlat()
	{
		if (flatLease)
		{
			flatLease = false;
			operation.Release();
			SetBusy(false);
		}
	}

	private static IpcReply Success(AccessSnapshot snapshot = null) => new IpcReply { Ok = true, Snapshot = snapshot };

	private static IpcReply Failure(string error) => new IpcReply { Ok = false, Error = error };
}
