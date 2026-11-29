using System;

namespace GeckoFE;

/// <summary>An acquisition lease: while open, Disk Tool refuses every disk change.</summary>
public interface IManagerLease : IDisposable
{
	/// <summary>The approved disk state when the lease began.</summary>
	AccessSnapshot Snapshot { get; }

	/// <summary>Asks Disk Tool to re-verify disk identity and access; throws if anything changed.</summary>
	void Check();
}

public sealed class ManagerLease : IManagerLease
{
	private readonly ManagerConnection connection = new ManagerConnection();

	public ManagerLease()
	{
		try
		{
			Snapshot = connection.Send(IpcProtocol.FlatBegin).Snapshot;
		}
		catch
		{
			connection.Dispose();
			throw;
		}
	}

	public AccessSnapshot Snapshot { get; }

	public void Check()
	{
		connection.Send(IpcProtocol.FlatCheck);
	}

	public void Dispose()
	{
		connection.Dispose();
	}
}
