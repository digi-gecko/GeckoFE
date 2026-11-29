using System;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace GeckoFE;

/// <summary>A client connection to the Disk Tool pipe.</summary>
public sealed class ManagerConnection : IDisposable
{
	private readonly NamedPipeClientStream pipe;

	private readonly StreamReader reader;

	private readonly StreamWriter writer;

	public ManagerConnection()
	{
		pipe = new NamedPipeClientStream(".", IpcProtocol.PipeName, PipeDirection.InOut);
		try
		{
			pipe.Connect(IpcProtocol.ConnectTimeoutMilliseconds);
			reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1024, leaveOpen: true);
			writer = new StreamWriter(pipe, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true) { AutoFlush = true };
		}
		catch
		{
			pipe.Dispose();
			throw;
		}
	}

	/// <summary>Sends a command and returns Disk Tool's successful reply.</summary>
	public IpcReply Send(string command)
	{
		writer.WriteLine(command);
		string line = reader.ReadLine();
		Require.That(line != null, "Disk Tool disconnected.");
		IpcReply reply = Json.Deserialize<IpcReply>(line);
		Require.That(reply != null && reply.Ok, reply?.Error ?? "Disk Tool rejected the operation.");
		return reply;
	}

	/// <summary>Sends one command on a new connection.</summary>
	public static IpcReply Call(string command)
	{
		using ManagerConnection connection = new ManagerConnection();
		return connection.Send(command);
	}

	public void Dispose()
	{
		pipe.Dispose();
	}
}
