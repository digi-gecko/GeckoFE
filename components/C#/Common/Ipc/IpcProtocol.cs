namespace GeckoFE;

/// <summary>
/// The Disk Tool named-pipe protocol: the client writes one command per line and
/// reads one <see cref="IpcReply"/> JSON line per command.
/// </summary>
public static class IpcProtocol
{
	/// <summary>Pipe name; also the single-instance mutex name for Disk Tool.</summary>
	public const string PipeName = "GeckoFE-Session-v3";

	public const int ConnectTimeoutMilliseconds = 5000;

	/// <summary>Shows the Disk Tool window.</summary>
	public const string ShowManager = "manager";

	public const string Shutdown = "shutdown";

	/// <summary>Returns the current approved <see cref="AccessSnapshot"/>.</summary>
	public const string Snapshot = "snapshot";

	/// <summary>Begins an acquisition lease: disk changes are locked until the connection closes.</summary>
	public const string FlatBegin = "flat-begin";

	/// <summary>Within a lease, re-verifies that disk identity and access are unchanged.</summary>
	public const string FlatCheck = "flat-check";

	/// <summary>Launches FTK Imager under protection monitoring.</summary>
	public const string LaunchFtk = "ftk";
}
