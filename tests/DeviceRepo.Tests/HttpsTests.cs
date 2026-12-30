using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

public sealed class HttpsTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private Https Open(params (string, string?)[] settings) =>
        new(_folder["https"], new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Item1, s.Item2))).Build());

    private static InputFile Pem(string name, string text) => new(name, Encoding.ASCII.GetBytes(text));

    /// <summary>An authority, an intermediate one, and a server certificate from it, as a company would issue them.</summary>
    private sealed class Authority
    {
        public readonly X509Certificate2 Root, Middle;
        public Authority()
        {
            using var rootKey = RSA.Create(2048);
            var root = new CertificateRequest("CN=Test root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            Root = root.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-3), DateTimeOffset.UtcNow.AddYears(5));
            using var middleKey = RSA.Create(2048);
            var middle = new CertificateRequest("CN=Test issuing authority", middleKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            middle.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            Middle = middle.Create(Root, DateTimeOffset.UtcNow.AddYears(-3), DateTimeOffset.UtcNow.AddYears(4), [1, 2, 3]).CopyWithPrivateKey(middleKey);
        }

        public X509Certificate2 Issue(AsymmetricAlgorithm key, string? name = "files.example.com", int fromDays = -1, int untilDays = 300, string use = "1.3.6.1.5.5.7.3.1")
        {
            var request = key is RSA rsa ? new CertificateRequest("CN=files", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) : new CertificateRequest("CN=files", (ECDsa)key, HashAlgorithmName.SHA256);
            if (name is not null) { var names = new SubjectAlternativeNameBuilder(); names.AddDnsName(name); request.CertificateExtensions.Add(names.Build()); }
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(use)], false));
            var issued = request.Create(Middle.SubjectName, X509SignatureGenerator.CreateForRSA(Middle.GetRSAPrivateKey()!, RSASignaturePadding.Pkcs1), DateTimeOffset.UtcNow.AddDays(fromDays), DateTimeOffset.UtcNow.AddDays(untilDays), RandomNumberGenerator.GetBytes(8));
            return key is RSA r ? issued.CopyWithPrivateKey(r) : issued.CopyWithPrivateKey((ECDsa)key);
        }
    }

    [Fact]
    public void A_self_signed_certificate_is_made_once_and_kept()
    {
        using var https = Open();
        var first = https.Status.Certificate!;
        Assert.True(first.Until > DateTimeOffset.UtcNow.AddYears(9));
        Assert.Equal(["localhost"], first.Names);
        using (var again = Open()) Assert.Equal(first.Fingerprint, again.Status.Certificate!.Fingerprint);
        https.UseSelfSigned(["files.example.com", "192.168.1.20"]);
        Assert.Equal(["files.example.com", "localhost", "192.168.1.20"], https.Status.Certificate!.Names);
        Assert.NotEqual(first.Fingerprint, https.Status.Certificate.Fingerprint);
        Assert.Throws<DeviceRepoException>(() => https.UseSelfSigned(["not a name"]));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_folder["https"], "self-signed.pfx")));
    }

    [Fact]
    public void A_certificate_from_an_authority_is_read_in_the_usual_formats()
    {
        var authority = new Authority();
        using var rsa = RSA.Create(2048);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var https = Open();
        var selfSigned = https.Status.Certificate!.Fingerprint;
        var certificate = authority.Issue(rsa);
        var limits = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2000);

        void Accepts(X509Certificate2 expected, string? password, params InputFile[] files)
        {
            https.UseSelfSigned(null);
            Assert.Equal(selfSigned, https.Status.Certificate!.Fingerprint);
            https.UseOwn(files, password);
            Assert.True(https.Status.OwnCertificate);
            Assert.Equal((DeviceRepo.Core.Sync.Fingerprints.Of(expected), "Test issuing authority"), (https.Status.Certificate!.Fingerprint, https.Status.Certificate.Issuer));
            using var again = Open();
            Assert.Null(again.Problem);
            Assert.Equal(https.Status.Certificate.Fingerprint, again.Status.Certificate!.Fingerprint);
        }

        Accepts(certificate, "secret", new InputFile("files.pfx", new X509Certificate2Collection { authority.Root, authority.Middle, certificate }.Export(X509ContentType.Pkcs12, "secret")!));
        Accepts(certificate, null, Pem("chain.pem", authority.Middle.ExportCertificatePem() + "\n" + certificate.ExportCertificatePem()), Pem("files.key", rsa.ExportRSAPrivateKeyPem()));
        Accepts(certificate, "secret", new InputFile("files.cer", certificate.Export(X509ContentType.Cert)), Pem("files.key", rsa.ExportEncryptedPkcs8PrivateKeyPem("secret", limits)));
        var small = authority.Issue(ec);
        Accepts(small, null, Pem("all.pem", small.ExportCertificatePem() + "\n" + ec.ExportPkcs8PrivateKeyPem() + "\n" + authority.Middle.ExportCertificatePem()));
    }

    [Fact]
    public void A_certificate_that_would_not_work_is_refused_and_the_old_one_stays()
    {
        var authority = new Authority();
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        using var weak = RSA.Create(1024);
        using var https = Open();
        var before = https.Status;
        void Refuses(string reason, string? password, params InputFile[] files)
        {
            Assert.Contains(reason, Assert.Throws<DeviceRepoException>(() => https.UseOwn(files, password)).Message);
            Assert.Equal((before.OwnCertificate, before.Certificate!.Fingerprint), (https.Status.OwnCertificate, https.Status.Certificate!.Fingerprint));
        }
        InputFile Pfx(X509Certificate2 c) => new("files.pfx", c.Export(X509ContentType.Pkcs12, "secret"));
        var good = authority.Issue(key);
        Refuses("Check its password", "wrong", Pfx(good));
        Refuses("private key is missing", null, Pem("files.crt", good.ExportCertificatePem()));
        Refuses("does not belong", null, Pem("files.crt", good.ExportCertificatePem()), Pem("files.key", other.ExportPkcs8PrivateKeyPem()));
        Refuses("password", null, Pem("files.crt", good.ExportCertificatePem()), Pem("files.key", key.ExportEncryptedPkcs8PrivateKeyPem("secret", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2000))));
        Refuses("no certificate", null, Pem("files.key", key.ExportPkcs8PrivateKeyPem()));
        Refuses("not a certificate", null, Pem("notes.txt", "hello"));
        Refuses("expired", "secret", Pfx(authority.Issue(key, fromDays: -20, untilDays: -2)));
        Refuses("not valid before", "secret", Pfx(authority.Issue(key, fromDays: 5)));
        Refuses("names no server", "secret", Pfx(authority.Issue(key, name: null)));
        Refuses("not meant for a server", "secret", Pfx(authority.Issue(key, use: "1.3.6.1.5.5.7.3.2")));
        Refuses("too short", "secret", Pfx(authority.Issue(weak)));
    }

    [Fact]
    public void Http_stays_on_where_there_is_no_other_way_in()
    {
        using (var https = Open()) { https.SetHttpOff(true); Assert.True(https.Status.HttpOff); }
        using (var plain = Open(("URLS", "http://127.0.0.1:8080")))
        {
            Assert.Equal((false, false), (plain.Status.Available, plain.Status.HttpOff));
            Assert.Throws<DeviceRepoException>(() => plain.SetHttpOff(true));
        }
        using (var https = Open()) Assert.True(https.Status.HttpOff);
        Https.AllowHttp(_folder["https"]);
        using (var https = Open()) Assert.False(https.Status.HttpOff);
    }

    [Fact]
    public void A_damaged_certificate_does_not_stop_the_server()
    {
        using var key = RSA.Create(2048);
        using (var https = Open()) https.UseOwn([new("files.pfx", new Authority().Issue(key).Export(X509ContentType.Pkcs12))], null);
        File.WriteAllText(Path.Combine(_folder["https"], "own.pfx"), "damaged");
        using var after = Open();
        Assert.NotNull(after.Problem);
        Assert.False(after.Status.OwnCertificate);
        Assert.NotNull(after.Status.Certificate);
    }

    [Fact]
    public async Task Only_an_administrator_changes_it_and_only_over_https()
    {
        const string password = "correct horse battery";
        using var server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => { b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", password); });
        server.Services.GetRequiredService<Accounts>().Add("ann", password, false);
        async Task<HttpClient> Browser(string user, string address, HttpClient? http = null)
        {
            if (http is null) { http = server.CreateClient(new() { BaseAddress = new Uri(address) }); http.DefaultRequestHeaders.Add("X-DeviceRepo", "1"); }
            (await http.PostAsJsonAsync(address + "/api/auth/login", new { userName = user, password })).EnsureSuccessStatusCode();
            return http;
        }
        using var ann = await Browser("ann", "https://localhost");
        foreach (var path in new[] { "/api/https", "/API/HTTPS", "/api/https/certificate" }) Assert.Equal(HttpStatusCode.Forbidden, (await ann.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.PutAsJsonAsync("/api/https/http", new { off = true })).StatusCode);

        using var boss = await Browser("boss", "https://localhost");
        // The same browser over HTTP: its sign-in there does not get in the way of the secure one.
        await Browser("boss", "http://localhost", boss);
        Assert.Equal(HttpStatusCode.OK, (await boss.GetAsync("http://localhost/api/https")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PutAsJsonAsync("http://localhost/api/https/http", new { off = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("https://localhost/api/https/http", new { off = true })).StatusCode);
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", await boss.GetStringAsync("https://localhost/api/https/certificate"));
    }
}
