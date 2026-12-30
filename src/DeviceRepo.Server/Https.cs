using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace DeviceRepo.Server;

public sealed record CertificateInfo(string Subject, string Issuer, List<string> Names, DateTimeOffset From, DateTimeOffset Until, string Fingerprint);
/// <param name="Redirect">Browsers that come over HTTP are sent to HTTPS.</param>
public sealed record HttpsStatus(bool Available, int? Port, bool HttpOff, bool Redirect, bool OwnCertificate, CertificateInfo? Certificate);

/// <summary>
/// The certificate of the server, and whether it still answers without one. Kept in a folder of the data volume, so that it survives
/// an update. Changes take effect for new connections at once, without a restart.
/// </summary>
public sealed class Https : IDisposable
{
    private sealed record Options(bool HttpOff = false, bool OwnCertificate = false, bool Redirect = false);
    private sealed record Loaded(X509Certificate2 Certificate, SslStreamCertificateContext Context);

    /// <summary>Apps remember the certificate, so a short life would only bring warnings that people learn to click away.</summary>
    private const int SelfSignedYears = 10;
    private readonly string _folder;
    private readonly Lock _lock = new();
    private readonly List<string> _httpUrls, _httpsUrls;
    private readonly int? _publicPort;
    private readonly ListenSource _listen = new();
    private Options _options;
    private volatile Loaded? _current;

    /// <summary>Where browsers that come over HTTP are sent, or null if they stay.</summary>
    public int? RedirectPort => _options.Redirect && _httpsUrls.Count > 0 ? _publicPort : null;
    /// <summary>The port that people use for HTTPS, or null if the server has none.</summary>
    public int? Port => _httpsUrls.Count > 0 ? _publicPort : null;

    /// <summary>Something that went wrong while reading the saved certificate, for the log.</summary>
    public string? Problem { get; private set; }

    public Https(string folder, IConfiguration configuration)
    {
        _folder = folder;
        (_httpUrls, _httpsUrls) = Addresses(configuration);
        _publicPort = int.TryParse(configuration["PUBLIC_HTTPS_PORT"], out var p) ? p : _httpsUrls.Count > 0 ? BindingAddress.Parse(_httpsUrls[0]).Port : null;
        _options = ReadOptions(folder);
        if (_httpsUrls.Count > 0) LoadOrCreate();
        _listen.Set(ListenSettings());
    }

    public void Dispose() => _listen.Dispose();

    /// <summary>Without a way in over HTTPS, HTTP stays on whatever was saved.</summary>
    private bool HttpIsOff => _options.HttpOff && _httpsUrls.Count > 0;

    public HttpsStatus Status => new(_httpsUrls.Count > 0, _publicPort, HttpIsOff, _options.Redirect, _options.OwnCertificate, _current is { } c ? Describe(c.Certificate) : null);
    public byte[] PublicCertificate => _current is { } c ? Encoding.ASCII.GetBytes(c.Certificate.ExportCertificatePem() + "\n") : throw new NotFoundException("The server has no certificate.");

    // ---------------------------------------------------------------- listening

    /// <summary>URLS holds full addresses. Without it, HTTP_PORTS and HTTPS_PORTS hold ports, 8080 and 8443 if they are not set.</summary>
    private static (List<string> Http, List<string> Https) Addresses(IConfiguration configuration)
    {
        static List<string> Split(string? value) => [.. (value ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        var urls = Split(configuration["URLS"]);
        static bool IsHttps(string url) => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (urls.Count > 0) return ([.. urls.Where(u => !IsHttps(u))], [.. urls.Where(IsHttps)]);
        return ([.. Split(configuration["HTTP_PORTS"] ?? "8080").Select(p => "http://*:" + p)], [.. Split(configuration["HTTPS_PORTS"] ?? "8443").Select(p => "https://*:" + p)]);
    }

    private Dictionary<string, string?> ListenSettings()
    {
        var settings = new Dictionary<string, string?>();
        if (!HttpIsOff) foreach (var (i, url) in _httpUrls.Index()) settings[$"Endpoints:Http{i}:Url"] = url;
        foreach (var (i, url) in _httpsUrls.Index()) settings[$"Endpoints:Https{i}:Url"] = url;
        return settings;
    }

    /// <summary>Kestrel opens and closes its ports when these settings change.</summary>
    public void Listen(KestrelServerOptions kestrel)
    {
        var loader = kestrel.Configure(new ConfigurationBuilder().Add(_listen).Build(), reloadOnChange: true);
        for (var i = 0; i < _httpsUrls.Count; i++)
            loader.Endpoint("Https" + i, o => o.ListenOptions.UseHttps(new TlsHandshakeCallbackOptions
            {
                OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificateContext = _current!.Context }),
            }));
    }

