namespace GeckoFE;

/// <summary>A partition-sized decrypted stream, not a physical-disk replacement.</summary>
public sealed class BitLockerSource
{
	public long offset;
	public long size;
	public string fingerprint;
	public string fvek;
	public ushort method;
}
