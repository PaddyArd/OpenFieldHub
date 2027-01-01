using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>Searching another server that is a catalogue, and copying from it.</summary>
public sealed class CatalogueSourceTests : IDisposable
{
    private const string Password = "correct horse battery";
    private static readonly Catalogue Source = new("c", "https://files.example.com/repo/");
    private readonly TempFolder _folder = new();
    private readonly Repository _here;
    private WebApplicationFactory<Program>? _server;

    public CatalogueSourceTests() => _here = new Repository(_folder["here"], true);
    public void Dispose() { _here.Dispose(); _server?.Dispose(); _folder.Dispose(); }

    private WebApplicationFactory<Program> Start(string mode, string? networks = null) => _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); b.UseSetting("SERVER_MODE", mode);
        if (networks is not null) b.UseSetting("CATALOGUE_NETWORKS", networks);
    });

    /// <summary>Takes the path of the proxy away, as a real one does.</summary>
    private sealed class Proxy(HttpMessageHandler server) : DelegatingHandler(server)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.StartsWith("/repo/", request.RequestUri!.AbsolutePath);
            request.RequestUri = new Uri("http://localhost" + request.RequestUri.PathAndQuery["/repo".Length..]);
            return base.SendAsync(request, ct);
        }
    }

    private sealed class Answer(Func<string, HttpResponseMessage> make) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(make(request.RequestUri!.PathAndQuery));
    }

    [Fact]
    public async Task Files_come_over_checked_again_and_never_as_verified()
    {
        var there = Start(ServerModes.Catalogue).Services.GetRequiredService<Repository>();
        string Add(InputFile file, string state) { var r = there.Import([file], new() { Author = "zed" })[0]; there.SetTrust([r.RevisionId!], state, "secret reason", "zed", true); return r.DeviceId!; }
        var verified = Add(Samples.GsdFile(), TrustStates.Verified); var vendor = Add(Samples.Eds(), TrustStates.Vendor); var draft = Add(Samples.Gsdml(), TrustStates.Draft);
        there.AddPicture(verified, "PUMP_N.png", Samples.Png, "Front", "zed"); there.AddDocument(verified, "manual.pdf", Samples.Pdf("One"), "Manual", "zed"); there.LinkDocument(verified, "https://example.com/manual", "Page", "zed");
        there.AddDocument(verified, "tool.exe", Samples.Bytes("MZ"), null, "zed");

        using var client = new CatalogueClient(Source, new Proxy(_server!.Server.CreateHandler()));
        await client.CheckAsync();
        Assert.Equal(verified, Assert.Single((await client.SearchAsync("0x0ABC")).Items).Id);
        Assert.Equal(3, (await client.SearchAsync(null)).Total);

        var report = await client.CopyAsync(_here, verified, true, "ann", false);
        Assert.Equal((verified, 3), (report.DeviceId, report.Extras));
        Assert.Contains("tool.exe", Assert.Single(report.Problems));
        var device = _here.GetDevice(verified);
        var revision = device.Lines[0].Revisions[0];
        Assert.Equal((TrustStates.Unverified, "ann", "Internal Verified on files.example.com/repo, not checked here"), (device.Trust[revision.Id].State, revision.Author, device.Trust[revision.Id].Note));
        Assert.Contains(Source.Url, revision.Notes); Assert.Contains(Identity.Sha256(Samples.GsdFile().Data), revision.Notes);
        Assert.Equal(Samples.GsdFile().Data, _here.GetContent(revision));
        Assert.DoesNotContain("zed", JsonSerializer.Serialize(device)); Assert.DoesNotContain("secret", JsonSerializer.Serialize(device));
        foreach (var (id, state) in new[] { (vendor, TrustStates.Vendor), (draft, TrustStates.Draft) })
        {
            await client.CopyAsync(_here, id, false, "ann", false);
            Assert.Equal((state, "Copied from files.example.com/repo"), (_here.GetDevice(id).Trust.Values.Single().State, _here.GetDevice(id).Trust.Values.Single().Note));
        }

        // Copying again changes nothing, also not what was decided here meanwhile.
        _here.SetTrust([revision.Id], TrustStates.Verified, "Tested", "ann", true);
        report = await client.CopyAsync(_here, verified, true, "ann", false);
        Assert.Equal((ImportStatus.Duplicate, 0), (report.Files.Single().Status, report.Extras));
        Assert.Equal((TrustStates.Verified, 3), (_here.GetDevice(verified).Trust[revision.Id].State, _here.GetDevice(verified).Documents.Count + _here.GetDevice(verified).Pictures.Count));

        // A file that was edited there is not the vendor's.
        there.SaveText(there.GetDevice(verified).Lines[0].CurrentId, there.GetText(there.GetRevision(there.GetDevice(verified).Lines[0].CurrentId)).Text + "; x\n", "x", "zed");
        await client.CopyAsync(_here, verified, false, "ann", false);
        var now = _here.GetDevice(verified);
        Assert.Equal((Origins.Modified, TrustStates.Draft), (now.Lines[0].Revisions.Single(r => r.Id == now.Lines[0].CurrentId).Origin, now.Trust[now.Lines[0].CurrentId].State));
        Assert.Equal("1.0", now.Lines[0].Revisions.Single(r => r.Id == now.Lines[0].CurrentId).CommunityVersion);
        // What was deleted here does not come back this way for everyone.
        _here.SetDeviceDeleted(verified, true, "boss");
        Assert.Contains("deleted", (await Assert.ThrowsAsync<DeviceRepoException>(() => client.CopyAsync(_here, verified, false, "ann", false))).Message);
    }

    [Fact]
    public async Task Nothing_is_copied_from_a_private_catalogue()
    {
        Start(ServerModes.PrivateCatalogue);
        using var client = new CatalogueClient(Source, new Proxy(_server!.Server.CreateHandler()));
        Assert.Contains("people with an account", (await Assert.ThrowsAsync<DeviceRepoException>(() => client.CheckAsync())).Message);
    }

    [Fact]
    public async Task A_workspace_is_no_catalogue()
    {
        Start(ServerModes.Workspace);
        using var client = new CatalogueClient(Source, new Proxy(_server!.Server.CreateHandler()));
        Assert.Contains("not a catalogue", (await Assert.ThrowsAsync<DeviceRepoException>(() => client.CheckAsync())).Message);
    }

    [Fact]
    public async Task A_hostile_catalogue_gets_nothing_in()
    {
        var good = Samples.GsdFile().Data; var sha = Identity.Sha256(good);
        object Detail(string file, string hash) => new { device = new { id = "d", format = "GSD" }, lines = new[] { new { variant = "", language = "default", currentId = "r", headIds = new[] { "r" }, conflict = false, revisions = new[] { new { id = "r", deviceId = "d", fileName = file, sha256 = hash } } } }, pictures = Array.Empty<object>(), documents = Array.Empty<object>(), trust = new { } };
        async Task Refused(string why, Func<string, HttpResponseMessage> make)
        {
            using var client = new CatalogueClient(Source, new Answer(make));
            Assert.Contains(why, (await Assert.ThrowsAnyAsync<DeviceRepoException>(() => client.CopyAsync(_here, "d", true, "ann", true))).Message);
            Assert.Equal(0, _here.Search(new()).Total);
        }
        static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
        Func<string, HttpResponseMessage> With(string file, string hash, byte[] data) => path => path.EndsWith("/file") ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) } : new(HttpStatusCode.OK) { Content = JsonContent.Create(Detail(file, hash)) };

        await Refused("did not arrive", With("a.gsd", new string('0', 64), good));
        await Refused("not as an OpenFieldHub catalogue", With("a.gsd", "../../etc/passwd", good));
        await Refused("name", With("a.zip", sha, good));
        await Refused("name", With("a\u202Edsg.gsd", sha, good));
        await Refused("larger than", With("a.gsd", sha, new byte[(64 << 20) + 1]));
        foreach (var text in new[] { "", "null", "{}", "<html>", "[]", """{"device":null,"lines":null}""", """{"device":{"id":"d"},"lines":[null],"pictures":[],"documents":[],"trust":{}}""" }) await Refused("not as an OpenFieldHub catalogue", _ => Text(text));
        await Refused("leads on", _ => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://169.254.169.254/") } });
        await Refused("wait", _ => new(HttpStatusCode.TooManyRequests));
        await Refused("error (500)", _ => new(HttpStatusCode.InternalServerError) { Content = new StringContent("""{"error":"Call this number"}""") });
    }

    [Theory]
    [InlineData("8.8.8.8", true), InlineData("2606:4700::1111", true)]
    [InlineData("127.0.0.1", false), InlineData("10.1.2.3", false), InlineData("172.18.0.1", false), InlineData("192.168.1.1", false), InlineData("169.254.169.254", false), InlineData("100.100.1.1", false), InlineData("0.0.0.0", false), InlineData("224.0.0.1", false), InlineData("255.255.255.255", false)]
    [InlineData("::1", false), InlineData("::", false), InlineData("fe80::1", false), InlineData("fd00::1", false), InlineData("::ffff:10.0.0.1", false), InlineData("::ffff:8.8.8.8", true), InlineData("64:ff9b::a00:1", false), InlineData("2002:a00:1::", false), InlineData("2001:0:a00:1::", false), InlineData("ff02::1", false)]
    public void Only_addresses_of_the_internet_are_public(string address, bool expected) => Assert.Equal(expected, Catalogues.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task A_workspace_reaches_no_machine_of_its_own_network_unless_allowed()
    {
        using var listener = new HttpListener();
        var port = Random.Shared.Next(20000, 40000); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var asked = 0;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c; try { c = await listener.GetContextAsync(); } catch { return; }
                Interlocked.Increment(ref asked);
                var text = c.Request.Url!.AbsolutePath == "/api/info" ? """{"product":"x","version":"","libraryId":"l","visitors":true,"mode":"catalogue"}""" : """{"items":[],"total":0}""";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(text)); c.Response.Close();
            }
        });
        async Task<HttpClient> Browser(string user)
        {
            var http = _server!.CreateClient(); http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
            (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
            return http;
        }
        async Task<(HttpStatusCode, string)> Add(HttpClient http, string url) { var r = await http.PostAsJsonAsync("/api/catalogues", new { url }); return (r.StatusCode, await r.Content.ReadAsStringAsync()); }

        Start(ServerModes.Workspace).Services.GetRequiredService<Accounts>().Add("ann", Password, false);
        var boss = await Browser("boss");
        foreach (var host in new[] { "127.0.0.1", "localhost" }) Assert.Contains("CATALOGUE_NETWORKS", (await Add(boss, $"http://{host}:{port}")).Item2);
        foreach (var url in new[] { "http://example.com", "ftp://example.com", "https://a:b@example.com", "" }) Assert.Equal(HttpStatusCode.BadRequest, (await Add(boss, url)).Item1);
        Assert.Equal(HttpStatusCode.Forbidden, (await Add(await Browser("ann"), $"http://127.0.0.1:{port}")).Item1);
        Assert.Equal((0, 0), (asked, _server!.Services.GetRequiredService<Repository>().GetCatalogues().Count));

        _server.Dispose(); Start(ServerModes.Workspace, "127.0.0.0/8");
        boss = await Browser("boss");
        Assert.Equal(HttpStatusCode.OK, (await Add(boss, $"http://127.0.0.1:{port}")).Item1);
        var listed = (await (await Browser("ann")).GetFromJsonAsync<JsonElement>("/api/catalogues"))[0];
        Assert.Equal($"127.0.0.1:{port}", listed.GetProperty("name").GetString());
        Assert.Equal(0, (await (await Browser("ann")).GetFromJsonAsync<JsonElement>($"/api/catalogues/{listed.GetProperty("id").GetString()}/devices?text=x")).GetProperty("total").GetInt32());
        (await boss.DeleteAsync("/api/catalogues/" + listed.GetProperty("id").GetString())).EnsureSuccessStatusCode();
        Assert.Empty(_server.Services.GetRequiredService<Repository>().GetCatalogues());
        listener.Stop();
    }
}
