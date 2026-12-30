using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Core.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceRepo.Tests;

/// <summary>The server's part of an update, with a made-up GitHub and a helper that only leaves its files.</summary>
public sealed class UpdateServerTests : IAsyncLifetime
{
    private const string Password = "correct horse battery";
    private static readonly string Own = typeof(DeviceRepo.Server.Accounts).Assembly.GetName().Version!.ToString(3);
    private readonly TempFolder _folder = new();
    private WebApplication _gitHub = null!;
    private WebApplicationFactory<Program>? _server;
    private readonly Dictionary<string, List<(string Kind, byte[] Data)>> _releases = [];
    private string _token = "secret-token";
    private bool _damaged, _public;
    private ReleaseKey _key = ReleaseKey.None;
    private Func<byte[], byte[]>? _sign;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        _gitHub = builder.Build();
        _gitHub.Use(async (http, next) => { if (http.Request.Headers.Authorization == "Bearer " + _token || _public && http.Request.Headers.Authorization.Count == 0) await next(); else http.Response.StatusCode = 401; });
        _gitHub.MapGet("/repos/me/repo/releases/latest", (HttpContext http) => Release(http, _releases.Keys.LastOrDefault()));
        _gitHub.MapGet("/repos/me/repo/releases/tags/v{version}", (string version, HttpContext http) => Release(http, version));
        _gitHub.MapGet("/asset/{version}/{name}", (string version, string name) => Results.Bytes(name == "release.json.sig" ? _sign!(JsonSerializer.SerializeToUtf8Bytes(Manifest(version), JsonSerializerOptions.Web)) : name == "release.json" ? JsonSerializer.SerializeToUtf8Bytes(Manifest(version), JsonSerializerOptions.Web)
            : _damaged ? new byte[_releases[version].First(f => Name(version, f.Kind) == name).Data.Length] : _releases[version].First(f => Name(version, f.Kind) == name).Data));
        await _gitHub.StartAsync();
    }

    public async Task DisposeAsync() { _server?.Dispose(); await _gitHub.DisposeAsync(); _folder.Dispose(); }

    private static string Name(string version, string kind) => $"app-{version}-{kind}.bin";
    private ReleaseManifest Manifest(string version) => new(version, version.StartsWith("90.") ? UpdateFiles.Protocol + 1 : UpdateFiles.Protocol, version.StartsWith("9") ? SyncClient.Protocol + 1 : SyncClient.MinimumProtocol,
        [.. _releases[version].Select(f => new ReleaseFile(Name(version, f.Kind), f.Kind, f.Data.Length, Convert.ToHexStringLower(SHA256.HashData(f.Data))))]);
    private IResult Release(HttpContext http, string? version) => version is null || !_releases.TryGetValue(version, out var files) ? Results.NotFound() : Results.Json(new
    {
        body = "What is new", published_at = "2026-12-30T10:00:00Z",
        assets = files.Select(f => Name(version, f.Kind)).Append("release.json").Concat(_sign is null ? [] : ["release.json.sig"]).Select(n => new { name = n, url = $"http://{http.Request.Host}/asset/{version}/{n}" }),
    });

    private static byte[] Some(int size) => RandomNumberGenerator.GetBytes(size);
    private WebApplicationFactory<Program> Start(bool token = true, params (string, string)[] more)
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in new[] { ("DATA_DIR", _folder["server"]), ("DOWNLOADS_DIR", _folder["downloads"]), ("BACKUPS_DIR", _folder["backups"]), ("ADMIN_USERNAME", "boss"), ("ADMIN_PASSWORD", Password),
                ("UPDATE_API", _gitHub.Urls.First()), ("UPDATE_REPOSITORY", "me/repo"), ("UPDATE_CHECK", token ? "on" : "off"), ("UPDATE_TOKEN", token ? _token : "") }.Concat(more)) b.UseSetting(key, value);
            b.ConfigureServices(s => s.AddSingleton(_key));
        });
        _server.Services.GetRequiredService<DeviceRepo.Server.Accounts>().Add("ann", Password, false);
        return _server;
    }

    private async Task<HttpClient> Browser(string user)
    {
        var http = _server!.CreateClient(); http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    private void HelperSays(UpdateStep step, UpdateRequest? request = null, string? message = null, DateTimeOffset? at = null)
    {
        Directory.CreateDirectory(_folder["backups"]);
        UpdateFiles.Write(Path.Combine(_folder["backups"], UpdateFiles.Status), new UpdaterStatus { SeenAt = at ?? DateTimeOffset.UtcNow, Step = step, Request = request, Message = message, Protocol = UpdateFiles.Protocol });
    }

    private static async Task<JsonElement> Until(HttpClient http, Func<JsonElement, bool> reached)
    {
        for (var i = 0; ; i++)
        {
            var now = await http.GetFromJsonAsync<JsonElement>("/api/updates");
            if (reached(now)) return now;
            Assert.True(i < 200, "It did not happen: " + now); await Task.Delay(50);
        }
    }

    [Fact]
    public async Task A_redirect_keeps_the_token_at_GitHub_and_drops_it_elsewhere()
    {
        _releases["8.1.0"] = [("server", Some(20_000)), ("windows-setup", Some(4000))];
        // The file store of GitHub. It notes what it is sent.
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        await using var store = builder.Build();
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        store.MapGet("/{version}/{name}", (string version, string name, HttpContext http) => { sent.Enqueue(http.Request.Headers.Authorization.ToString()); return Results.Bytes(_releases[version].First(f => Name(version, f.Kind) == name).Data); });
        await store.StartAsync();
        // The repository was renamed: its old address leads to its number, and that one still asks for the token.
        _gitHub.MapGet("/repos/me/old-name/releases/{**rest}", (string rest) => Results.Redirect("/repositories/1/releases/" + rest, permanent: true));
        _gitHub.MapGet("/repositories/1/releases/latest", () => Results.Json(new
        {
            body = "", published_at = "2026-12-30T10:00:00Z",
            assets = _releases["8.1.0"].Select(f => Name("8.1.0", f.Kind)).Append("release.json").Select(n => new { name = n, url = $"{_gitHub.Urls.First()}/{(n == "release.json" ? "asset" : "stored")}/8.1.0/{n}" }),
        }));
        _gitHub.MapGet("/stored/{version}/{name}", (string version, string name) => Results.Redirect($"{store.Urls.First()}/{version}/{name}"));
        _gitHub.MapGet("/repos/me/loop/releases/latest", () => Results.Redirect("/repos/me/loop/releases/latest"));

        using var releases = new DeviceRepo.Server.Releases(Settings("me/old-name"), ReleaseKey.None);
        var found = await releases.GetAsync(null, default);
        Assert.Equal("8.1.0", found?.Manifest.Version);
        var file = found!.Manifest.Files.First(f => f.Kind == "server");
        await releases.DownloadAsync(found, file, Directory.CreateDirectory(_folder["files"]).FullName, _ => { }, default);
        Assert.Equal(_releases["8.1.0"][0].Data, await File.ReadAllBytesAsync(Path.Combine(_folder["files"], file.Name)));
        Assert.Equal("", Assert.Single(sent));

        using var loop = new DeviceRepo.Server.Releases(Settings("me/loop"), ReleaseKey.None);
        await Assert.ThrowsAsync<DeviceRepo.Server.ReleaseException>(() => loop.GetAsync(null, default));
    }

    private IConfiguration Settings(string repository) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["UPDATE_API"] = _gitHub.Urls.First(), ["UPDATE_REPOSITORY"] = repository, ["UPDATE_TOKEN"] = _token }).Build();

    [Fact]
    public async Task An_administrator_starts_the_update_and_the_helper_gets_a_whole_file()
    {
        _releases[Own] = [("windows-setup", Some(3000))];
        _releases["8.1.0"] = [("server", Some(200_000)), ("windows-setup", Some(4000)), ("linux-tar", Some(5000))];
        Start();
        using var boss = await Browser("boss"); using var ann = await Browser("ann");
        foreach (var (method, path) in new[] { (HttpMethod.Get, ""), (HttpMethod.Post, "/check"), (HttpMethod.Post, "/start") })
            Assert.Equal(HttpStatusCode.Forbidden, (await ann.SendAsync(new HttpRequestMessage(method, "/api/updates" + path) { Content = method == HttpMethod.Post ? JsonContent.Create(new { version = "8.1.0" }) : null })).StatusCode);

        var seen = await Until(boss, u => u.GetProperty("latest").ValueKind == JsonValueKind.Object && u.GetProperty("apps").GetInt32() == 1);
        Assert.True(seen.GetProperty("latest").GetProperty("newer").GetBoolean());
        Assert.DoesNotContain(_token, seen.ToString());
        async Task<string> Try(string version) { var r = await boss.PostAsJsonAsync("/api/updates/start", new { version }); return r.IsSuccessStatusCode ? "" : (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!; }
        Assert.Contains("not running", await Try("8.1.0"));
        HelperSays(UpdateStep.Idle, at: DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.Contains("not running", await Try("8.1.0"));
        HelperSays(UpdateStep.Idle);
        Assert.Contains("not the newest", await Try("8.0.0"));

        _damaged = true;
        Assert.Equal("", await Try("8.1.0"));
        await Until(boss, u => u.GetProperty("work") is { ValueKind: JsonValueKind.Object } w && w.GetProperty("error").GetString()?.Contains("damaged") == true);
        _damaged = false; HelperSays(UpdateStep.Idle);
        Assert.Equal("", await Try("8.1.0"));
        Assert.Contains("already running", await Try("8.1.0"));
        await Until(boss, u => u.GetProperty("work") is { ValueKind: JsonValueKind.Object } w && w.GetProperty("waiting").GetBoolean());
        var request = UpdateFiles.Read<UpdateRequest>(Path.Combine(_folder["downloads"], UpdateFiles.Request))!;
        Assert.Equal((Own, "8.1.0", "boss"), (request.From, request.Version, request.By));
        Assert.Equal(_releases["8.1.0"][0].Data, File.ReadAllBytes(Path.Combine(_folder["downloads"], request.File)));
        Assert.True(File.Exists(Path.Combine(_folder["downloads"], "apps", "8.1.0", "release.json")));

        HelperSays(UpdateStep.Failed, request, "No.");
        var failed = await Until(boss, u => u.GetProperty("work").ValueKind == JsonValueKind.Null);
        Assert.Equal(("Failed", "No."), (failed.GetProperty("last").GetProperty("step").GetString(), failed.GetProperty("last").GetProperty("message").GetString()));
    }

    [Fact]
    public async Task Only_releases_signed_by_the_publisher_are_taken_once_there_is_a_key()
    {
        using var own = ECDsa.Create(ECCurve.NamedCurves.nistP256); using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] Sign(ECDsa key, byte[] data) => key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        _key = new ReleaseKey(other.ExportSubjectPublicKeyInfoPem().Replace("\n", "\r\n") + "\n" + own.ExportSubjectPublicKeyInfoPem());
        Assert.True(_key.HasSigned([1, 2], Sign(own, [1, 2]))); Assert.True(_key.HasSigned([1, 2], Sign(other, [1, 2])));
        Assert.False(_key.HasSigned([1, 3], Sign(own, [1, 2]))); Assert.False(_key.HasSigned([1, 2], [9])); Assert.False(_key.HasSigned([1, 2], null));
        _key = new ReleaseKey(own.ExportSubjectPublicKeyInfoPem());

        _releases[Own] = [("windows-setup", Some(3000))];
        _releases["8.1.0"] = [("server", Some(2000)), ("windows-setup", Some(4000))];
        Start(); HelperSays(UpdateStep.Idle);
        using var boss = await Browser("boss");
        async Task<string?> Check() => (await (await boss.PostAsync("/api/updates/check", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString();
        Assert.Contains("not signed", await Check());
        _sign = d => Sign(other, d);
        Assert.Contains("not signed", await Check());
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PostAsJsonAsync("/api/updates/start", new { version = "8.1.0" })).StatusCode);
        _sign = d => Sign(own, d);
        Assert.Null(await Check());
        await Until(boss, u => u.GetProperty("apps").GetInt32() == 1);
        var apps = (await boss.GetFromJsonAsync<AppList>("/api/apps"))!;
        Assert.True(_key.HasSigned(apps.Manifest, apps.Signature));

        // The helper gets what it needs to check the same by itself.
        Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/updates/start", new { version = "8.1.0" })).StatusCode);
        await Until(boss, u => u.GetProperty("work") is { ValueKind: JsonValueKind.Object } w && w.GetProperty("waiting").GetBoolean());
        Assert.True(_key.HasSigned(File.ReadAllBytes(Path.Combine(_folder["downloads"], UpdateFiles.Manifest)), File.ReadAllBytes(Path.Combine(_folder["downloads"], UpdateFiles.Signature))));
    }

    [Fact]
    public async Task Versions_for_a_newer_helper_or_newer_apps_say_so()
    {
        _releases["90.0.0"] = [("server", Some(10))];
        Start(); HelperSays(UpdateStep.Idle);
        using var boss = await Browser("boss");
        var latest = (await Until(boss, u => u.GetProperty("latest").ValueKind == JsonValueKind.Object)).GetProperty("latest");
        Assert.True(latest.GetProperty("byHand").GetBoolean()); Assert.True(latest.GetProperty("appsStop").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PostAsJsonAsync("/api/updates/start", new { version = "90.0.0" })).StatusCode);
        _releases.Clear();
        Assert.Contains("no release yet", (await (await boss.PostAsync("/api/updates/check", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString());
        _token = "another";
        Assert.Contains("does not accept the token", (await (await boss.PostAsync("/api/updates/check", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problem").GetString());
    }

    [Fact]
    public async Task Apps_are_offered_to_everyone_who_is_signed_in()
    {
        _releases[Own] = [("server", Some(10)), ("windows-setup", Some(300_000))];
        Start();
        using var boss = await Browser("boss"); using var ann = await Browser("ann");
        await Until(boss, u => u.GetProperty("apps").GetInt32() == 1);
        var file = Assert.Single((await ann.GetFromJsonAsync<AppList>("/api/apps"))!.Files);
        Assert.Equal(HttpStatusCode.NotFound, (await ann.GetAsync("/api/apps/release.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ann.GetAsync("/api/apps/..%2F..%2Fserver%2Faccounts.db")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _server!.CreateClient().GetAsync("/api/apps/" + file.Name)).StatusCode);

        using var client = await Client("ann");
        var path = await client.DownloadAppAsync(file, _folder.Path);
        Assert.Equal(_releases[Own][1].Data, File.ReadAllBytes(path));
        await Assert.ThrowsAsync<DeviceRepoException>(() => client.DownloadAppAsync(file with { Sha256 = new string('0', 64) }, _folder.Path));
        await Assert.ThrowsAsync<DeviceRepoException>(() => client.DownloadAppAsync(file with { Name = "../x" }, _folder.Path));
        Assert.Empty(Directory.EnumerateFiles(_folder.Path, "*.part"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a-token-that-has-expired")]
    public async Task A_public_repository_needs_no_token(string token)
    {
        _public = true;
        _releases[Own] = [("server", Some(10)), ("windows-setup", Some(300_000))];
        Start(more: ("UPDATE_TOKEN", token));
        using var boss = await Browser("boss");
        var now = await Until(boss, u => u.GetProperty("apps").GetInt32() == 1);
        Assert.True(now.GetProperty("looks").GetBoolean());
        Assert.Equal(JsonValueKind.Null, now.GetProperty("problem").ValueKind);
    }

    /// <summary>Containers of earlier versions can have an old address in their settings, and the Update button keeps those.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("PaddyArd/GSDRepo")]
    [InlineData("paddyard/gsdrepo")]
    [InlineData("PaddyArd/OpenFieldHub")]
    public async Task A_former_address_leads_to_the_repository_of_today(string setting)
    {
        _releases["8.1.0"] = [("server", Some(10))];
        _gitHub.MapGet("/repos/TheLooneyLab/OpenFieldHub/releases/latest", (HttpContext http) => Release(http, "8.1.0"));
        using var releases = new DeviceRepo.Server.Releases(Settings(setting), ReleaseKey.None);
        Assert.Equal("8.1.0", (await releases.GetAsync(null, default))?.Manifest.Version);
    }

    [Fact]
    public async Task Nothing_is_looked_for_when_it_is_turned_off()
    {
        Start(token: false);
        using var boss = await Browser("boss");
        var now = await boss.GetFromJsonAsync<JsonElement>("/api/updates");
        Assert.False(now.GetProperty("looks").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PostAsync("/api/updates/check", null)).StatusCode);
        Assert.Empty((await boss.GetFromJsonAsync<AppList>("/api/apps"))!.Files);
    }

    [Fact]
    public async Task An_app_that_is_too_old_is_told_so_and_keeps_its_work()
    {
        Start(false, ("MINIMUM_APP_PROTOCOL", $"{SyncClient.Protocol + 1}"));
        using var app = new Repository(_folder["app"], false);
        app.Import([Samples.GsdFile()], new());
        using var client = await Client("ann");
        Assert.Equal(Own, (await Assert.ThrowsAsync<AppTooOldException>(() => client.SyncAsync(app))).ServerVersion);
        Assert.NotEqual(0, app.CountUnsent());

        // An app from before this check sends no number, and shows the text of the error.
        using var old = await Browser("ann");
        var refused = await old.GetAsync("/api/sync/changes?cursor=0");
        Assert.Equal(HttpStatusCode.UpgradeRequired, refused.StatusCode);
        Assert.Contains("choose Get the app", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UpgradeRequired, (await old.PostAsJsonAsync("/api/sync/missing", Array.Empty<string>())).StatusCode);
    }

    [Fact]
    public async Task Apps_from_before_this_check_still_sync()
    {
        Start(false);
        using var old = await Browser("ann");
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/sync/changes?cursor=0")).StatusCode);
    }

    private async Task<SyncClient> Client(string user)
    {
        using var signIn = new SyncClient("http://localhost/", null, _server!.Server.CreateHandler());
        return new SyncClient("http://localhost/", (await signIn.SignInAsync(user, Password, "test")).Token, _server.Server.CreateHandler());
    }
}
