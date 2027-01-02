using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>A server that anyone can try. What one visitor writes must never reach another one.</summary>
public sealed class DemoTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly TempFolder _folder = new();
    private readonly Clock _clock = new();
    private WebApplicationFactory<Program>? _server;

    public void Dispose() { _server?.Dispose(); _folder.Dispose(); }

    private WebApplicationFactory<Program> Server => _server ??= Start();
    private WebApplicationFactory<Program> Start() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("SERVER_MODE", "demo"); b.UseSetting("VISITOR_REQUESTS", "100000"); b.UseSetting("VISITOR_DOWNLOADS", "100000");
        // Settings that a demo does not follow.
        b.UseSetting("SIGN_UP", "on");
        b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock));
    });

    private Repository Shared => Server.Services.GetRequiredService<Repository>();
    private Demo Demo => Server.Services.GetRequiredService<Demo>();
    private string[] Copies => Directory.Exists(_folder["server/demo/copies"]) ? Directory.GetDirectories(_folder["server/demo/copies"]) : [];

    private HttpClient Visitor()
    {
        var http = Server.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        return http;
    }

    private static async Task<string> Notes(HttpClient http, string id) => (await http.GetFromJsonAsync<JsonElement>("/api/devices/" + id)).GetProperty("device").GetProperty("notes").GetString() ?? "";
    private string Drive => Shared.Search(new() { Text = "Drive D22" }).Items.Single().Id;
    private static async Task Write(HttpClient http, string id, string notes) => (await http.PatchAsJsonAsync("/api/devices/" + id, new { notes })).EnsureSuccessStatusCode();

    /// <summary>All that is open in a demo. Think of what a stranger can do with it before you add something.</summary>
    private const string Open = """
        DELETE /api/attachments/{id}
        DELETE /api/demo
        DELETE /api/devices/{id}
        DELETE /api/projects/{id}
        DELETE /api/revisions/{id}
        GET /api/attachments/{id}
        GET /api/attachments/{id}/file
        GET /api/attachments/{id}/text
        GET /api/blobs/{sha}
        GET /api/compare
        GET /api/deletion-requests
        GET /api/demo
        GET /api/devices
        GET /api/devices/{id}
        GET /api/facets
        GET /api/info
        GET /api/projects
        GET /api/projects/{id}
        GET /api/projects/{id}/items/{item}/file
        GET /api/projects/{id}/supporting
        GET /api/projects/{id}/versions
        GET /api/projects/{id}/versions/{version}
        GET /api/recycled
        GET /api/revisions/{id}/file
        GET /api/revisions/{id}/text
        PATCH /api/devices/{id}
        PATCH /api/projects/{id}
        POST /api/devices/{id}/restore
        POST /api/export
        POST /api/export/basket
        POST /api/export/supporting
        POST /api/notes/preview
        POST /api/projects
        POST /api/projects/{id}/add
        POST /api/projects/{id}/copy
        POST /api/projects/{id}/export
        POST /api/projects/{id}/items/{item}/choose
        POST /api/projects/{id}/items/{item}/firmware
        POST /api/projects/{id}/items/{item}/note
        POST /api/projects/{id}/remove
        POST /api/projects/{id}/update
        POST /api/projects/{id}/versions
        POST /api/projects/{id}/versions/{version}/export
        POST /api/projects/{id}/versions/{version}/restore
        POST /api/recycled/{id}/restore
        POST /api/revisions/{id}/compatibility
        POST /api/revisions/{id}/edit
        POST /api/revisions/{id}/export
        POST /api/revisions/{id}/resolve
        POST /api/revisions/{id}/restore
        POST /api/trust
        """;

    [Fact]
    public async Task Only_what_is_listed_is_open()
    {
        var http = Visitor();
        var open = new List<string>();
        foreach (var e in Server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api") && !e.RoutePattern.RawText.Contains("**")))
            foreach (var method in e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)
            {
                var path = "/" + e.RoutePattern.RawText!.Trim('/');
                using var request = new HttpRequestMessage(new(method), path.Replace("{sha}", new string('0', 64)).Replace("{number}", "1").Replace("{", "").Replace("}", ""));
                if (method is not ("GET" or "DELETE")) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var answer = await http.SendAsync(request);
                Assert.True((int)answer.StatusCode < 500, $"{method} {path} {answer.StatusCode}");
                if (answer.StatusCode != HttpStatusCode.Forbidden) open.Add($"{method} {path}");
            }
        Assert.Equal(Open.Split('\n').Select(l => l.Trim()).Order(StringComparer.Ordinal), open.Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/nothing")).StatusCode);
    }

    [Fact]
    public async Task Everyone_changes_only_their_own_copy()
    {
        var (ann, bob, id) = (Visitor(), Visitor(), Drive);
        var before = await Notes(bob, id);
        await Write(ann, id, "written by ann");
        Assert.Equal("written by ann", await Notes(ann, id));
        Assert.Equal(before, await Notes(bob, id));
        await Write(bob, id, "written by bob");
        Assert.Equal("written by ann", await Notes(ann, id));
        Assert.Equal(before, await Notes(Visitor(), id));
        Assert.Equal(before, Shared.GetDevice(id).Device.Notes ?? "");

        // An edited file is not even found by its checksum in another copy.
        var revision = Shared.GetDevice(id).Lines[0].CurrentId!;
        var text = Shared.GetText(Shared.GetRevision(revision)).Text;
        var saved = await (await ann.PostAsJsonAsync($"/api/revisions/{revision}/edit", new { text = text + "$ ann\r\n", notes = "changed" })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        var (edit, sha) = (saved.GetProperty("id").GetString(), saved.GetProperty("sha256").GetString());
        Assert.Equal(HttpStatusCode.OK, (await ann.GetAsync("/api/blobs/" + sha)).StatusCode);
        foreach (var other in new[] { bob, Visitor() })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/blobs/" + sha)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/revisions/{edit}/text")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await ann.GetAsync($"/api/compare?left={revision}&right={edit}")).StatusCode);
    }

    [Fact]
    public async Task Looking_around_leaves_nothing_behind()
    {
        var http = Visitor();
        foreach (var path in new[] { "/api/info", "/api/demo", "/api/devices", "/api/facets", "/api/projects", "/api/devices/" + Drive })
        {
            using var answer = await http.GetAsync(path);
            Assert.True(answer.IsSuccessStatusCode, path);
            Assert.False(answer.Headers.Contains("Set-Cookie"), path);
            Assert.Equal("0", answer.Headers.GetValues(DeviceRepo.Server.Demo.EndsHeader).Single());
        }
        Assert.True((await http.PostAsJsonAsync("/api/export", new { deviceIds = new[] { Drive } })).IsSuccessStatusCode);
        Assert.Equal(0, Demo.Count);
        Assert.Empty(Copies);
    }

    [Fact]
    public async Task A_copy_ends_after_its_time_and_when_someone_starts_again()
    {
        var (ann, bob, id) = (Visitor(), Visitor(), Drive);
        var before = await Notes(ann, id);
        await Write(ann, id, "ann"); await Write(bob, id, "bob");
        Assert.Equal(2, Copies.Length);
        (await ann.DeleteAsync("/api/demo")).EnsureSuccessStatusCode();
        Assert.Equal(before, await Notes(ann, id));
        Assert.Equal("bob", await Notes(bob, id));

        _clock.Now += Demo.Lasts - TimeSpan.FromMinutes(1);
        Demo.RemoveEnded();
        Assert.Single(Copies);
        Assert.Equal("bob", await Notes(bob, id));
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(before, await Notes(bob, id));
        Demo.RemoveEnded();
        _clock.Now += TimeSpan.FromMinutes(1);
        Demo.RemoveEnded();
        Assert.Equal(0, Demo.Count);
        Assert.Empty(Copies);
    }

    [Fact]
    public async Task One_visitor_cannot_fill_the_server()
    {
        var (http, id) = (Visitor(), Drive);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await http.PatchAsync("/api/devices/" + id, new StringContent(JsonSerializer.Serialize(new { notes = new string('x', DeviceRepo.Server.Demo.MostInRequest) }), Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(0, Demo.Count);
        for (var i = 0; i < DeviceRepo.Server.Demo.MostChanges; i++) (await http.PostAsync($"/api/devices/{id}/restore", null)).Dispose();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.PatchAsJsonAsync("/api/devices/" + id, new { notes = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/devices/" + id)).StatusCode);
        // Without the cookie, each change would make another copy.
        for (var i = Demo.Count; i < DeviceRepo.Server.Demo.MostCopiesPerNetwork; i++) await Write(Visitor(), id, "x");
        var late = Visitor();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await late.PatchAsJsonAsync("/api/devices/" + id, new { notes = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await late.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task A_copy_cannot_grow_without_end()
    {
        var (http, id) = (Visitor(), Drive);
        // Someone who makes many small changes never gets there.
        for (var i = 0; i < DeviceRepo.Server.Demo.MostChanges; i++) await Write(http, id, "Small " + i);
        http = Visitor();
        var (file, done, answer) = (Shared.GetDevice(id).Lines[0].CurrentId, 0, HttpStatusCode.OK);
        var text = Shared.GetText(Shared.GetRevision(file)).Text;
        for (; done < DeviceRepo.Server.Demo.MostChanges && answer == HttpStatusCode.OK; done++)
        {
            using var saved = await http.PostAsJsonAsync($"/api/revisions/{file}/edit", new { text = text + "\n$ " + done + new string('x', 58_000), notes = "Longer" });
            answer = saved.StatusCode;
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, answer);
        Assert.InRange(done, 20, DeviceRepo.Server.Demo.MostChanges - 1);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/devices/" + id)).StatusCode);
        (await http.DeleteAsync("/api/demo")).EnsureSuccessStatusCode();
        await Write(http, id, "Fresh");
    }

    [Fact]
    public async Task Without_room_everyone_can_still_look_around()
    {
        var (http, id) = (Visitor(), Drive);
        await Write(http, id, "Before");
        Shared.Blobs.KeepFree = long.MaxValue;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.PatchAsJsonAsync("/api/devices/" + id, new { notes = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Visitor().PatchAsJsonAsync("/api/devices/" + id, new { notes = "x" })).StatusCode);
        Assert.Single(Copies);
        Assert.Equal("Before", await Notes(http, id));
        Assert.Equal(HttpStatusCode.OK, (await Visitor().GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Docker_is_told_that_a_demo_is_well()
    {
        File.Delete(Ready.Mark);
        using var ready = ActivatorUtilities.CreateInstance<Ready>(Server.Services);
        await ready.StartAsync(default);
        for (var i = 0; i < 100 && !File.Exists(Ready.Mark); i++) await Task.Delay(50);
        Assert.True(File.Exists(Ready.Mark));
        await ready.StopAsync(default);
        File.Delete(Ready.Mark);
    }

    [Fact]
    public async Task Other_sites_cannot_change_anything()
    {
        using var other = Server.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PatchAsJsonAsync("/api/devices/" + Drive, new { notes = "x" })).StatusCode);
        Assert.Equal(0, Demo.Count);
    }

    [Fact]
    public void The_devices_are_read_well_and_all_say_that_they_are_not_real()
    {
        var all = Shared.Search(new() { Limit = 100 }).Items;
        Assert.Equal(["CANopen", "EDS", "GSD", "GSD", "GSDML", "IODD", "IODD"], all.Select(d => d.Format).Order(StringComparer.Ordinal));
        Assert.All(all, d => { Assert.StartsWith("DEMO ", d.Model); Assert.Equal("Demo Works (fictional)", d.Vendor); Assert.NotNull(d.PictureSha); });
        Assert.Single(all, d => d.Conflict);
        foreach (var r in all.SelectMany(d => Shared.GetDevice(d.Id).Lines).SelectMany(l => l.Revisions))
        {
            Assert.Null(r.Warning);
            Assert.Contains("NOT A REAL DEVICE", Shared.GetText(r).Text);
        }
        var project = Shared.ListProjects(new(DeviceRepo.Server.Demo.Someone.UserName, false)).Single();
        Assert.Equal((3, 3), (project.FileCount, project.NewerCount));
    }

    /// <summary>Vendor versions with community versions of their own, which is what the demo shows off.</summary>
    [Theory]
    [InlineData("R8", "V1.0:1.0 V1.0:1.1 V1.1:1.0", "V1.0 V1.1 V2.0")]
    [InlineData("D22", "1.1:1.0 2.1:1.0 2.1:2.0", "1.1 2.1")]
    public void Some_devices_have_vendor_and_community_versions(string model, string community, string vendor)
    {
        var line = Shared.GetDevice(Shared.Search(new() { Text = model }).Items.Single().Id).Lines.Single();
        string Join(IEnumerable<string> all) => string.Join(' ', all.Order(StringComparer.Ordinal));
        Assert.Equal(vendor, Join(line.Revisions.Where(r => r.CommunityVersion is null).Select(r => r.VendorRevision!)));
        Assert.Equal(community, Join(line.Revisions.Where(r => r.CommunityVersion is not null).Select(r => $"{r.SourceVersion}:{r.CommunityVersion}")));
        Assert.False(line.Conflict);
    }

    [Fact]
    public void A_demo_does_not_start_beside_a_real_library()
    {
        using (new Repository(_folder["server/library"], isServer: true)) { }
        Assert.Throws<DeviceRepoException>(() => DeviceRepo.Server.Demo.MakeLibrary(_folder["server"]));
        Assert.True(File.Exists(_folder["server/library/library.db"]));
    }
}