    public void SetHttpOff(bool off)
    {
        lock (_lock)
        {
            if (off && _httpsUrls.Count == 0) throw new DeviceRepoException("The server has no HTTPS port, so HTTP has to stay on.");
            Save(_options with { HttpOff = off });
            _listen.Set(ListenSettings());
        }
    }

    /// <summary>On for new servers. One that was there before keeps answering as it did, because its HTTPS port may not be open to everyone yet.</summary>
    public void SetRedirect(bool on) { lock (_lock) Save(_options with { Redirect = on }); }

    /// <summary>For someone who cannot get in any more. Used from the command line while the server may be running.</summary>
    public static void AllowHttp(string folder) => WriteOptions(folder, ReadOptions(folder) with { HttpOff = false, Redirect = false });

    // ---------------------------------------------------------------- certificates

    private string SelfSignedFile => Path.Combine(_folder, "self-signed.pfx");
    private string OwnFile => Path.Combine(_folder, "own.pfx");

    private void LoadOrCreate()
    {
        Directory.CreateDirectory(_folder);
        if (_options.OwnCertificate)
        {
            try { _current = Load(OwnFile); return; }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or DeviceRepoException)
            {
                Problem = $"The certificate that was added could not be read, so the self-signed one is used. {ex.Message}";
                _options = _options with { OwnCertificate = false };
            }
        }
        if (File.Exists(SelfSignedFile))
        {
            try { _current = Load(SelfSignedFile); return; }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or DeviceRepoException)
            {
                Problem = $"The self-signed certificate could not be read, so a new one was made. {ex.Message}";
            }
        }
        _current = Store(SelfSignedFile, MakeSelfSigned([]));
    }

    /// <summary>Goes back to the self-signed certificate. With names, a new one is made for them.</summary>
    public void UseSelfSigned(IReadOnlyCollection<string>? names)
    {
        lock (_lock)
        {
            RequireHttps();
            var next = names is null && File.Exists(SelfSignedFile) ? Load(SelfSignedFile) : Store(SelfSignedFile, MakeSelfSigned(names ?? []));
            Save(_options with { OwnCertificate = false });
            _current = next;
        }
    }

    /// <summary>Takes a certificate from a certificate authority: one PFX file, or PEM or DER files with the key and any intermediate certificates.</summary>
    public void UseOwn(IReadOnlyList<InputFile> files, string? password)
    {
        lock (_lock)
        {
            RequireHttps();
            var chain = ReadCertificate(files, password);
            Check(chain[0]);
            var next = Store(OwnFile, chain);
            Save(_options with { OwnCertificate = true });
            _current = next;
        }
    }

    private void RequireHttps()
    {
        if (_httpsUrls.Count == 0) throw new DeviceRepoException("The server has no HTTPS port.");
    }

    private static X509Certificate2Collection MakeSelfSigned(IReadOnlyCollection<string> names)
    {
        var alternatives = new SubjectAlternativeNameBuilder();
        var all = names.Select(n => n.Trim()).Where(n => n.Length > 0).Append("localhost").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var name in all)
        {
            if (IPAddress.TryParse(name.Trim('[', ']'), out var address)) alternatives.AddIpAddress(address);
            else if (name.Length <= 253 && Uri.CheckHostName(name) == UriHostNameType.Dns) alternatives.AddDnsName(name);
            else throw new DeviceRepoException($"\"{name}\" is not a computer name or an IP address.");
        }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=OpenFieldHub"), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(alternatives.Build());
        // Not an authority: whoever trusts this certificate trusts this server and nothing else.
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        return [request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(SelfSignedYears))];
    }

    /// <summary>Returns the certificate with its key first, then the rest of the chain.</summary>
    private static X509Certificate2Collection ReadCertificate(IReadOnlyList<InputFile> files, string? password)
    {
        if (files.Count == 0) throw new DeviceRepoException("Choose the certificate file.");
        var certificates = new List<X509Certificate2>();
        var keys = new List<string>();
        foreach (var file in files)
        {
            var text = Encoding.Latin1.GetString(file.Data);
            if (text.Contains("-----BEGIN "))
            {
                var pem = new X509Certificate2Collection();
                try { pem.ImportFromPem(text); }
                catch (CryptographicException) { throw new DeviceRepoException($"{file.Name} could not be read. It may be damaged."); }
                certificates.AddRange(pem);
                if (text.Contains("PRIVATE KEY-----")) keys.Add(text);
                else if (pem.Count == 0) throw new DeviceRepoException($"{file.Name} holds neither a certificate nor a private key.");
                continue;
            }
            switch (ContentType(file.Data))
            {
                case X509ContentType.Cert: certificates.Add(X509CertificateLoader.LoadCertificate(file.Data)); break;
                case X509ContentType.Pkcs12:
                    try { certificates.AddRange(X509CertificateLoader.LoadPkcs12Collection(file.Data, password, X509KeyStorageFlags.Exportable)); }
                    catch (CryptographicException) { throw new DeviceRepoException($"{file.Name} could not be opened. Check its password."); }
                    break;
                default: throw new DeviceRepoException($"{file.Name} is not a certificate that the server can read. Use a .pfx file, or .pem or .crt files with the private key.");
            }
        }
        if (certificates.Count == 0) throw new DeviceRepoException("The files hold no certificate.");
        // A file can hold the key of an authority too. That one is not for this server.
        var own = certificates.Where(c => c.HasPrivateKey).OrderBy(IsAuthority).FirstOrDefault() ?? keys.Select(k => Join(certificates, k, password)).FirstOrDefault(c => c is not null);
        if (own is null) throw new DeviceRepoException(keys.Count == 0 ? "The private key is missing. Add its file too, or use a .pfx file that includes it." : "The private key does not belong to the certificate.");
        return [own, .. certificates.Where(c => c.Thumbprint != own.Thumbprint).DistinctBy(c => c.Thumbprint).Select(c => X509CertificateLoader.LoadCertificate(c.RawData))];
    }

    private static bool IsAuthority(X509Certificate2 c) => c.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority);

    private static X509ContentType ContentType(byte[] data)
    {
        try { return X509Certificate2.GetCertContentType(data); }
        catch (CryptographicException) { return X509ContentType.Unknown; }
    }

    private static X509Certificate2? Join(List<X509Certificate2> certificates, string key, string? password)
    {
        using var rsa = RSA.Create();
        using var ec = ECDsa.Create();
        var usable = false;
        foreach (var kind in new AsymmetricAlgorithm[] { rsa, ec })
        {
            try
            {
                if (key.Contains("ENCRYPTED")) kind.ImportFromEncryptedPem(key, password ?? ""); else kind.ImportFromPem(key);
                usable = true;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException) { continue; }
            foreach (var certificate in certificates)
            {
                try
                {
                    if (kind == rsa && certificate.GetRSAPublicKey() is not null) return certificate.CopyWithPrivateKey(rsa);
                    if (kind == ec && certificate.GetECDsaPublicKey() is not null) return certificate.CopyWithPrivateKey(ec);
                }
                catch (Exception ex) when (ex is ArgumentException or CryptographicException) { /* It belongs to another certificate. */ }
            }
        }
        if (!usable) throw new DeviceRepoException(key.Contains("ENCRYPTED") ? "The private key could not be opened. Check its password." : "The private key could not be read. RSA and elliptic curve keys work.");
        return null;
    }

    /// <summary>Refuses what browsers and apps would refuse in any case.</summary>
    private static void Check(X509Certificate2 certificate)
    {
        if (certificate.NotAfter < DateTime.Now) throw new DeviceRepoException($"This certificate expired on {certificate.NotAfter:d MMMM yyyy}.");
        if (certificate.NotBefore > DateTime.Now) throw new DeviceRepoException($"This certificate is not valid before {certificate.NotBefore:d MMMM yyyy}.");
        if (certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is { } use && !use.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value is "1.3.6.1.5.5.7.3.1" or "2.5.29.37.0"))
            throw new DeviceRepoException("This certificate is not meant for a server. Ask for one for server authentication.");
        if (Names(certificate).Count == 0) throw new DeviceRepoException("This certificate names no server under \"Subject Alternative Name\", so browsers would refuse it.");
        if (certificate.GetRSAPublicKey() is { KeySize: < 2048 }) throw new DeviceRepoException("The key of this certificate is too short. RSA needs at least 2048 bits.");
    }

    /// <summary>Saves the certificate for the server's own user, and tries it before it replaces the earlier one.</summary>
    private static Loaded Store(string file, X509Certificate2Collection chain)
    {
        var data = chain.Export(X509ContentType.Pkcs12)!;
        var loaded = Load(data);
        Try(loaded.Context);
        Write(file, data);
        return loaded;
    }

    private static Loaded Load(string file) => Load(File.ReadAllBytes(file));

    private static Loaded Load(byte[] data)
    {
        var all = X509CertificateLoader.LoadPkcs12Collection(data, null, X509KeyStorageFlags.Exportable);
        var own = all.FirstOrDefault(c => c.HasPrivateKey) ?? throw new DeviceRepoException("The private key is missing.");
        return new Loaded(own, SslStreamCertificateContext.Create(own, [.. all.Where(c => c != own)], offline: true));
    }

    /// <summary>Makes one real connection, because the system may refuse a certificate for reasons of its own, such as an old signature.</summary>
    private static void Try(SslStreamCertificateContext context)
    {
        try { Task.Run(async () =>
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var client = new TcpClient();
            var accept = listener.AcceptTcpClientAsync(limit.Token);
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, limit.Token);
            using var server = await accept;
            await using var inner = new SslStream(server.GetStream());
            await using var outer = new SslStream(client.GetStream());
            // Only the certificate itself is tried here, not who trusts it. Nothing else is sent on this connection.
            await Task.WhenAll(inner.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context }, limit.Token),
                outer.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost", RemoteCertificateValidationCallback = (_, c, _, _) => c?.GetCertHashString() == context.TargetCertificate.GetCertHashString() }, limit.Token));
        }).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is AuthenticationException or IOException or CryptographicException or OperationCanceledException or NotSupportedException)
        {
            throw new DeviceRepoException($"The server cannot use this certificate. {(ex.InnerException ?? ex).Message}");
        }
    }

    private static List<string> Names(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault() is { } n ? [.. n.EnumerateDnsNames(), .. n.EnumerateIPAddresses().Select(i => i.ToString())] : [];

    private static CertificateInfo Describe(X509Certificate2 c) =>
        new(c.GetNameInfo(X509NameType.SimpleName, false), c.GetNameInfo(X509NameType.SimpleName, true), Names(c), c.NotBefore, c.NotAfter, Fingerprints.Of(c));

    // ---------------------------------------------------------------- files

    private void Save(Options options)
    {
        WriteOptions(_folder, options);
        _options = options;
    }

    private static Options ReadOptions(string folder)
    {
        var file = Path.Combine(folder, "settings.json");
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Options>(File.ReadAllBytes(file)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    private static void WriteOptions(string folder, Options options)
    {
        Directory.CreateDirectory(folder);
        Write(Path.Combine(folder, "settings.json"), JsonSerializer.SerializeToUtf8Bytes(options));
    }

    /// <summary>Only the server's user may read these. Written beside the old file first, so that a crash leaves one that works.</summary>
    private static void Write(string file, byte[] data)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.Delete(file + ".new");
        using (var stream = new FileStream(file + ".new", options)) { stream.Write(data); stream.Flush(true); }
        File.Move(file + ".new", file, overwrite: true);
    }

    private sealed class ListenSource : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;
        public void Set(Dictionary<string, string?> values) { Data = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase); OnReload(); }
        public void Dispose() { }
    }
}

