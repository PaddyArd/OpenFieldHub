using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>Versions of projects, how many are kept, and requests to delete a shared project.</summary>
public sealed class VersionTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly List<Repository> _apps = [];
    private static readonly Viewer Ann = new("ann", false), Bob = new("bob", false), Boss = new("boss", true);

    public VersionTests()
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => { b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); });
        foreach (var name in new[] { "ann", "bob" }) _server.Services.GetRequiredService<Accounts>().Add(name, Password, false);
    }

    public void Dispose() { _apps.ForEach(a => a.Dispose()); _server.Dispose(); _folder.Dispose(); }

    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private Repository App(string name) { var app = new Repository(_folder[name], false); _apps.Add(app); return app; }

    private async Task<SyncReport> Sync(Repository app, string user)
    {
        var accounts = _server.Services.GetRequiredService<Accounts>();
        using var client = new SyncClient("http://localhost", accounts.SignIn(accounts.Check(user, Password)!, "test", false), _server.Server.CreateHandler());
        return await client.SyncAsync(app);
    }

    private async Task<HttpClient> Browser(string user)
    {
        var http = _server.CreateClient();
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    private static string[] Numbers(Repository repo, string id, Viewer viewer) => [.. repo.GetVersions(id, viewer).Select(v => v.Number)];
    private static string Shared(Repository repo, Viewer owner, string access = Core.Storage.Access.Edit) => repo.CreateProject(new() { Name = "Line 4", Access = access }, owner).Id;
    private static void Change(Repository repo, string id, string text, Viewer viewer) => repo.AddFileToProject(id, "plan.txt", Samples.Bytes(text), null, viewer);
    private static void Save(Repository repo, string id, string text, Viewer viewer, bool major = false) { Change(repo, id, text, viewer); repo.SaveVersion(id, major, text, viewer); }

    [Fact]
    public void A_version_is_made_only_on_request_and_can_be_restored_and_exported()
    {
        var repo = App("alone");
        var device = repo.Import([Samples.GsdFile()], new())[0];
        var id = repo.CreateProject(new() { Name = "Line 4", Site = "North", Plc = "PLC_1" }, Ann).Id;
        repo.AddRevisionsToProject(id, [device.RevisionId!], Ann); Change(repo, id, "one", Ann);
        Assert.Empty(repo.GetVersions(id, Ann));
        Assert.Equal((null, false), (repo.GetProject(id, Ann).Version, repo.GetProject(id, Ann).IsSaved));

        Assert.Equal("1.0", repo.SaveVersion(id, false, "  As ordered ", Ann).Number);
        Assert.Equal(("1.0", true), (repo.GetProject(id, Ann).Version, repo.GetProject(id, Ann).IsSaved));
        Assert.Contains("1.0", Assert.Throws<DeviceRepoException>(() => repo.SaveVersion(id, false, null, Ann)).Message);
        Assert.Equal("2.0", repo.SaveVersion(id, true, null, Ann).Number); // the same contents, but a milestone

        repo.ChangeProject(id, new() { Site = "", Plc = "PLC_2" }, Ann); Change(repo, id, "two", Ann);
        repo.RemoveFromProject(id, [repo.GetProject(id, Ann).Files.Single(f => f.Device is not null).Item.Id], Ann);
        Assert.False(repo.GetProject(id, Ann).IsSaved);
        Assert.Equal("2.1", repo.SaveVersion(id, false, "Changed", Ann).Number);
        var list = repo.GetVersions(id, Ann);
        Assert.Equal(["2.1", "2.0", "1.0"], list.Select(v => v.Number));
        Assert.Equal(("As ordered", "ann", 2), (list[2].Comment, list[2].CreatedBy, list[2].FileCount));
        Assert.Equal(["Changed the project details", "Removed EXWO0ABC.gsd", "Updated plan.txt"], list[0].Changes.Order(StringComparer.Ordinal));
        Assert.Empty(list[1].Changes);

        using (var zip = new MemoryStream())
        {
            Assert.Equal(2, repo.ExportProject(id, zip, true, false, false, Ann, list[2].Id));
            var copy = App("copy").ImportProject(zip.ToArray(), Ann);
            Assert.Equal(("North", "PLC_1"), (copy.Site, copy.Plc));
        }

        Change(repo, id, "three", Ann);
        repo.RestoreVersion(id, list[2].Id, true, Ann);
        var now = repo.GetProject(id, Ann);
        Assert.Equal(("North", "PLC_1", 2, "2.2"), (now.Project.Site, now.Project.Plc, now.Files.Count, now.Version));
        Assert.Equal("one", System.Text.Encoding.Latin1.GetString(repo.GetProjectFile(id, now.Files.Single(f => f.Device is null).Item.Id, Ann).Content));
        Assert.Equal("Saved before version 1.0 was restored", repo.GetVersions(id, Ann)[0].Comment);
        Assert.Throws<DeviceRepoException>(() => repo.SaveVersion(id, true, new string('x', 1001), Ann));

        repo.DeleteVersion(id, list[0].Id, Ann); // an app without a server belongs to one person
        Assert.Equal(["2.2", "2.0", "1.0"], Numbers(repo, id, Ann));
    }

    [Fact]
    public async Task Versions_saved_offline_by_two_people_both_stay()
    {
        var (ann, bob) = (App("ann"), App("bob"));
        var id = Shared(ann, Ann); Save(ann, id, "one", Ann);
        await Sync(ann, "ann"); await Sync(bob, "bob");
        Assert.Equal(["1.0"], Numbers(bob, id, Bob));
        Assert.True(bob.GetProject(id, Bob).IsSaved);

        Save(ann, id, "from ann", Ann);
        Save(bob, id, "from bob", Bob); Save(bob, id, "bob again", Bob); Save(bob, id, "bob major", Bob, major: true);
        await Sync(ann, "ann"); var report = await Sync(bob, "bob"); await Sync(ann, "ann");
        Assert.Empty(report.Warnings); Assert.Equal((0, 0), (ann.CountUnsent(), bob.CountUnsent()));
        foreach (var repo in new[] { ann, bob, Library })
            Assert.Equal([("2.0", "bob major", "bob"), ("1.3", "bob again", "bob"), ("1.2", "from bob", "bob"), ("1.1", "from ann", "ann"), ("1.0", "one", "ann")],
                repo.GetVersions(id, Bob).Select(v => (v.Number, v.Comment!, v.CreatedBy!)));

        // Two major updates at the same time are two major versions.
        Save(ann, id, "ann major", Ann, true); Save(bob, id, "bob next major", Bob, true);
        await Sync(ann, "ann"); await Sync(bob, "bob"); await Sync(ann, "ann");
        Assert.Equal(["4.0", "3.0"], Numbers(ann, id, Ann)[..2]); Assert.Equal(Numbers(ann, id, Ann), Numbers(bob, id, Bob));
        // Someone who gets the project later has all of them, and their files on request.
        var late = App("late"); await Sync(late, "bob");
        Assert.Equal(7, Numbers(late, id, Bob).Length);
        late.KeepOffline([id], new(true, true)); await Sync(late, "bob");
        using var zip = new MemoryStream();
        Assert.Equal(1, late.ExportProject(id, zip, true, false, false, Bob, late.GetVersions(id, Bob)[^1].Id));
    }

    [Fact]
    public async Task An_app_may_not_change_delete_or_read_versions_that_are_not_its_own()
    {
        var id = Shared(Library, Ann, Core.Storage.Access.View); Save(Library, id, "one", Ann);
        var secret = Shared(Library, Ann, Core.Storage.Access.Private); Save(Library, secret, "secret", Ann); Change(Library, secret, "newer", Ann);
        var bob = App("bob"); await Sync(bob, "bob");
        Assert.Equal(["1.0"], Numbers(bob, id, Bob));
        Assert.Throws<NotFoundException>(() => bob.GetVersions(secret, Bob));
        var http = await Browser("bob"); var version = Library.GetVersions(id, Ann)[0].Id; var hidden = Library.GetVersions(secret, Ann)[0].Id;
        var sha = Library.GetVersion(secret, hidden, Ann).Files[0].Item.Sha256;
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/blobs/" + sha)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await (await Browser("ann")).GetAsync("/api/blobs/" + sha)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/projects/{secret}/versions/{hidden}")).StatusCode);
        // Not through a project that they may see either.
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/projects/{id}/versions/{hidden}")).StatusCode);

        async Task<PushResponse> Push(params ProjectVersion[] versions) => (await (await http.PostAsJsonAsync("/api/sync/push", new SyncBatch { ProjectVersions = [.. versions] })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PushResponse>())!;
        var file = new ProjectVersionFile(null, null, "a.txt", sha, 6, null);
        var mine = new ProjectVersion { Id = Identity.New(), ProjectId = id, Major = 9, Details = new() { Name = "x" }, CreatedAt = DateTimeOffset.UtcNow };
        Assert.True(Assert.Single((await Push(mine)).Restore.ProjectVersions).Deleted);
        Assert.False(Assert.Single((await Push(mine with { Id = version, Deleted = true, Seq = 1 })).Restore.ProjectVersions).Deleted);
        Assert.Equal(["1.0"], Numbers(Library, id, Ann));

        // In a project of their own, a version must not give them the file of someone else.
        var own = Shared(Library, Bob);
        Assert.Contains("did not arrive", Assert.Single((await Push(mine with { ProjectId = own, Files = [file] })).Rejected).Reason);
        Assert.Equal(4, (await Push(mine with { Major = 0 }, mine with { ProjectId = own, Files = [file with { Sha256 = "../x" }] }, mine with { ProjectId = own, Details = new() { Name = new string('x', 201) } }, mine with { ProjectId = own, Files = null! })).Rejected.Count);
        Assert.Empty(Library.GetVersions(own, Bob));
        // What a version holds never changes afterwards, whoever sends it.
        Assert.Empty((await Push(mine with { ProjectId = own })).Rejected);
        await Push(mine with { ProjectId = own, Comment = "other", Major = 12 });
        Assert.Equal(("9.0", null), (Library.GetVersions(own, Bob)[0].Number, Library.GetVersions(own, Bob)[0].Comment));
    }

    [Fact]
    public async Task Only_so_many_versions_are_kept_and_the_rest_goes_to_the_recycle_bin()
    {
        var boss = await Browser("boss"); var ann = await Browser("ann");
        Assert.Equal((10, 10, 10), (Library.PublicVersions, Library.MostPrivateVersions, Library.GetPrivateVersions("ann")));
        (await boss.PatchAsJsonAsync("/api/settings", new { publicVersions = 3, mostPrivateVersions = 5 })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await ann.PatchAsJsonAsync("/api/me/settings", new { privateVersions = 6 })).StatusCode);
        (await ann.PatchAsJsonAsync("/api/me/settings", new { privateVersions = 2 })).EnsureSuccessStatusCode();
        Assert.Equal(new OwnSettings(2, 5), await ann.GetFromJsonAsync<OwnSettings>("/api/me/settings"));
        Assert.Equal((2, 5), (Library.GetPrivateVersions("Ann"), Library.GetPrivateVersions("bob")));

        var open = Shared(Library, Ann); var closed = Shared(Library, Ann, Core.Storage.Access.Private);
        for (var i = 0; i < 5; i++) { Save(Library, open, "open " + i, Ann); Save(Library, closed, "closed " + i, Ann); }
        Assert.Equal(["1.4", "1.3", "1.2"], Numbers(Library, open, Bob)); Assert.Equal(["1.4", "1.3"], Numbers(Library, closed, Ann));

        // The owner gets one back, and then it does not count as one too many.
        Assert.Empty(Library.GetRecycled(Bob));
        var bin = Library.GetRecycled(Ann);
        Assert.Equal(5, bin.Count); Assert.All(bin, i => Assert.Equal((RecycleKinds.Version, null), (i.Kind, i.DeletedBy)));
        var first = bin.Single(i => i.Id == bin.Where(b => b.Name == "Line 4, version 1.0").Select(b => b.Id).First(b => Shas(b).Contains(Identity.Sha256(Samples.Bytes("closed 0")))));
        Assert.Throws<NotFoundException>(() => Library.RestoreDeleted(first.Id, Bob));
        Library.RestoreDeleted(first.Id, Ann); Save(Library, closed, "closed 5", Ann);
        Assert.Equal(["1.5", "1.4", "1.0"], Numbers(Library, closed, Ann));

        // A lower number takes effect with the daily cleaning, and sharing with the change.
        Library.PublicVersions = 1; Library.RemoveUnusedContents(DateTimeOffset.UtcNow);
        Assert.Equal(["1.4"], Numbers(Library, open, Ann));
        Library.ChangeProject(closed, new() { Access = Core.Storage.Access.View }, Ann);
        Assert.Equal(["1.5", "1.0"], Numbers(Library, closed, Ann));
        Assert.Throws<DeviceRepoException>(() => Library.PublicVersions = 0);

        // A new user with an old name starts without the choice and the bin of the old one.
        Library.ForgetWhoDeleted("ann"); Assert.Equal(5, Library.GetPrivateVersions("ann"));

        List<string> Shas(string version) => Sql($"SELECT sha256 FROM project_version_files WHERE version_id = '{version}'");
    }

    private List<string> Sql(string text)
    {
        using var db = new SqliteConnection($"Data Source={_folder["server/library/library.db"]};Pooling=False"); db.Open();
        using var command = db.CreateCommand(); command.CommandText = text;
        using var r = command.ExecuteReader();
        var rows = new List<string>(); while (r.Read()) rows.Add(r.GetString(0));
        return rows;
    }

    [Fact]
    public async Task Files_of_a_version_stay_as_long_as_it_does()
    {
        var start = DateTimeOffset.UtcNow;
        var id = Shared(Library, Ann); Save(Library, id, "one", Ann); Save(Library, id, "two", Ann);
        var device = Library.Import([Samples.GsdFile()], new())[0];
        Library.AddRevisionsToProject(id, [device.RevisionId!], Ann); Library.SaveVersion(id, false, null, Ann);
        Library.RemoveFromProject(id, [.. Library.GetProject(id, Ann).Files.Select(f => f.Item.Id)], Ann);
        Library.SetDeviceDeleted(device.DeviceId!, true, "ann");
        // Neither the bin nor the cleaning takes what a version needs, not even when the device is gone for good.
        for (var day = 1; day <= 91; day += 10) Library.RemoveUnusedContents(start.AddDays(day));
        var versions = Library.GetVersions(id, Ann);
        foreach (var v in versions) Assert.All(Library.GetVersion(id, v.Id, Ann).Files, f => Assert.True(Library.Blobs.Exists(f.Item.Sha256)));
        Library.RestoreVersion(id, versions[0].Id, false, Ann);
        using (var zip = new MemoryStream()) Assert.Equal(2, Library.ExportProject(id, zip, false, true, true, Ann));
        Library.RemoveFromProject(id, [.. Library.GetProject(id, Ann).Files.Select(f => f.Item.Id)], Ann);

        // An administrator deletes one: into the bin and the audit trail, back again, and for good once its time is over.
        var boss = await Browser("boss"); var ann = await Browser("ann");
        var url = $"/api/projects/{id}/versions/{versions[2].Id}";
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.DeleteAsync(url)).StatusCode);
        Assert.Throws<DeviceRepoException>(() => Library.DeleteVersion(id, versions[2].Id, Ann));
        (await boss.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await ann.GetAsync(url)).StatusCode);
        Assert.Empty(Library.GetRecycled(Ann)); // the administrator deleted it, so the owner cannot undo that
        Assert.Equal(("Line 4, version 1.0", "boss"), (Library.GetRecycled(Boss).Single(i => i.Kind == "version").Name, Library.GetRecycled(Boss).Single(i => i.Kind == "version").DeletedBy));
        (await boss.PostAsync($"/api/recycled/{versions[2].Id}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal(3, Library.GetVersions(id, Ann).Count);
        (await boss.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.Equal([("deleted", "boss"), ("restored", "boss"), ("deleted", "boss"), ("saved", "ann"), ("saved", "ann"), ("saved", "ann")], Library.GetAudit(null, 100).Where(e => e.Kind == "version").Select(e => (e.Action, e.User!)));
        var one = Identity.Sha256(Samples.Bytes("one"));
        for (var day = 1; day <= 61; day += 10) Library.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(day));
        Assert.False(Library.Blobs.Exists(one)); Assert.True(Library.Blobs.Exists(Identity.Sha256(Samples.Bytes("two"))));
        // Its number is not given to another one.
        Library.DeleteVersion(id, versions[0].Id, Boss); Change(Library, id, "four", Ann);
        Assert.Equal("1.3", Library.SaveVersion(id, false, null, Ann).Number);

        // With the project everything goes.
        Library.DeleteProject(id, Boss);
        Assert.Throws<DeviceRepoException>(() => Library.RestoreDeleted(versions[0].Id, Boss));
        for (var day = 1; day <= 61; day += 10) Library.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(day));
        Assert.False(Library.Blobs.Exists(Identity.Sha256(Samples.Bytes("two"))));
    }

    [Fact]
    public async Task The_choice_for_private_projects_travels_with_the_user()
    {
        var office = App("office");
        office.SetPrivateVersions(null, 40); office.HasUnsentSettings = true;
        Library.MostPrivateVersions = 8;
        await Sync(office, "ann");
        Assert.Equal((8, 8, false), (Library.GetPrivateVersions("ann"), office.GetPrivateVersions(null), office.HasUnsentSettings));
        Library.SetPrivateVersions("ann", 2); await Sync(office, "ann");
        Assert.Equal(2, office.GetPrivateVersions(null));
        // The app leaves it to the server which versions go, and hears of it.
        var id = Shared(office, Ann, Core.Storage.Access.Private);
        for (var i = 0; i < 4; i++) Save(office, id, "v" + i, Ann);
        Assert.Equal(4, Numbers(office, id, Ann).Length);
        await Sync(office, "ann");
        Assert.Equal(["1.3", "1.2"], Numbers(office, id, Ann));

        var alone = App("alone"); alone.SetPrivateVersions(null, 3); id = Shared(alone, Ann, Core.Storage.Access.Private);
        for (var i = 0; i < 5; i++) Save(alone, id, "v" + i, Ann);
        Assert.Equal(["1.4", "1.3", "1.2"], Numbers(alone, id, Ann));
    }

    [Fact]
    public async Task A_shared_project_is_deleted_on_request_by_an_administrator()
    {
        var boss = await Browser("boss"); var ann = await Browser("ann"); var bob = await Browser("bob");
        var id = Shared(Library, Ann); var secret = Shared(Library, Ann, Core.Storage.Access.Private);
        Task<HttpResponseMessage> Ask(HttpClient http, string project) => http.PostAsJsonAsync($"/api/projects/{project}/deletion-request", new { reason = "Out of date" });
        async Task<int> Waiting(HttpClient http) => (await http.GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("openRequests").GetInt32();
        async Task<List<DeletionRequest>> List(HttpClient http) => (await http.GetFromJsonAsync<List<DeletionRequest>>("/api/deletion-requests"))!;
        Task<HttpResponseMessage> Decide(HttpClient http, string request, bool delete, string? answer = null) => http.PostAsJsonAsync($"/api/deletion-requests/{request}/decide", new { delete, answer });

        Assert.Equal(HttpStatusCode.BadRequest, (await bob.DeleteAsync("/api/projects/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(bob, secret)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(ann, secret)).StatusCode); // she can delete it herself
        Assert.Equal(HttpStatusCode.BadRequest, (await ann.DeleteAsync("/api/projects/" + id)).StatusCode); // not this one, though it is hers
        (await Ask(bob, id)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(bob, id)).StatusCode);
        Assert.Equal((1, 0, 0), (await Waiting(boss), await Waiting(ann), await Waiting(bob)));
        var request = Assert.Single(await List(boss));
        Assert.Equal(("Line 4", "ann", "bob", "Out of date"), (request.Project, request.Owner, request.User, request.Reason));
        Assert.Empty(await List(ann)); Assert.Single(await List(bob));

        Assert.Equal(HttpStatusCode.Forbidden, (await Decide(bob, request.Id, true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ann.DeleteAsync("/api/deletion-requests/" + request.Id)).StatusCode);
        (await Decide(boss, request.Id, false, "Still in use")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await Decide(boss, request.Id, true)).StatusCode);
        Assert.Equal((RequestStates.Refused, "boss", "Still in use"), (await List(bob)).Select(r => (r.State, r.DecidedBy!, r.Answer!)).Single());
        (await bob.DeleteAsync("/api/deletion-requests/" + request.Id)).EnsureSuccessStatusCode();
        Assert.Empty(await List(bob)); Assert.Equal(0, await Waiting(boss));

        (await Ask(bob, id)).EnsureSuccessStatusCode();
        (await Decide(boss, (await List(boss))[0].Id, true)).EnsureSuccessStatusCode();
        Assert.Equal(RequestStates.Deleted, Assert.Single(await List(bob)).State);
        Assert.Equal(("project", "boss"), Library.GetRecycled(Boss).Select(i => (i.Kind, i.DeletedBy!)).Single());
        Assert.Equal(["deleted", "asked to delete", "refused to delete", "asked to delete"], Library.GetAudit(null, 100).Select(e => e.Action));

        // Taken back, or overtaken because an administrator deletes the project.
        Library.RestoreDeleted(id, Boss);
        (await Ask(bob, id)).EnsureSuccessStatusCode();
        (await bob.DeleteAsync("/api/deletion-requests/" + (await List(boss))[0].Id)).EnsureSuccessStatusCode();
        Assert.Empty(await List(boss));
        (await Ask(bob, id)).EnsureSuccessStatusCode();
        var app = App("boss"); await Sync(app, "boss"); app.DeleteProject(id, Boss); await Sync(app, "boss");
        Assert.Equal((0, 2), (await Waiting(boss), (await List(bob)).Count));
    }

    [Fact]
    public async Task An_owner_asks_too_once_a_project_was_shared()
    {
        var boss = await Browser("boss"); var ann = await Browser("ann");
        async Task<bool> MayDelete(HttpClient http, string project) => (await http.GetFromJsonAsync<JsonElement>("/api/projects/" + project)).GetProperty("mayDelete").GetBoolean();
        // Making it private first is no way round, on the web page or in an app.
        var id = Shared(Library, Ann, Core.Storage.Access.View);
        Assert.Equal((false, true), (await MayDelete(ann, id), await MayDelete(boss, id)));
        (await ann.PatchAsJsonAsync("/api/projects/" + id, new { access = "private" })).EnsureSuccessStatusCode();
        Assert.Contains("only an administrator", await (await ann.DeleteAsync("/api/projects/" + id)).Content.ReadAsStringAsync());
        var app = App("ann"); await Sync(app, "ann");
        Assert.False(app.GetProject(id, Ann).MayDelete);
        Assert.Throws<DeviceRepoException>(() => app.DeleteProject(id, Ann));

        // An app that does not know the rule, such as an older one, is refused and gets the project back.
        var known = app.GetProject(id, Ann).Project;
        var answer = (await (await ann.PostAsJsonAsync("/api/sync/push", new SyncBatch { Projects = [known with { Deleted = true, WasShared = false, UpdatedAt = DateTimeOffset.UtcNow }] })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PushResponse>())!;
        Assert.Contains("only an administrator", Assert.Single(answer.Rejected).Reason);
        Assert.Equal((false, true), (Assert.Single(answer.Restore.Projects).Deleted, answer.Restore.Projects[0].WasShared));
        Assert.False(Library.GetProject(id, Ann).Project.Deleted);

        // In one step, offline: shared on the web page meanwhile, so what the app deletes comes back.
        var other = Shared(Library, Ann, Core.Storage.Access.Private); await Sync(app, "ann");
        Library.ChangeProject(other, new() { Access = Core.Storage.Access.Edit }, Ann);
        Assert.True(app.GetProject(other, Ann).MayDelete); app.DeleteProject(other, Ann);
        Assert.Contains("only an administrator", Assert.Single((await Sync(app, "ann")).Warnings));
        Assert.False(app.GetProject(other, Ann).MayDelete); Assert.Equal(0, app.CountUnsent());

        // Shared and deleted before anyone could have seen it, and never shared: the owner's own business.
        var unsent = Shared(app, Ann); app.DeleteProject(unsent, Ann);
        var own = Shared(app, Ann, Core.Storage.Access.Private); await Sync(app, "ann"); app.DeleteProject(own, Ann);
        Assert.Empty((await Sync(app, "ann")).Warnings);
        Assert.Throws<NotFoundException>(() => Library.GetProject(own, Ann));

        // Asking works for the owner, also in private.
        (await ann.PostAsJsonAsync($"/api/projects/{id}/deletion-request", new { reason = "Done" })).EnsureSuccessStatusCode();
        Library.DecideDeletion(Assert.Single(Library.GetDeletionRequests(Boss)).Id, true, null, Boss);
        Assert.Throws<NotFoundException>(() => Library.GetProject(id, Ann));
    }

    [Fact]
    public void Projects_that_were_shared_before_the_update_count_too()
    {
        var folder = _folder["older"]; string id;
        using (var old = new Repository(folder, true)) id = Shared(old, Ann);
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "library.db")};Pooling=False")) { db.Open(); using var c = db.CreateCommand(); c.CommandText = "DROP TABLE shared_once"; c.ExecuteNonQuery(); }
        using var repo = new Repository(folder, true);
        repo.ChangeProject(id, new() { Access = Core.Storage.Access.Private }, Ann);
        Assert.Throws<DeviceRepoException>(() => repo.DeleteProject(id, Ann));
    }

    [Fact]
    public async Task Versions_come_back_from_an_app_after_the_server_was_restored()
    {
        var app = App("ann"); var id = Shared(app, Ann); Save(app, id, "one", Ann); await Sync(app, "ann");
        app.SetSetting("sync_run", "a run that this server does not know");
        Sql("DELETE FROM project_versions RETURNING id");
        await Sync(app, "ann");
        Assert.Equal(["1.0"], Numbers(Library, id, Ann)); Assert.Equal(0, app.CountUnsent());
    }
}
