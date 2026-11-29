using System;
using System.Security.Cryptography;

namespace GeckoFE;

public static class Hex
{
	public static string Of(byte[] bytes)
	{
		return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
	}

	public static string Sha256(byte[] bytes)
	{
		using SHA256 sha256 = SHA256.Create();
		return Of(sha256.ComputeHash(bytes));
	}
}