public sealed record SelfSignedRequest(List<string>? Names);
public sealed record HttpChoice(bool? Off, bool? Redirect);

internal static class HttpsEndpoints
{
    /// <summary>For administrators only.</summary>
    public static void MapHttps(this WebApplication app)
    {
        var api = app.MapGroup("/api/https").DisableAntiforgery().ForAdministrators();
        api.MapGet("", (HttpContext http, Https https) => new { https.Status, viaHttps = http.Request.IsHttps });
        api.MapGet("/certificate", (Https https) => Results.Bytes(https.PublicCertificate, "application/x-pem-file", "openfieldhub.crt"));
        api.MapPost("/certificate", async (HttpContext http, Https https) =>
        {
            RequireHttps(http);
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form.Files.Sum(f => f.Length) > 1024 * 1024) throw new DeviceRepoException("These files are too large to be a certificate.");
            https.UseOwn(await ApiEndpoints.ReadFiles(form.Files), form["password"].ToString() is { Length: > 0 } p ? p : null);
            return https.Status;
        });
        api.MapPost("/self-signed", (SelfSignedRequest body, HttpContext http, Https https) => { RequireHttps(http); https.UseSelfSigned(body.Names); return https.Status; });
        api.MapPut("/http", (HttpChoice body, HttpContext http, Https https) => { RequireHttps(http); if (body.Off is { } off) https.SetHttpOff(off); if (body.Redirect is { } on) https.SetRedirect(on); return https.Status; });
    }

    /// <summary>Keeps private keys off the open network, and proves that the administrator still gets in once HTTP is off.</summary>
    private static void RequireHttps(HttpContext http)
    {
        if (!http.Request.IsHttps) throw new Refused(400, "Open this page over HTTPS to change this.");
    }
}
