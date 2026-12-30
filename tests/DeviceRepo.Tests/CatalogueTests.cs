using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>A server that is a catalogue, and one that changes between the two modes. <see cref="AccessTests"/> tries each address.</summary>
public sealed class CatalogueTests : IDisposable
{
    private const string Password = "correct horse battery";
    private static readonly byte[] Loose = Samples.Bytes("only in a project");
    private readonly TempFolder _folder = new();
    private WebApplicationFactory<Program> _server;

    public CatalogueTests()
    {
        _server = Start(null);
        _server.Services.GetRequiredService<Accounts>().Add("ann", Password, false);
    }

    public void Dispose() { _server.Dispose(); _folder.Dispose(); }

    private WebApplicationFactory<Program> Start(string? mode) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password);
        if (mode is not null) b.UseSetting("SERVER_MODE", mode);
    });

    private void Restart(string? mode) { _server.Dispose(); _server = Start(mode); }
    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private static Viewer As(string name) => new(name, name == "boss");

    private async Task<HttpClient> Browser(string? user)
    {
        var http = _server.CreateClient();
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        if (user is not null) (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    [Fact]
    public void A_server_is_a_workspace_unless_it_is_told_otherwise()
    {
        Assert.False(Library.IsCatalogue);
        Restart("");
        Assert.False(Library.IsCatalogue);
        Assert.DoesNotContain(Library.GetAudit(null, 100), e => e.Action == "changed a setting");
        Restart("Catalogue");
        Assert.True(Library.IsCatalogue);
        Assert.Throws<DeviceRepoException>(() => ServerModes.Read("catalog"));
    }

    [Fact]
    public async Task Everyone_reads_and_only_administrators_change_anything()
    {
        Restart(ServerModes.Catalogue);
        var id = Library.Import([Samples.GsdFile()], new() { Author = "boss", Notes = "secret remark" })[0].DeviceId!;
        Library.UpdateDevice(id, new DeviceChanges { Notes = "internal note" }, "boss");
        // Someone who signed in without being an administrator sees the same as someone who did not.
        var answers = new List<string>();
        foreach (var user in new[] { null, "ann" })
        {
            var http = await Browser(user);
            var text = await http.GetStringAsync("/api/devices/" + id);
            Assert.DoesNotContain("internal note", text); Assert.DoesNotContain("secret remark", text); Assert.DoesNotContain("boss", text);
            Assert.Equal(0, (await http.GetFromJsonAsync<JsonElement>("/api/devices?text=internal")).GetProperty("total").GetInt32());
            Assert.Equal(Samples.GsdFile().Data, await http.GetByteArrayAsync($"/api/revisions/{Library.GetDevice(id).Lines[0].CurrentId}/file"));
            answers.Add(text);
            var info = await http.GetFromJsonAsync<JsonElement>("/api/info");
            Assert.Equal((ServerModes.Catalogue, true), (info.GetProperty("mode").GetString(), info.GetProperty("visitors").GetBoolean()));
            Assert.False((await http.DeleteAsync("/api/devices/" + id)).IsSuccessStatusCode);
        }
        Assert.Equal(answers[0], answers[1]);
        Assert.False(Library.GetDevice(id).Device.Deleted);

        var boss = await Browser("boss");
        Assert.Contains("internal note", await boss.GetStringAsync("/api/devices/" + id));
        (await boss.DeleteAsync("/api/devices/" + id)).EnsureSuccessStatusCode();
        (await boss.PostAsync($"/api/recycled/{id}/restore", null)).EnsureSuccessStatusCode();
        Assert.False(Library.GetDevice(id).Device.Deleted);
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PatchAsJsonAsync("/api/settings", new { publicVersions = 1 })).StatusCode);
        (await boss.PatchAsJsonAsync("/api/settings", new { recycleDays = 5 })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_private_catalogue_is_only_for_people_with_an_account_and_opens_without_changing_them()
    {
        Restart(ServerModes.PrivateCatalogue);
        var id = Library.Import([Samples.GsdFile()], new() { Author = "boss", Notes = "secret remark" })[0].DeviceId!;
        var file = $"/api/revisions/{Library.GetDevice(id).Lines[0].CurrentId}/file";
        foreach (var path in new[] { "/api/devices", "/api/devices/" + id, file, "/api/facets" }) Assert.Equal(HttpStatusCode.Unauthorized, (await (await Browser(null)).GetAsync(path)).StatusCode);
        var info = await (await Browser(null)).GetFromJsonAsync<JsonElement>("/api/info");
        Assert.Equal((ServerModes.Catalogue, false), (info.GetProperty("mode").GetString(), info.GetProperty("visitors").GetBoolean()));
        // With an account someone can look and download, but not change anything, and sees no more than a visitor would.
        var ann = await Browser("ann");
        Assert.Equal(Samples.GsdFile().Data, await ann.GetByteArrayAsync(file));
        Assert.DoesNotContain("secret remark", await ann.GetStringAsync("/api/devices/" + id));
        Assert.Equal(HttpStatusCode.OK, (await ann.GetAsync("/api/submissions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.DeleteAsync("/api/devices/" + id)).StatusCode);

        Restart(ServerModes.Catalogue);
        Assert.Equal(Samples.GsdFile().Data, await (await Browser(null)).GetByteArrayAsync(file));
        Assert.Equal(Samples.GsdFile().Data, await (await Browser("ann")).GetByteArrayAsync(file));
    }

    [Fact]
    public async Task Projects_wait_unseen_and_unharmed_until_the_server_is_a_workspace_again()
    {
        var device = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        var (kept, dropped) = (Library.CreateProject(new() { Name = "Kept" }, As("ann")).Id, Library.CreateProject(new() { Name = "Dropped" }, As("ann")).Id);
        Library.AddDevicesToProject(kept, [device], As("ann"));
        Library.AddFileToProject(kept, "loose.txt", Loose, null, As("ann"));
        for (var n = 0; n < 3; n++) { Library.AddFileToProject(kept, $"n{n}.txt", Samples.Bytes("file " + n), null, As("ann")); Library.SaveVersion(kept, false, "v" + n, As("ann")); }
        Library.PublicVersions = 1; Library.SetPrivateVersions("ann", 1);
        // Taken out of the project, but still in its versions.
        Library.RemoveFromProject(kept, [Library.GetProject(kept, As("ann")).Files.Single(f => f.Item.FileName == "loose.txt").Item.Id], As("ann"));
        Library.DeleteProject(dropped, As("ann"));
        var (project, versions) = (JsonSerializer.Serialize(Library.GetProject(kept, As("ann"))), Library.GetVersions(kept, As("ann")).Count);

        Restart(ServerModes.Catalogue);
        var boss = await Browser("boss");
        Assert.Equal(0, (await boss.GetFromJsonAsync<JsonElement>("/api/recycled")).GetProperty("items").GetArrayLength());
        // By another way in as well.
        foreach (var path in new[] { "recycled", "devices" }) Assert.Equal(HttpStatusCode.NotFound, (await boss.PostAsync($"/api/{path}/{dropped}/restore", null)).StatusCode);
        for (var day = 1; day < 400; day += 40) Library.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(day));

        Restart(ServerModes.Workspace);
        Assert.Equal(project, JsonSerializer.Serialize(Library.GetProject(kept, As("ann"))));
        Assert.Equal(versions, Library.GetVersions(kept, As("ann")).Count);
        Assert.True(Library.Blobs.Exists(Identity.Sha256(Loose)));
        Library.RestoreDeleted(dropped, As("ann"));
        Assert.Equal("Dropped", Library.GetProject(dropped, As("ann")).Project.Name);
        Assert.Equal(["The server is now a workspace", "The server is now a catalogue"], Library.GetAudit(null, 100).Where(e => e.Action == "changed a setting").Select(e => e.Name));
        Assert.False(Library.AllowsVisitors);
    }

    [Fact]
    public async Task An_app_keeps_everything_while_its_server_is_a_catalogue()
    {
        using var app = new Repository(_folder["app"], false) { OfflineMode = OfflineMode.Everything };
        app.Import([Samples.GsdFile()], new() { Author = "ann" });
        var project = app.CreateProject(new() { Name = "Line" }, new Viewer("ann", false)).Id;
        using var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        var token = (await signIn.SignInAsync("ann", Password, "test")).Token;
        async Task<SyncReport> Sync() { using var client = new SyncClient("http://localhost/", token, _server.Server.CreateHandler()); return await client.SyncAsync(app); }
        await Sync();

        Restart(ServerModes.Catalogue);
        Assert.Contains("catalogue", (await Assert.ThrowsAsync<DeviceRepoException>(Sync)).Message);
        app.CreateProject(new() { Name = "Made meanwhile" }, new Viewer("ann", false));
        var unsent = app.CountUnsent();
        Assert.Contains("catalogue", (await Assert.ThrowsAsync<DeviceRepoException>(Sync)).Message);
        Assert.Equal(unsent, app.CountUnsent());
        Assert.False(app.GetProject(project, new Viewer("ann", false)).Project.Deleted);
        using var other = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        Assert.Contains("catalogue", (await Assert.ThrowsAsync<DeviceRepoException>(() => other.SignInAsync("ann", Password, "test"))).Message);

        Restart(ServerModes.Workspace);
        await Sync();
        Assert.Equal(0, app.CountUnsent());
        Assert.Equal(["Line", "Made meanwhile"], Library.ListProjects(As("ann")).Select(p => p.Project.Name).Order());
    }
}
