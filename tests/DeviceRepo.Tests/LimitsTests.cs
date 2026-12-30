using System.Net;
using System.Net.Http.Json;
using System.Text;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>What keeps a catalogue usable that is open to the internet.</summary>
public sealed class LimitsTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly List<WebApplicationFactory<Program>> _servers = [];

    public void Dispose() { _servers.ForEach(s => s.Dispose()); _folder.Dispose(); }

    /// <summary>The test server has no connections, so the address of the sender comes in a header.</summary>
    private sealed class Sender : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, go) => { if (http.Request.Headers["Test-From"].ToString() is { Length: > 0 } from) http.Connection.RemoteIpAddress = IPAddress.Parse(from); await go(); });
            next(app);
        };
    }

    private WebApplicationFactory<Program> Start(string mode = ServerModes.Catalogue, params (string Key, string Value)[] settings)
    {
        _servers.ForEach(s => s.Dispose());
        var server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); b.UseSetting("SERVER_MODE", mode);
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            b.ConfigureTestServices(s => s.AddTransient<IStartupFilter, Sender>());
        });
        _servers.Add(server);
        return server;
    }

    private static HttpClient From(WebApplicationFactory<Program> server, string address, string? forwarded = null, string scheme = "https", string? proto = null)
    {
        var http = server.CreateClient(new() { BaseAddress = new Uri(scheme + "://localhost") });
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1"); http.DefaultRequestHeaders.Add("Test-From", address);
        if (forwarded is not null) http.DefaultRequestHeaders.Add("X-Forwarded-For", forwarded);
        if (proto is not null) http.DefaultRequestHeaders.Add("X-Forwarded-Proto", proto);
        return http;
    }

    private static Task<HttpResponseMessage> SignIn(HttpClient http, string password = Password) => http.PostAsJsonAsync("/api/auth/login", new { userName = "boss", password });

    private static async Task<int> AnsweredOf(int tries, HttpClient http, string path = "/api/devices")
    {
        var answered = 0;
        for (var i = 0; i < tries; i++) if ((await http.GetAsync(path)).StatusCode != HttpStatusCode.TooManyRequests) answered++;
        return answered;
    }

    [Fact]
    public async Task One_address_cannot_use_up_the_server_for_the_others()
    {
        var server = Start(settings: ("VISITOR_REQUESTS", "10"));
        Assert.InRange(await AnsweredOf(40, From(server, "203.0.113.1")), 20, 25);
        Assert.Equal(HttpStatusCode.OK, (await From(server, "203.0.113.2").GetAsync("/api/devices")).StatusCode);
        // The next address of the same IPv6 network is the same sender. One of IPv4 can look like IPv6.
        Assert.InRange(await AnsweredOf(40, From(server, "2001:db8:1:1::1")), 20, 25);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await From(server, "2001:db8:1:1:ffff::2").GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await From(server, "2001:db8:1:2::1").GetAsync("/api/devices")).StatusCode);
        Assert.Equal(("203.0.113.9", "203.0.113.9"), (Limits.Network(IPAddress.Parse("::ffff:203.0.113.9")), Limits.Network(IPAddress.Parse("203.0.113.9"))));
        // Administrators have no limit, and neither has a workspace.
        var boss = From(server, "203.0.113.3");
        (await SignIn(boss)).EnsureSuccessStatusCode();
        Assert.Equal(40, await AnsweredOf(40, boss));
        Assert.Equal(40, await AnsweredOf(40, From(Start(ServerModes.Workspace, ("VISITOR_REQUESTS", "10")), "203.0.113.1"), "/api/info"));
    }

    [Fact]
    public async Task Only_a_trusted_proxy_says_who_is_behind_it()
    {
        var server = Start(settings: [("VISITOR_REQUESTS", "10"), ("TRUSTED_PROXY", "10.0.0.5, 172.18.0.0/16")]);
        // Someone who invents senders is still one sender.
        var answered = 0;
        for (var i = 0; i < 40; i++) if ((await From(server, "203.0.113.1", "198.51.100." + i).GetAsync("/api/devices")).IsSuccessStatusCode) answered++;
        Assert.InRange(answered, 20, 25);
        // Also through the proxy, which adds the real one at the end.
        answered = 0;
        for (var i = 0; i < 40; i++) if ((await From(server, "::ffff:172.18.0.9", $"198.51.100.{i}, 203.0.113.7").GetAsync("/api/devices")).IsSuccessStatusCode) answered++;
        Assert.InRange(answered, 20, 25);
        Assert.True((await From(server, "10.0.0.5", "203.0.113.8").GetAsync("/api/devices")).IsSuccessStatusCode);

        // Through two of them, such as Cloudflare in front of Caddy. The first proxy only says how the second one was called.
        foreach (var proto in new[] { "https", "https, https" })
        {
            var chain = Start(settings: [("VISITOR_REQUESTS", "10"), ("TRUSTED_PROXY", "10.0.0.5, 173.245.48.0/20")]);
            answered = 0;
            for (var i = 0; i < 40; i++) if ((await From(chain, "10.0.0.5", $"198.51.100.{i}, 203.0.113.7, 173.245.48.{i}", "http", proto).GetAsync("/api/devices")).IsSuccessStatusCode) answered++;
            Assert.InRange(answered, 20, 25);
            Assert.Equal(HttpStatusCode.OK, (await SignIn(From(chain, "10.0.0.5", "203.0.113.8, 173.245.48.1", "http", proto))).StatusCode);
        }

        Assert.Null(Limits.Proxies(" "));
        Assert.Throws<DeviceRepoException>(() => Limits.Proxies("proxy.example"));
    }

    [Fact]
    public async Task Nobody_signs_in_to_a_catalogue_over_an_open_connection()
    {
        var server = Start(settings: ("TRUSTED_PROXY", "10.0.0.5"));
        Assert.Equal(HttpStatusCode.BadRequest, (await SignIn(From(server, "203.0.113.1", scheme: "http"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SignIn(From(server, "203.0.113.1", scheme: "http", proto: "https"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SignIn(From(server, "10.0.0.5", "203.0.113.1", "http", "http"))).StatusCode);
        var proxied = await SignIn(From(server, "10.0.0.5", "203.0.113.1", "http", "https"));
        Assert.Equal(HttpStatusCode.OK, proxied.StatusCode);
        Assert.Contains("secure", proxied.Headers.GetValues("Set-Cookie").Single());
        Assert.Equal(HttpStatusCode.OK, (await SignIn(From(server, "203.0.113.1"))).StatusCode);
        // A workspace in a company may still be without HTTPS.
        Assert.Equal(HttpStatusCode.OK, (await SignIn(From(Start(ServerModes.Workspace), "203.0.113.1", scheme: "http"))).StatusCode);
    }

    [Fact]
    public async Task Wrong_passwords_count_for_a_whole_network_and_only_a_few_are_checked_at_once()
    {
        var server = Start();
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(From(server, "2001:db8:1:1::" + i), "wrong password")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(From(server, "2001:db8:1:1::ff"), "wrong password")).StatusCode);

        var known = From(server, "203.0.113.200");
        (await SignIn(known)).EnsureSuccessStatusCode();
        var limits = server.Services.GetRequiredService<Limits>();
        var turns = Enumerable.Range(0, 4).Select(_ => limits.BeginPassword(false)).ToList();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SignIn(From(server, "203.0.113.201"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(known)).StatusCode);
        turns.ForEach(t => t!.Dispose());
        Assert.Equal(HttpStatusCode.OK, (await SignIn(From(server, "203.0.113.201"))).StatusCode);
    }

    [Fact]
    public async Task Work_for_one_visitor_has_a_size()
    {
        var server = Start(settings: [("VISITOR_EXPORT_DEVICES", "2"), ("VISITOR_EXPORT_MB", "9"), ("VISITOR_DOWNLOADS", "50")]);
        var library = server.Services.GetRequiredService<Repository>();
        var ids = Enumerable.Range(1, 3).Select(i => library.Import([Samples.GsdFile($"EXWO000{i}.gsd", $"0x000{i}")], new())[0].DeviceId!).ToList();
        var big = library.AddDocument(ids[0], "big.txt", Encoding.ASCII.GetBytes(new string('x', 10 << 20)), null, "boss").Id;
        var visitor = From(server, "203.0.113.1");
        Task<HttpResponseMessage> Export(HttpClient http, bool documents, params string[] devices) => http.PostAsJsonAsync("/api/export", new { deviceIds = devices, documents });
        Assert.Contains("up to 2 devices", await (await Export(visitor, false, [.. ids])).Content.ReadAsStringAsync());
        Assert.Contains("up to 9 MB", await (await Export(visitor, true, ids[0])).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await Export(visitor, false, ids[0], ids[1])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.GetAsync($"/api/attachments/{big}/text")).StatusCode);
        Assert.Equal(10 << 20, (await visitor.GetByteArrayAsync($"/api/attachments/{big}/file")).Length);
        Assert.Equal("", (await visitor.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/info")).GetProperty("version").GetString());

        var boss = From(server, "203.0.113.1");
        (await SignIn(boss)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await Export(boss, true, [.. ids])).StatusCode);
        var asked = 0;
        for (var i = 0; i < 120; i++) if ((await Export(visitor, false, ids[1])).StatusCode == HttpStatusCode.TooManyRequests) asked++;
        Assert.True(asked > 10);
    }

    [Fact]
    public void Comparing_the_largest_files_that_visitors_may_compare_takes_seconds()
    {
        static byte[] File(int seed) { var r = new Random(seed); var b = new StringBuilder(); while (b.Length < Limits.MostToCompare) b.Append("Key").Append(r.Next(100000)).Append(" = ").Append(r.Next()).Append('\n'); return Encoding.ASCII.GetBytes(b.ToString()); }
        var (a, c) = (File(1), File(2));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Core.Compare.FileComparer.Compare("a.gsd", a, "b.gsd", c, true);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), clock.Elapsed.ToString());
    }
}
