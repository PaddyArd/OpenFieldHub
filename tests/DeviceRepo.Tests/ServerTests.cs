using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>Runs the real server in memory, and real app libraries against it.</summary>
public sealed class ServerTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly List<Repository> _apps = [];

    public ServerTests()
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password);
        });
        foreach (var name in new[] { "ann", "bob" }) _server.Services.GetRequiredService<DeviceRepo.Server.Accounts>().Add(name, Password, false);
    }

    public void Dispose() { _apps.ForEach(a => a.Dispose()); _server.Dispose(); _folder.Dispose(); }

    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private Repository App(string name, OfflineMode mode = OfflineMode.Everything) { var r = new Repository(_folder["app-" + name], false) { OfflineMode = mode }; _apps.Add(r); return r; }

    private async Task<SyncReport> Sync(Repository app, string user)
    {
        using var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        var token = (await signIn.SignInAsync(user, Password, "test")).Token;
        using var client = new SyncClient("http://localhost/", token, _server.Server.CreateHandler());
        return await client.SyncAsync(app);
    }

    private async Task<HttpClient> Browser(string user)
    {
        var http = _server.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    private static Viewer As(string name) => new(name, name == "boss");
    private static string Edit(Repository repo, string device, string line, string who)
    {
        var file = repo.GetDevice(device).Lines[0] is var all && all.EndIds.Count > 0 ? all.EndIds[0] : all.CurrentId;
        return repo.SaveText(file, repo.GetText(repo.GetRevision(file)).Text + line + "\n", line, who).Id;
    }

    [Fact]
    public async Task A_plc_project_is_read_and_becomes_a_project()
    {
        Library.Import([Samples.GsdFile()], new());
        using var http = await Browser("ann");
        using var form = new MultipartFormDataContent { { new ByteArrayContent(PlcSamples.Tia().Data), "file", "Line.zap21" } };
        var read = await (await http.PostAsync("/api/projects/from-plc/read", form)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(Library.ListProjects(As("ann")));
        var choices = read.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("options")[0]).ToList();
        Assert.Equal(2, choices.Count);
        var made = await (await http.PostAsJsonAsync("/api/projects/from-plc", new { project = new { name = "Line" }, choices })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Project>();
        Assert.Equal(["EXWO0ABC.gsd", "EXWO0DEF.gsd"], Library.GetProject(made!.Id, As("ann")).Files.Select(f => f.Item.FileName).Order());

        using var wrong = new MultipartFormDataContent { { new ByteArrayContent(Samples.Bytes("no project")), "file", "notes.txt" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/api/projects/from-plc/read", wrong)).StatusCode);
    }

    [Fact]
    public async Task Files_edits_and_pictures_travel_between_apps()
    {
        var (a, b) = (App("a"), App("b"));
        var id = a.Import([Samples.GsdFile(), new("PUMP_N.png", Samples.Png)], new() { Author = "ann" })[0].DeviceId!;
        var report = await Sync(a, "ann");
        Assert.Empty(report.Warnings);
        Assert.Equal(0, a.CountUnsent());
        await Sync(b, "bob");
        Assert.Equal(Samples.GsdFile().Data, b.GetContent(b.GetRevision(b.GetDevice(id).Lines[0].CurrentId)));
        Assert.True(b.Blobs.Exists(Assert.Single(b.GetDevice(id).Pictures).Sha256!));
        Edit(b, id, "; from bob", "bob");
        await Sync(b, "bob"); await Sync(a, "ann");
        var line = a.GetDevice(id).Lines[0];
        Assert.Equal((2, "bob", false), (line.Revisions.Count, line.Revisions[1].Author, line.Conflict));
        var quiet = await Sync(a, "ann");
        Assert.Equal((0, 0), (quiet.Sent, quiet.FilesSent));
    }

    [Fact]
    public async Task Two_offline_edits_both_survive_and_are_flagged_everywhere()
    {
        var (a, b) = (App("a"), App("b"));
        var id = a.Import([Samples.GsdFile()], new())[0].DeviceId!;
        await Sync(a, "ann"); await Sync(b, "bob");
        Edit(a, id, "; ann", "ann"); Edit(b, id, "; bob", "bob");
        await Sync(a, "ann"); await Sync(b, "bob"); await Sync(a, "ann");
        foreach (var repo in new[] { a, b, Library }) { Assert.True(repo.GetDevice(id).Lines[0].Conflict); Assert.Equal(3, repo.GetDevice(id).Lines[0].Revisions.Count); }
        var keep = a.GetDevice(id).Lines[0].Revisions.First(r => r.Author == "bob").Id;
        a.ResolveConflict(keep, null, "ann");
        await Sync(a, "ann"); await Sync(b, "bob");
        Assert.False(b.GetDevice(id).Lines[0].Conflict);
        var line = b.GetDevice(id).Lines[0];
        Assert.Contains("; bob", b.GetText(b.GetRevision(Assert.Single(line.EndIds))).Text);
        Assert.Equal(Samples.GsdFile().Data, b.GetContent(b.GetRevision(line.CurrentId)));
    }

    [Fact]
    public async Task Edits_made_offline_by_two_people_get_different_community_versions()
    {
        var (a, b) = (App("a"), App("b"));
        var id = a.Import([Samples.GsdFile()], new())[0].DeviceId!;
        await Sync(a, "ann"); await Sync(b, "bob");
        var original = b.GetDevice(id).Lines[0].CurrentId;
        Edit(a, id, "; ann", "ann");
        var bobs = Edit(b, id, "; bob", "bob"); Edit(b, id, "; more", "bob");
        var back = b.Restore(bobs, "bob");
        Assert.Equal(("1.0", "1.0"), (b.GetRevision(bobs).CommunityVersion, back.CommunityVersion));
        await Sync(a, "ann"); await Sync(b, "bob"); await Sync(a, "ann");
        foreach (var repo in new[] { a, b, Library })
        {
            var all = repo.GetDevice(id).Lines[0].Revisions;
            Assert.Equal(["1.0"], all.Where(r => r.Author == "ann" && r.Id != original).Select(r => r.CommunityVersion));
            // The first edit moved up, the one after it too, and what was restored went with its original.
            Assert.Equal(["1.1", "1.2", "1.1"], all.Where(r => r.Author == "bob").OrderBy(r => r.CreatedAt).Select(r => r.CommunityVersion));
        }
    }

    [Fact]
    public async Task Apps_and_servers_from_before_community_versions_lose_no_numbers()
    {
        using var older = new Repository(_folder["older"], true);
        var id = older.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Edit(older, id, "; x", "ann");
        // What an app sends that knows of no numbers. A number on a vendor's file is not taken.
        var batch = older.GetChanges(0, As("boss")).Changes;
        foreach (var r in batch.Revisions) Library.SaveUpload(older.GetContent(r), "boss");
        batch = batch with { Revisions = [.. batch.Revisions.Select(r => r with { Seq = 0, CommunityMajor = r.Origin == Origins.Vendor ? 5 : 0, CommunityMinor = 0, CommunityBase = null })] };
        Assert.Empty(Library.ApplyPush(batch, "boss", true).Rejected);
        string?[] expected = [null, "1.0"];
        Assert.Equal(expected, Library.GetDevice(id).Lines[0].Revisions.Select(r => r.CommunityVersion));
        var app = App("a");
        await Sync(app, "ann");
        Assert.Equal(expected, app.GetDevice(id).Lines[0].Revisions.Select(r => r.CommunityVersion));
        // A server that sends none leaves the app's alone.
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(Library.Folder, "library.db")};Pooling=False"))
        {
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "UPDATE meta SET value = value + 1 WHERE key = 'seq'; UPDATE revisions SET community_major = 0, community_base = NULL, seq = (SELECT CAST(value AS INTEGER) FROM meta WHERE key = 'seq')"; c.ExecuteNonQuery();
        }
        Assert.True((await Sync(app, "ann")).Received > 0);
        Assert.Equal(expected, app.GetDevice(id).Lines[0].Revisions.Select(r => r.CommunityVersion));
    }

    [Fact]
    public async Task Same_file_added_offline_in_two_places_is_one_device()
    {
        var (a, b) = (App("a"), App("b"));
        a.Import([Samples.GsdFile()], new()); b.Import([Samples.GsdFile()], new());
        await Sync(a, "ann"); await Sync(b, "bob");
        Assert.Single(Library.Search(new()).Items);
        Assert.Equal(1, Library.Search(new()).Items[0].RevisionCount);
    }

    [Fact]
    public async Task A_deletion_in_an_app_reaches_the_others_and_only_its_author_or_an_administrator_undoes_it()
    {
        var (a, b) = (App("a"), App("b"));
        var id = a.Import([Samples.GsdFile()], new())[0].DeviceId!;
        await Sync(a, "ann"); await Sync(b, "bob");
        a.SetDeviceDeleted(id, true, "somebody else"); // who it was is up to the server
        Assert.Empty((await Sync(a, "ann")).Warnings);
        await Sync(b, "bob");
        Assert.True(b.GetDevice(id).Device.Deleted);
        Assert.Equal("ann", Assert.Single(Library.GetRecycled(As("boss"))).DeletedBy);

        b.SetDeviceDeleted(id, false, "bob");
        Assert.Contains("the person who deleted it", Assert.Single((await Sync(b, "bob")).Warnings));
        Assert.True(Library.GetDevice(id).Device.Deleted); Assert.True(b.GetDevice(id).Device.Deleted);

        a.SetDeviceDeleted(id, false, "ann");
        Assert.Empty((await Sync(a, "ann")).Warnings);
        Assert.False(Library.GetDevice(id).Device.Deleted); Assert.Empty(Library.GetRecycled(As("boss")));

        a.SetDeviceDeleted(id, true, "ann"); await Sync(a, "ann");
        var c = App("c"); await Sync(c, "boss");
        c.SetDeviceDeleted(id, false, "boss"); await Sync(c, "boss"); await Sync(b, "bob");
        Assert.False(b.GetDevice(id).Device.Deleted);
    }

    [Fact]
    public async Task Large_library_syncs_in_batches()
    {
        var (a, b) = (App("a"), App("b"));
        a.Import(Enumerable.Range(0, 700).Select(i => Samples.GsdFile($"V{i:X4}.gsd", $"0x{i + 0x1000:X4}", $"Vendor {i % 9}", $"Model {i}")), new());
        Assert.Empty((await Sync(a, "ann")).Warnings);
        await Sync(b, "bob");
        Assert.Equal(700, b.Search(new()).Total);
        Assert.Equal(700, b.GetFacets().Formats.Single().Count);
    }

    [Fact]
    public async Task Project_made_offline_brings_its_files_and_respects_sharing()
    {
        var (a, b) = (App("a"), App("b"));
        var device = a.Import([Samples.GsdFile()], new())[0].DeviceId!;
        var project = a.CreateProject(new() { Name = "Line 4", Number = "P-100" }, As("ann"));
        Assert.Equal(1, a.AddDevicesToProject(project.Id, [device], As("ann")));
        a.AddFileToProject(project.Id, "link.gsd", [1, 2, 3], null, As("ann"));
        Assert.Empty((await Sync(a, "ann")).Warnings);
        await Sync(b, "bob");
        Assert.Empty(b.ListProjects(As("bob")));
        Assert.DoesNotContain("Line 4", string.Join(' ', Library.GetChanges(0, As("bob")).Changes.Projects.Select(p => p.Name)));

        a.ChangeProject(project.Id, new() { Access = Access.View }, As("ann"));
        await Sync(a, "ann"); await Sync(b, "bob");
        Assert.Equal(2, b.GetProject(project.Id, As("bob")).Files.Count);
        Assert.Equal([1, 2, 3], b.GetProjectFile(project.Id, b.GetProject(project.Id, As("bob")).Files.Last().Item.Id, As("bob")).Content);
        Assert.Throws<DeviceRepoException>(() => b.ChangeProject(project.Id, new() { Name = "x" }, As("bob")));

        // A tampered app cannot get around it either.
        b.ChangeProject(project.Id, new() { Name = "Taken over", Access = Access.Edit }, As("ann"));
        b.RemoveFromProject(project.Id, b.GetProject(project.Id, As("ann")).Files.Select(f => f.Item.Id), As("ann"));
        Assert.NotEmpty((await Sync(b, "bob")).Warnings);
        Assert.Equal(("Line 4", 2), (Library.GetProject(project.Id, As("ann")).Project.Name, Library.GetProject(project.Id, As("ann")).Files.Count));
        Assert.Equal(("Line 4", 2), (b.GetProject(project.Id, As("bob")).Project.Name, b.GetProject(project.Id, As("bob")).Files.Count));

        a.ChangeProject(project.Id, new() { Access = Access.Private }, As("ann"));
        await Sync(a, "ann"); await Sync(b, "bob");
        Assert.Empty(b.ListProjects(As("bob")));
    }

    [Fact]
    public async Task Project_changes_from_two_apps_merge_and_only_a_real_clash_asks()
    {
        var (a, b) = (App("a"), App("b"));
        var ids = a.Import([Samples.GsdFile(), Samples.Eds(), Samples.Gsdml(), Samples.Esi()], new()).Select(r => r.DeviceId!).ToList();
        var pump = a.Search(new() { Formats = ["GSD"] }).Items[0].Id;
        var others = ids.Where(i => i != pump).ToList();
        var p = a.CreateProject(new() { Name = "Shared", Access = Access.Edit }, As("ann")).Id;
        a.AddDevicesToProject(p, [pump, others[0]], As("ann"));
        await Sync(a, "ann"); await Sync(b, "bob");

        // Pinned: a newer file in the library does not change the project. An edit is not even offered.
        Edit(a, pump, "; ours", "ann");
        Assert.Equal(0, a.ListProjects(As("ann"))[0].NewerCount);
        a.Import([Samples.GsdFile(extra: "; r2")], new());
        Assert.Equal(1, a.ListProjects(As("ann"))[0].NewerCount);
        Assert.Equal(Samples.GsdFile().Data, a.GetProjectFile(p, a.GetProject(p, As("ann")).Files.First(f => f.Device!.Id == pump).Item.Id, As("ann")).Content);

        a.AddDevicesToProject(p, [others[1]], As("ann"));
        b.AddDevicesToProject(p, [others[2]], As("bob"));
        b.RemoveFromProject(p, [b.GetProject(p, As("bob")).Files.First(f => f.Device!.Id == others[0]).Item.Id], As("bob"));
        a.UpdateProjectFiles(p, null, As("ann"));
        b.Import([Samples.GsdFile(extra: "; r2 other")], new());
        b.UpdateProjectFiles(p, null, As("bob"));
        await Sync(a, "ann"); await Sync(b, "bob"); await Sync(a, "ann");

        var merged = a.GetProject(p, As("ann"));
        Assert.Equal(merged.Files.Select(f => f.Item.Id).Order(), b.GetProject(p, As("bob")).Files.Select(f => f.Item.Id).Order());
        Assert.DoesNotContain(merged.Files, f => f.Device!.Id == others[0]);
        var clash = merged.Files.Where(f => f.ChoiceGroup is not null).ToList();
        Assert.Equal(2, clash.Count);
        Assert.All(clash, f => Assert.Equal(pump, f.Device!.Id));
        Assert.Equal(4, merged.Files.Count);
        a.ChooseProjectFile(p, clash[0].Item.Id, false, As("ann"));
        await Sync(a, "ann"); await Sync(b, "bob");
        var settled = b.GetProject(p, As("bob"));
        Assert.Equal(3, settled.Files.Count);
        Assert.All(settled.Files, f => Assert.Null(f.ChoiceGroup));
    }

    [Fact]
    public void Project_package_can_be_opened_by_another_library()
    {
        var (a, b) = (App("a"), App("b"));
        var device = a.Import([Samples.GsdFile(), Samples.GsdFile("EXWO0ABC.gse", extra: "; en")], new())[0].DeviceId!;
        var p = a.CreateProject(new() { Name = "Plant", Customer = "ACME", Site = "North works", Area = "Pumping", Plc = "PLC01" }, As("ann")).Id;
        Assert.Equal(1, a.AddDevicesToProject(p, [device], As("ann")));
        a.AddFileToProject(p, "link.gsd", [9], "built", As("ann"));
        a.AddDocument(device, "manual.pdf", Pdf, "Manual", "ann");
        var zip = new MemoryStream();
        Assert.Equal(2, a.ExportProject(p, zip, false, true, true, As("ann")));
        var copy = b.ImportProject(zip.ToArray(), As("bob"));
        Assert.Equal(("Plant", "ACME", "North works", "Pumping", "PLC01", "bob"), (copy.Name, copy.Customer, copy.Site, copy.Area, copy.Plc, copy.Owner));
        Assert.Equal(a.GetProject(p, As("ann")).Files.Select(f => f.Item.Sha256).Order(), b.GetProject(copy.Id, As("bob")).Files.Select(f => f.Item.Sha256).Order());
        Assert.Equal(("manual.pdf", "Manual"), (b.GetDevice(device).Documents[0].FileName, b.GetDevice(device).Documents[0].Caption));
        Assert.Throws<DeviceRepoException>(() => b.ImportProject([1, 2, 3], As("bob")));
    }

    [Fact]
    public async Task Site_and_area_survive_apps_that_do_not_know_them_and_can_be_cleared()
    {
        var (a, b) = (App("a"), App("b"));
        var p = a.CreateProject(new() { Name = "Plant", Access = Access.Edit }, As("ann")).Id;
        await Sync(a, "ann");
        using (var http = await Browser("ann"))
            (await http.PatchAsJsonAsync("/api/projects/" + p, new { site = "North works", area = "Pumping", plc = "PLC01" })).EnsureSuccessStatusCode();
        // Unsent changes from before the app was updated: it has not heard of the details that the server has by now.
        a.ChangeProject(p, new() { Customer = "ACME" }, As("ann"));
        await Sync(a, "ann"); await Sync(b, "bob");
        foreach (var project in new[] { Library.GetProject(p, As("ann")).Project, a.GetProject(p, As("ann")).Project, b.GetProject(p, As("bob")).Project })
            Assert.Equal(("North works", "Pumping", "PLC01"), (project.Site, project.Area, project.Plc));

        // An app of version 2.4 sends its whole project, without these fields.
        using (var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler()))
        using (var old = _server.CreateClient())
        {
            old.DefaultRequestHeaders.Authorization = new("Bearer", (await signIn.SignInAsync("bob", Password, "old")).Token);
            old.DefaultRequestHeaders.Add(SyncClient.ProtocolHeader, "2");
            var node = JsonSerializer.SerializeToNode(b.GetProject(p, As("bob")).Project with { Name = "Plant 2", UpdatedAt = DateTimeOffset.UtcNow }, JsonSerializerOptions.Web)!.AsObject();
            Assert.True(node.Remove("site") && node.Remove("area") && node.Remove("plc"));
            var answer = await (await old.PostAsJsonAsync("/api/sync/push", new { projects = new[] { node } })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PushResponse>();
            Assert.Empty(answer!.Rejected);
        }
        await Sync(a, "ann");
        var kept = a.GetProject(p, As("ann")).Project;
        Assert.Equal(("Plant 2", "ACME", "North works", "Pumping", "PLC01"), (kept.Name, kept.Customer, kept.Site, kept.Area, kept.Plc));

        // Clearing a field in the app is meant, and reaches everyone.
        a.ChangeProject(p, new() { Site = "" }, As("ann"));
        await Sync(a, "ann"); await Sync(b, "bob");
        foreach (var project in new[] { Library.GetProject(p, As("ann")).Project, a.GetProject(p, As("ann")).Project, b.GetProject(p, As("bob")).Project })
            Assert.Equal((null, "Pumping"), (project.Site, project.Area));
    }

    [Fact]
    public async Task Another_user_on_the_same_computer_does_not_see_private_projects()
    {
        var a = App("a");
        var p = a.CreateProject(new() { Name = "Secret" }, As("ann"));
        a.AddFileToProject(p.Id, "x.gsd", [1], null, As("ann"));
        await Sync(a, "ann"); await Sync(a, "bob");
        Assert.Throws<NotFoundException>(() => a.GetProject(p.Id, As("ann")));
        await Sync(a, "ann");
        Assert.Single(a.GetProject(p.Id, As("ann")).Files);
    }

    [Fact]
    public async Task Api_needs_a_sign_in_and_the_page_header()
    {
        var plain = _server.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await plain.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plain.GetAsync("/api/blobs/" + new string('a', 64))).StatusCode);
        var ann = await Browser("ann");
        Assert.Equal(HttpStatusCode.OK, (await ann.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.GetAsync("/api/users")).StatusCode);
        ann.DefaultRequestHeaders.Remove("X-DeviceRepo");
        Assert.Equal(HttpStatusCode.BadRequest, (await ann.PostAsJsonAsync("/api/projects", new { name = "x" })).StatusCode);
        await Assert.ThrowsAsync<SignInRequiredException>(() => new SyncClient("http://localhost/", new string('a', 64), _server.Server.CreateHandler()).SyncAsync(App("z")));
    }

    [Theory]
    [InlineData("/api/users")]
    [InlineData("/api/Users")]
    [InlineData("/API/USERS")]
    [InlineData("/api/users/")]
    [InlineData("/api/%55sers")]
    public async Task Only_administrators_manage_users_however_the_address_is_written(string path)
    {
        var ann = await Browser("ann");
        var one = path.TrimEnd('/');
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.PostAsJsonAsync(path, new { userName = "eve", password = Password, isAdmin = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.PatchAsJsonAsync(one + "/ann", new { isAdmin = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.PatchAsJsonAsync(one + "/bob", new { password = "another long password" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.DeleteAsync(one + "/bob")).StatusCode);

        var users = await (await Browser("boss")).GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(["ann", "bob", "boss"], users.EnumerateArray().Select(u => u.GetProperty("userName").GetString()!).Order());
        Assert.Equal("boss", Assert.Single(users.EnumerateArray(), u => u.GetProperty("isAdmin").GetBoolean()).GetProperty("userName").GetString());
        await Browser("bob");
    }

    [Theory]
    [InlineData("/api/Https")]
    [InlineData("/api/Updates")]
    public async Task Other_administrator_pages_refuse_users_however_the_address_is_written(string path) =>
        Assert.Equal(HttpStatusCode.Forbidden, (await (await Browser("ann")).GetAsync(path)).StatusCode);

    [Fact]
    public async Task Wrong_passwords_are_limited_and_removed_users_are_out_at_once()
    {
        var http = _server.CreateClient();
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++) codes.Add((await http.PostAsJsonAsync("/api/auth/login", new { userName = "bob", password = "nope" })).StatusCode);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests), (codes[0], codes[^1]));

        var ann = await Browser("ann");
        var boss = await Browser("boss");
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.DeleteAsync("/api/users/boss")).StatusCode);
        (await boss.DeleteAsync("/api/users/ann")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await ann.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Web_page_calls_work_together()
    {
        var ann = await Browser("ann");
        var form = new MultipartFormDataContent { { new ByteArrayContent(Samples.GsdFile().Data), "files", "EXWO0ABC.gsd" }, { new StringContent("First"), "notes" } };
        var added = await (await ann.PostAsync("/api/import", form)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Added", added[0].GetProperty("status").GetString());
        var device = added[0].GetProperty("deviceId").GetString()!;
        var revision = added[0].GetProperty("revisionId").GetString()!;
        var text = (await ann.GetFromJsonAsync<JsonElement>($"/api/revisions/{revision}/text")).GetProperty("text").GetString()!;
        var edit = await (await ann.PostAsJsonAsync($"/api/revisions/{revision}/edit", new { text = text + "; x\n", notes = "Added x" })).Content.ReadFromJsonAsync<JsonElement>();
        var compare = await ann.GetFromJsonAsync<JsonElement>($"/api/compare?left={revision}&right={edit.GetProperty("id").GetString()}");
        Assert.Equal(1, compare.GetProperty("result").GetProperty("added").GetInt32());
        Assert.Equal(1, (await ann.GetFromJsonAsync<JsonElement>("/api/devices?vendor=Example%20Works&vendor=Nobody&text=pump")).GetProperty("total").GetInt32());
        var export = await ann.PostAsJsonAsync("/api/export", new { deviceIds = new[] { device }, allRevisions = true });
        using var zip = new ZipArchive(await export.Content.ReadAsStreamAsync());
        Assert.Equal(3, zip.Entries.Count);
        Assert.Equal(HttpStatusCode.NoContent, (await ann.DeleteAsync("/api/devices/" + device)).StatusCode);
        Assert.Equal(0, Library.Search(new()).Total);
        Assert.Equal(HttpStatusCode.NotFound, (await ann.GetAsync("/api/nothing")).StatusCode);
    }

    private static readonly byte[] Pdf = Samples.Bytes("%PDF-1.4 made up");

    [Fact]
    public async Task An_app_gets_all_details_but_only_the_files_that_were_chosen()
    {
        var a = App("a");
        var id = a.Import([Samples.GsdFile(), new("PUMP_N.png", Samples.Png)], new())[0].DeviceId!;
        var other = a.Import([Samples.Eds()], new())[0].DeviceId!;
        a.AddDocument(id, "manual.pdf", Pdf, "User manual", "ann");
        a.LinkDocument(id, "https://example.com/m", "Web page", "ann");
        await Sync(a, "ann");

        var b = App("b", OfflineMode.Chosen);
        Assert.Equal(0, (await Sync(b, "bob")).FilesReceived);
        Assert.Equal(2, b.Search(new()).Total);
        Assert.Equal(["User manual", "Web page"], b.GetDevice(id).Documents.Select(d => d.Caption!));
        Assert.Equal(id, Assert.Single(b.Search(new() { Text = "user manual" }).Items).Id);
        Assert.Throws<NotFoundException>(() => b.GetContent(b.GetRevision(b.GetDevice(id).Lines[0].CurrentId)));

        b.KeepOffline([id], new(Pictures: true, Documents: false));
        Assert.Equal(2, (await Sync(b, "bob")).FilesReceived);
        Assert.False(b.Blobs.Exists(Identity.Sha256(Pdf)));
        b.KeepOffline([id], new(true, true));
        Assert.Equal(1, (await Sync(b, "bob")).FilesReceived);
        Assert.Equal(id, Assert.Single(b.Search(new() { OfflineOnly = true }).Items).Id);

        // A new revision of a kept device follows by itself, one of another device does not.
        Edit(a, id, "; new", "ann"); Edit(a, other, "; new", "ann");
        await Sync(a, "ann");
        Assert.Equal(1, (await Sync(b, "bob")).FilesReceived);

        // Work that has not been sent stays, even when the device is no longer kept.
        var mine = Edit(b, id, "; from bob", "bob");
        var note = b.AddDocument(id, "note.txt", [65], null, "bob");
        b.ReleaseOffline([id]);
        Assert.True(b.Blobs.Exists(b.GetRevision(mine).Sha256) && b.Blobs.Exists(note.Sha256!));
        Assert.False(b.Blobs.Exists(Identity.Sha256(Pdf)));
        Assert.Empty((await Sync(b, "bob")).Warnings);
        Assert.True(b.RemoveUnneeded() > 0);
        Assert.False(b.Blobs.Exists(b.GetRevision(mine).Sha256));
        Assert.True(Library.Blobs.Exists(b.GetRevision(mine).Sha256));
        // What was added on this computer is kept here.
        Assert.Equal((0, 0L), a.CountUnneeded());
    }

    [Fact]
    public async Task A_kept_project_holds_its_files_even_if_a_device_is_released()
    {
        var a = App("a");
        var id = a.Import([Samples.GsdFile()], new())[0].DeviceId!;
        a.AddDocument(id, "manual.pdf", Pdf, null, "ann");
        var p = a.CreateProject(new() { Name = "Line", Access = Access.Edit }, As("ann")).Id;
        a.AddDevicesToProject(p, [id], As("ann"));
        await Sync(a, "ann");
        var b = App("b", OfflineMode.Chosen);
        await Sync(b, "bob");
        Assert.Equal(new Supporting(0, 0, 1, Pdf.Length), b.GetSupporting([p]));
        b.KeepOffline([p], new(false, true)); b.KeepOffline([id], new(true, true));
        await Sync(b, "bob");
        b.ReleaseOffline([id]);
        Assert.Equal(Samples.GsdFile().Data, b.GetProjectFile(p, b.GetProject(p, As("bob")).Files[0].Item.Id, As("bob")).Content);
        Assert.True(b.Blobs.Exists(Identity.Sha256(Pdf)));
        b.ReleaseOffline([p]);
        Assert.False(b.Blobs.Exists(Identity.Sha256(Pdf)));
        // The same choice for everything needs no choice for each one.
        b.OfflineMode = OfflineMode.DeviceFiles;
        Assert.Equal(1, (await Sync(b, "bob")).FilesReceived);
    }

    [Fact]
    public async Task Documents_are_shown_safely()
    {
        var ann = await Browser("ann");
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        async Task<HttpResponseMessage> View(string name, byte[] data) => await ann.GetAsync($"/api/attachments/{Library.AddDocument(id, name, data, null, null).Id}/file?view=true");
        var pdf = await View("a.pdf", Pdf);
        Assert.Equal(("application/pdf", "inline"), (pdf.Content.Headers.ContentType!.MediaType, pdf.Content.Headers.ContentDisposition!.DispositionType));
        foreach (var (name, data) in new[] { ("b.pdf", "<script>alert(1)</script>"), ("c.html", "<script>alert(1)</script>"), ("d.svg", "<svg/>") })
        {
            var other = await View(name, Samples.Bytes(data));
            Assert.Equal(("application/octet-stream", "attachment"), (other.Content.Headers.ContentType!.MediaType, other.Content.Headers.ContentDisposition!.DispositionType));
        }
        var text = await ann.GetFromJsonAsync<JsonElement>($"/api/attachments/{Library.AddDocument(id, "e.md", Samples.Bytes("# Hello"), null, null).Id}/text");
        Assert.Equal("heading", text.GetProperty("blocks")[0].GetProperty("kind").GetString());
        var zip = await ann.PostAsJsonAsync($"/api/revisions/{Library.GetDevice(id).Lines[0].CurrentId}/export", new { attachmentIds = Library.GetDevice(id).Documents.Take(1).Select(d => d.Id) });
        Assert.Equal(2, new ZipArchive(await zip.Content.ReadAsStreamAsync()).Entries.Count);
    }

    [Fact]
    public async Task Link_file_is_built_once_templates_are_added()
    {
        var ann = await Browser("ann");
        var revision = Library.Import([Samples.GsdFile()], new())[0].RevisionId!;
        MultipartFormDataContent Build() => new() { { new StringContent("Im153Pa"), "kind" }, { new StringContent(revision), "revisionId" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await ann.PostAsync("/api/link/build", Build())).StatusCode);
        var template = Samples.Bytes("; automatically generated GSD-File for IM153-2 (PA-Link)\n#Profibus_DP\nGSD_Revision = 5\n");
        (await ann.PostAsync("/api/link/templates", new MultipartFormDataContent { { new ByteArrayContent(template), "files", "pa_link_2bax1.dat" } })).EnsureSuccessStatusCode();
        var built = await (await ann.PostAsync("/api/link/build", Build())).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("== Input_0ABC", built.GetProperty("text").GetString());
        // Templates are not devices.
        Assert.Equal(1, Library.Search(new()).Total);
        Assert.Single(Library.GetFacets().Formats);
    }
}
