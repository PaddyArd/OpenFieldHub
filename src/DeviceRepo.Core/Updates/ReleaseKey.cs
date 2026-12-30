using System.Security.Cryptography;

namespace DeviceRepo.Core.Updates;

/// <summary>
/// Checks that release.json was signed by whoever publishes the program. Its private key is not on GitHub, so someone who takes over the
/// account there still cannot hand out a version that servers, the update helper or apps accept. release.json holds the checksums of all
/// other files. packaging/make-release-key.sh makes the key and packaging/sign-release.sh signs with it.
/// </summary>
/// <param name="pem">One or more public keys. Several are allowed while an old key is being replaced.</param>
public sealed class ReleaseKey(string? pem)
{
    /// <summary>The key in release-key.pem. That file is empty until a key has been made, and then nothing is checked.</summary>
    public static ReleaseKey Own { get; } = new(ReadOwn());
    public static ReleaseKey None { get; } = new(null);

    private readonly List<string> _keys = [.. (pem ?? "").Split("-----BEGIN PUBLIC KEY-----").Skip(1).Select(k => "-----BEGIN PUBLIC KEY-----" + k)];
    public bool IsSet => _keys.Count > 0;

    public bool HasSigned(byte[]? data, byte[]? signature)
    {
        if (data is null || signature is null) return false;
        foreach (var key in _keys)
        {
            using var ec = ECDsa.Create();
            ec.ImportFromPem(key);
            try { if (ec.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return true; }
            catch (CryptographicException) { /* Not a signature at all. */ }
        }
        return false;
    }

    private static string? ReadOwn()
    {
        using var stream = typeof(ReleaseKey).Assembly.GetManifestResourceStream("release-key.pem");
        return stream is null ? null : new StreamReader(stream).ReadToEnd();
    }
}
