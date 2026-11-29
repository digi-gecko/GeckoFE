namespace WinPEExplorer.Hashing;

public enum HashAlgorithmKind
{
    Md5,
    Sha1,
    Sha256,
    Sha512
}

public static class HashAlgorithmKindExtensions
{
    public static string GetDisplayName(this HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Md5 => "MD5",
        HashAlgorithmKind.Sha1 => "SHA-1",
        HashAlgorithmKind.Sha256 => "SHA-256",
        HashAlgorithmKind.Sha512 => "SHA-512",
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown hash algorithm.")
    };

    public static int GetHexLength(this HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Md5 => 32,
        HashAlgorithmKind.Sha1 => 40,
        HashAlgorithmKind.Sha256 => 64,
        HashAlgorithmKind.Sha512 => 128,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown hash algorithm.")
    };
}
