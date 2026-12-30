using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeviceRepo.Core.Sync;

public static class Fingerprints
{
    /// <summary>The SHA-256 fingerprint as browsers show it, for example "9F:86:D0".</summary>
    public static string Of(X509Certificate certificate) => string.Join(':', certificate.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));
}

/// <summary>Raised before anything is sent, when this computer does not trust the server's certificate and nobody has confirmed it.</summary>
/// <param name="reason">Why the certificate is not trusted.</param>
/// <param name="confirmed">The fingerprint that was confirmed earlier, if there is one.</param>
public sealed class UntrustedCertificateException(string fingerprint, string reason, string? confirmed) : DeviceRepoException(confirmed is null
    ? "This computer does not trust the server's certificate, so nothing was sent."
    : "The server's certificate is not the one that you confirmed, so nothing was sent.")
{
    public string Fingerprint => fingerprint;
    public string Reason => reason;
    public string? Confirmed => confirmed;
}

/// <summary>Accepts what the system trusts, and otherwise only the one certificate that a person confirmed.</summary>
internal sealed class CertificateCheck(string? confirmed)
{
    // Each connection has its own check, so this holds the last one that failed.
    private volatile UntrustedCertificateException? _refused;
    public UntrustedCertificateException? Refused => _refused;

    public bool Accept(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (certificate is null) return false;
        var fingerprint = Fingerprints.Of(certificate);
        if (fingerprint == confirmed) return true;
        _refused = new UntrustedCertificateException(fingerprint, Explain(certificate, chain, errors), confirmed);
        return false;
    }

    private static string Explain(X509Certificate certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        var status = chain?.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status) ?? X509ChainStatusFlags.NoError;
        if (status.HasFlag(X509ChainStatusFlags.NotTimeValid)) return "It has expired, or the date of this computer is wrong.";
        if (certificate.Subject == certificate.Issuer) return "It is self-signed: the server made it itself, so no authority vouches for it.";
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)) return "It comes from an authority that this computer does not know.";
        return "It was issued for another server name than the one in the address.";
    }
}
