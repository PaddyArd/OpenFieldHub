using System.IO.Compression;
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
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>What visitors, users and administrators may do, and the recycle bin.</summary>
public sealed class AccessTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private WebApplicationFactory<Program> _server;

    public AccessTests()
    {
        _server = Start();
        foreach (var name in new[] { "ann", "bob" }) _server.Services.GetRequiredService<Accounts>().Add(name, Password, false);
    }

    public void Dispose() { _server.Dispose(); _folder.Dispose(); }

    private void Restart(string? mode) { _server.Dispose(); _server = Start(mode); }

    private WebApplicationFactory<Program> Start(string? mode = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        if (mode is not null) b.UseSetting("SERVER_MODE", mode);
        // More than the table asks for.
        b.UseSetting("VISITOR_REQUESTS", "100000"); b.UseSetting("VISITOR_DOWNLOADS", "100000");
        b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password);
    });

    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private static Viewer As(string name) => new(name, name == "boss");
    private static readonly byte[] Pdf = Samples.Bytes("%PDF-1.4 made up");

    private HttpClient Visitor()
    {
        var http = _server.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        return http;
    }

    private async Task<HttpClient> Browser(string user)
    {
        var http = Visitor();
        (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    private static async Task<PushResponse> Push(HttpClient http, SyncBatch batch) => (await (await http.PostAsJsonAsync("/api/sync/push", batch)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PushResponse>())!;

    // ---------------------------------------------------------------- every address

    /// <summary>
    /// Who may use each address, first in a workspace and then in a catalogue: a for anyone, v for visitors, u for users, s for administrators,
    /// - for nobody. A new address has to be added here.
    /// </summary>
    private const string Routes = """
        aa GET /api/info
        aa POST /api/auth/login
        aa POST /api/auth/logout
        aa GET /api/auth/options
        aa GET /api/auth/with/{id}
        aa GET /api/auth/with/{id}/return
        aa POST /api/auth/forgot
        aa POST /api/auth/join
        aa POST /api/auth/reset
        aa POST /api/auth/signup
        a- POST /api/auth/token
        vv GET /api/attachments/{id}
        vv GET /api/attachments/{id}/file
        vv GET /api/attachments/{id}/text
        vv GET /api/blobs/{sha}
        vv GET /api/compare
        vv GET /api/devices
        vv GET /api/devices/{id}
        vv GET /api/facets
        vv GET /api/revisions/{id}/file
        vv GET /api/revisions/{id}/text
        vv POST /api/export
        vv POST /api/export/basket
        vv POST /api/export/supporting
        vv POST /api/revisions/{id}/export
        uv * /api/{**rest}
        us DELETE /api/attachments/{id}
        u- DELETE /api/deletion-requests/{id}
        us DELETE /api/devices/{id}
        uu DELETE /api/me/computers/{id}
        u- DELETE /api/projects/{id}
        us DELETE /api/revisions/{id}
        u- GET /api/apps
        u- GET /api/apps/{name}
        u- GET /api/deletion-requests
        u- GET /api/link
        uu GET /api/me/computers
        u- GET /api/me/settings
        u- GET /api/projects
        u- GET /api/projects/{id}
        u- GET /api/projects/{id}/items/{item}/file
        u- GET /api/projects/{id}/supporting
        u- GET /api/projects/{id}/versions
        u- GET /api/projects/{id}/versions/{version}
        us GET /api/recycled
        u- GET /api/sync/changes
        us PATCH /api/devices/{id}
        u- PATCH /api/me/settings
        u- PATCH /api/projects/{id}
        us POST /api/devices/{id}/documents
        us POST /api/devices/{id}/documents/link
        us POST /api/devices/{id}/pictures
        us POST /api/devices/{id}/pictures/link
        us POST /api/devices/{id}/restore
        us POST /api/import
        u- POST /api/link/build
        u- POST /api/link/templates
        uu POST /api/me/password
        us POST /api/notes/preview
        u- POST /api/projects
        u- POST /api/projects/from-plc
        u- POST /api/projects/from-plc/read
        u- POST /api/projects/import
        u- POST /api/projects/{id}/add
        u- POST /api/projects/{id}/copy
        u- POST /api/projects/{id}/deletion-request
        u- POST /api/projects/{id}/export
        u- POST /api/projects/{id}/files
        u- POST /api/projects/{id}/items/{item}/choose
        u- POST /api/projects/{id}/items/{item}/firmware
        u- POST /api/projects/{id}/items/{item}/note
        u- POST /api/projects/{id}/remove
        u- POST /api/projects/{id}/update
        u- POST /api/projects/{id}/versions
        u- POST /api/projects/{id}/versions/{version}/export
        u- POST /api/projects/{id}/versions/{version}/restore
        us POST /api/recycled/{id}/restore
        us POST /api/revisions/{id}/compatibility
        us POST /api/revisions/{id}/edit
        us POST /api/revisions/{id}/resolve
        us POST /api/revisions/{id}/restore
        u- POST /api/sync/missing
        u- POST /api/sync/push
        us POST /api/trust
        u- PUT /api/blobs/{sha}
        u- GET /api/catalogues
        u- GET /api/catalogues/{id}/devices
        u- POST /api/catalogues/{id}/devices/{device}/copy
        s- POST /api/catalogues
        s- DELETE /api/catalogues/{id}
        -u DELETE /api/submissions/{id}
        -u GET /api/submissions
        -u POST /api/submissions
        -u PUT /api/revisions/{id}/rating
        -s GET /api/submissions/{id}/file
        -s POST /api/submissions/{id}/approve
        -s POST /api/submissions/{id}/decline
        s- DELETE /api/projects/{id}/versions/{version}
        ss DELETE /api/signers/{fingerprint}
        ss DELETE /api/users/{name}
        ss GET /api/audit
        ss GET /api/audit/{number}/files
        ss GET /api/https
        ss GET /api/https/certificate
        ss GET /api/settings
        ss GET /api/signers
        ss GET /api/snapshots
        ss GET /api/updates
        ss GET /api/users
        ss GET /api/sign-ups
        ss POST /api/sign-ups/{id}/approve
        ss POST /api/sign-ups/{id}/decline
        ss PATCH /api/settings
        ss PATCH /api/users/{name}
        s- POST /api/deletion-requests/{id}/decide
        ss POST /api/https/certificate
        ss POST /api/https/self-signed
        ss POST /api/signers/{fingerprint}
        ss POST /api/updates/check
        ss POST /api/updates/start
        ss POST /api/users
        ss PUT /api/https/http
        """;

    private static readonly List<(char Level, char InCatalogue, string Method, string Path)> Table = [.. Routes.Split('\n', StringSplitOptions.TrimEntries).Select(l => l.Split(' ')).Select(p => (p[0][0], p[0][1], p[1], p[2]))];

    [Fact]
    public void Every_address_is_in_the_table()
    {
        _ = Library;
        var there = _server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith("/api"))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => $"{m} /{e.RoutePattern.RawText!.Trim('/')}"));
        Assert.Equal(Table.Select(r => $"{r.Method} {r.Path}").Order(StringComparer.Ordinal), there.Order(StringComparer.Ordinal));
    }

    [Theory, InlineData(false, ServerModes.Workspace), InlineData(true, ServerModes.Workspace), InlineData(true, ServerModes.Catalogue), InlineData(false, ServerModes.PrivateCatalogue)]
    public async Task Each_level_gets_exactly_what_the_table_says(bool visitorsAllowed, string mode)
    {
        var catalogue = mode != ServerModes.Workspace;
        // What a workspace allowed must not open a private catalogue.
        Library.AllowsVisitors = visitorsAllowed || catalogue;
        if (catalogue) Restart(mode);
        var (visitor, ann) = (Visitor(), await Browser("ann"));
        // Anyone's sign-in would end with this one, so it is not called as ann.
        const string signOut = "/api/auth/logout";
        foreach (var (inWorkspace, inCatalogue, method, pattern) in Table)
        {
            var level = catalogue ? inCatalogue : inWorkspace;
            var path = pattern.Replace("{**rest}", "nothing/here").Replace("{id}", "x").Replace("{item}", "x").Replace("{version}", "x").Replace("{name}", "x").Replace("{sha}", new string('0', 64)).Replace("{fingerprint}", "x").Replace("{number}", "1").Replace("{device}", "x");
            // Written in other ways, an address must not mean something else.
            foreach (var spelling in new[] { path, path.ToUpperInvariant(), path + "/", path.Replace("/api/", "/%61pi/") })
            {
                async Task<HttpStatusCode> Ask(HttpClient http)
                {
                    using var request = new HttpRequestMessage(new HttpMethod(method == "*" ? "GET" : method), spelling);
                    if (method is not ("GET" or "*" or "DELETE")) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                    using var answer = await http.SendAsync(request);
                    return answer.StatusCode;
                }
                var what = $"{method} {spelling}";
                var status = await Ask(visitor);
                if (level == '-') Assert.True(status == HttpStatusCode.Forbidden, $"{what} {status}");
                else if (level == 'a') Assert.True(status is not HttpStatusCode.Forbidden, what);
                else if (level == 'v' && visitorsAllowed) Assert.True(status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden), $"{what} {status}");
                else Assert.True(status == HttpStatusCode.Unauthorized, $"{what} {status}");

                if (path == signOut) continue;
                status = await Ask(ann);
                if (level is 's' or '-') Assert.True(status == HttpStatusCode.Forbidden, $"{what} {status}");
                else if (level != 'a') Assert.True(status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden), $"{what} {status}");
            }
        }
    }

    [Fact]
    public async Task An_administrator_gets_everywhere()
    {
        var boss = await Browser("boss");
        foreach (var path in Table.Where(r => r is { Level: 's', Method: "GET" }).Select(r => r.Path.Replace("{number}", "1"))) Assert.Equal(HttpStatusCode.OK, (await boss.GetAsync(path)).StatusCode);
    }

    // ---------------------------------------------------------------- visitors

    [Fact]
    public async Task Visitors_are_kept_out_until_an_administrator_lets_them_in()
    {
        Assert.False(Library.AllowsVisitors);
        var visitor = Visitor(); var ann = await Browser("ann"); var boss = await Browser("boss");
        async Task<bool> Told() => (await visitor.GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("visitors").GetBoolean();
        Assert.False(await Told());
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.PatchAsJsonAsync("/api/settings", new { visitors = true })).StatusCode);
        (await boss.PatchAsJsonAsync("/api/settings", new { visitors = true })).EnsureSuccessStatusCode();
        Assert.True(await Told());
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/devices")).StatusCode);
        // An app whose sign-in has ended is told so.
        using var app = new HttpRequestMessage(HttpMethod.Get, "/api/devices"); app.Headers.Authorization = new("Bearer", new string('a', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(app)).StatusCode);
        (await boss.PatchAsJsonAsync("/api/settings", new { visitors = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Visitors_see_files_but_no_people_notes_or_projects()
    {
        const string person = "Ann-Example", secret = "Zanzibar";
        Library.AllowsVisitors = true;
        var added = Library.Import([Samples.GsdFile()], new() { Author = person, Notes = secret })[0];
        var id = added.DeviceId!;
        Library.UpdateDevice(id, new() { Notes = secret }, person);
        var picture = Library.AddPicture(id, "a.png", Samples.Png, "Front", person); var manual = Library.AddDocument(id, "manual.pdf", Pdf, "User manual", person);
        var edit = Library.SaveText(added.RevisionId!, Library.GetText(Library.GetRevision(added.RevisionId!)).Text + "; x\n", secret, person);
        var project = Library.CreateProject(new() { Name = "Shared", Access = Core.Storage.Access.Edit }, As("ann")).Id;
        var inProject = Library.AddFileToProject(project, "plan.txt", "plan"u8.ToArray(), null, As("ann")).Sha256;
        var visitor = Visitor();

        var said = new StringBuilder();
        foreach (var path in new[] { "/api/devices", "/api/facets", "/api/devices/" + id, $"/api/revisions/{edit.Id}/text", $"/api/compare?left={added.RevisionId}&right={edit.Id}", "/api/attachments/" + manual.Id })
        {
            var answer = await visitor.GetAsync(path);
            Assert.True(answer.IsSuccessStatusCode, path);
            said.Append(await answer.Content.ReadAsStringAsync());
        }
        var export = await visitor.PostAsJsonAsync("/api/export", new { deviceIds = new[] { id }, allRevisions = true });
        using (var zip = new ZipArchive(await export.Content.ReadAsStreamAsync()))
        {
            Assert.Contains(zip.Entries, e => e.Name == "manual.pdf");
            using var list = new StreamReader(zip.GetEntry("contents.csv")!.Open()); said.Append(list.ReadToEnd());
        }
        Assert.Contains("User manual", said.ToString());
        Assert.DoesNotContain(person, said.ToString()); Assert.DoesNotContain(secret, said.ToString());

        // The search must not give away what is in the notes, but still find everything else.
        async Task<int> Found(HttpClient http, string text) => (await http.GetFromJsonAsync<JsonElement>("/api/devices?text=" + text)).GetProperty("total").GetInt32();
        Assert.Equal((1, 0), (await Found(await Browser("ann"), secret), await Found(visitor, secret)));
        foreach (var text in new[] { "pump", "EXWO0ABC", "Example", "0x0ABC", "manual", "gsd" }) Assert.Equal((text, await Found(await Browser("ann"), text)), (text, await Found(visitor, text)));

        foreach (var sha in new[] { picture.Sha256, manual.Sha256, edit.Sha256 }) Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/blobs/" + sha)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync("/api/blobs/" + inProject)).StatusCode);

        // Notes that were too long to be joined are a document, but still notes.
        var now = Library.GetDevice(id).Device;
        var text2 = secret + new string('x', DeviceNotes.MaxBytes);
        await Push(await Browser("ann"), new SyncBatch { Devices = [now with { Notes = text2, UpdatedAt = DateTimeOffset.UtcNow }] });
        var notes = Assert.Single(Library.GetDevice(id).Documents, d => d.FileName == "notes-ann.md");
        Assert.Equal(secret, Library.GetDevice(id).Device.Notes);
        Assert.DoesNotContain("notes-ann", await visitor.GetStringAsync("/api/devices/" + id));
        Assert.Equal((1, 0), (await Found(await Browser("ann"), "notes-ann"), await Found(visitor, "notes-ann")));
        foreach (var path in new[] { "/api/attachments/" + notes.Id, $"/api/attachments/{notes.Id}/file", $"/api/attachments/{notes.Id}/text", "/api/blobs/" + notes.Sha256 })
        {
            Assert.True((await visitor.GetAsync(path)).StatusCode == HttpStatusCode.NotFound, path);
            Assert.True((await (await Browser("ann")).GetAsync(path)).IsSuccessStatusCode, path);
        }
        foreach (var (path, body) in new (string, object)[] { ("/api/export", new { deviceIds = new[] { id } }), ($"/api/revisions/{edit.Id}/export", new { attachmentIds = new[] { notes.Id, manual.Id } }) })
        {
            using var zip = new ZipArchive(await (await visitor.PostAsJsonAsync(path, body)).Content.ReadAsStreamAsync());
            Assert.Contains(zip.Entries, e => e.Name == "manual.pdf"); Assert.DoesNotContain(zip.Entries, e => e.Name == "notes-ann.md");
        }
        Assert.Equal(1, (await (await visitor.PostAsJsonAsync("/api/export/supporting", new { deviceIds = new[] { id } })).Content.ReadFromJsonAsync<Supporting>())!.Documents);
        // It can be deleted and restored like any other.
        Library.DeleteAttachment(notes.Id, "ann");
        Assert.Contains(Library.GetRecycled(As("ann")), i => i.Id == notes.Id);
        Library.RestoreDeleted(notes.Id, As("ann"));

        // A deleted device is not there for them in any way.
        Library.SetDeviceDeleted(id, true, "boss");
        foreach (var path in new[] { "/api/devices/" + id, $"/api/revisions/{edit.Id}/file", $"/api/revisions/{edit.Id}/text", $"/api/compare?left={added.RevisionId}&right={edit.Id}", $"/api/attachments/{manual.Id}/file", "/api/attachments/" + manual.Id, "/api/blobs/" + edit.Sha256, "/api/blobs/" + manual.Sha256 })
            Assert.True((await visitor.GetAsync(path)).StatusCode == HttpStatusCode.NotFound, path);
        Assert.Equal(0, (await visitor.GetFromJsonAsync<JsonElement>("/api/devices?deleted=true")).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.PostAsJsonAsync("/api/export", new { deviceIds = new[] { id } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/export", new { query = new { deletedOnly = true } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.PostAsJsonAsync($"/api/revisions/{edit.Id}/export", new { })).StatusCode);
    }

    // ---------------------------------------------------------------- what is added

    private static MultipartFormDataContent Files(params (string Name, byte[] Data)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, data) in files) form.Add(new ByteArrayContent(data), "files", name);
        return form;
    }
    private static (string, byte[]) Device(int n) => ($"EXW{n:X5}.gsd", Samples.GsdFile(ident: $"0x{n:X4}", model: "Pump " + n).Data);
    private List<(string? User, string Action, string? Name, int Files)> Trail() => [.. Library.GetAudit(null, 100).Select(e => (e.User, e.Action, e.Name, e.Files))];

    [Fact]
    public async Task Files_that_are_added_together_have_one_entry()
    {
        var ann = await Browser("ann"); var boss = await Browser("boss");
        async Task Add(HttpClient http, HttpContent form, string? batch = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/import") { Content = form };
            if (batch is not null) request.Headers.Add(Repository.BatchHeader, batch);
            (await http.SendAsync(request)).EnsureSuccessStatusCode();
        }
        await Add(ann, Files(Device(1)));
        Assert.Equal(("ann", "added", "EXW00001.gsd (Example Works Pump 1)", 1), Assert.Single(Trail()));
        await Add(ann, Files(Device(1), ("manual.pdf", Pdf))); // nothing new for the library but a manual
        Assert.Single(Trail());

        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
            foreach (var (name, data) in Enumerable.Range(1, 30).Select(Device)) { using var stream = archive.CreateEntry(name).Open(); stream.Write(data); }
        await Add(ann, Files(("all.zip", zip.ToArray()), Device(31)));
        Assert.Equal((2, ("ann", "added", "30 device files", 30)), (Trail().Count, Trail()[0]));
        var entry = Library.GetAudit(null, 1)[0];
        var files = await boss.GetFromJsonAsync<List<AddedFile>>($"/api/audit/{entry.Number}/files");
        Assert.Equal(Enumerable.Range(2, 30).Select(n => Device(n).Item1), files!.Select(f => f.Name).Order());
        Assert.Equal("Web browser", entry.Via);

        // A large folder arrives in parts. Someone else who uses the same name for a batch has nothing to do with it.
        foreach (var n in new[] { 40, 41, 42 }) await Add(ann, Files(Device(n)), "part");
        await Add(boss, Files(Device(43)), "part");
        Assert.Equal([("boss", "added", "EXW0002B.gsd (Example Works Pump 43)", 1), ("ann", "added", "3 device files", 3)], Trail()[..2]);

        // A changed text is a new file. Going back to the earlier one is not.
        var first = Library.GetDevice(files![0].DeviceId).Lines[0].CurrentId;
        (await ann.PostAsJsonAsync($"/api/revisions/{first}/edit", new { text = Library.GetText(Library.GetRevision(first)).Text + "; x", notes = "x" })).EnsureSuccessStatusCode();
        var one = Library.GetDevice(files[0].DeviceId).Lines[0].EndIds[0];
        Library.SaveText(one, Library.GetText(Library.GetRevision(one)).Text + "; y", "y", "ann");
        (await ann.PostAsync($"/api/revisions/{one}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal((5, "added", 1), (Trail().Count, Trail()[0].Action, Trail()[0].Files));

        // What comes back from the recycle bin by adding it again is part of the entry.
        foreach (var n in new[] { 40, 41 }) Library.SetDeviceDeleted(Library.Search(new() { Text = $"Pump {n}" }).Items.Single(d => d.Model == "Pump " + n).Id, true, "ann");
        var before = Trail().Count;
        await Add(ann, Files(Device(40), Device(41), Device(44)));
        Assert.Equal((before + 1, 3), (Trail().Count, Trail()[0].Files));
        Assert.Equal(2, Library.GetAddedFiles(Library.GetAudit(null, 1)[0].Number).Count(f => f.Restored));
    }

    [Fact]
    public async Task New_public_projects_are_logged_and_their_new_files_apart()
    {
        var ann = await Browser("ann");
        async Task<string> Make(string name, string access) => (await (await ann.PostAsJsonAsync("/api/projects", new { name, access })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Project>())!.Id;
        var secret = await Make("Mine", "private");
        Assert.Empty(Trail());
        await Make("Line 1", "view");
        Assert.Equal(("ann", "created", "Line 1", 0), Assert.Single(Trail()));
        foreach (var access in new[] { "edit", "view" }) (await ann.PatchAsJsonAsync("/api/projects/" + secret, new { access })).EnsureSuccessStatusCode();
        Assert.Equal((2, ("ann", "made public", "Mine", 0)), (Trail().Count, Trail()[0]));

        // A project from a PLC file, with a device file that the library does not have.
        var (fileName, data) = Device(7);
        (await ann.PostAsJsonAsync("/api/projects/from-plc", new ProjectFromPlc(new() { Name = "Plant", Access = "edit" }, [new(null, new(fileName, data), null)]))).EnsureSuccessStatusCode();
        Assert.Equal([("ann", "created", "Plant", 0), ("ann", "added", "EXW00007.gsd (Example Works Pump 7)", 1)], Trail()[..2]);

        // A package becomes a private project, but it brought a new file.
        using var other = new Repository(_folder["other"], false);
        var added = other.Import([new(Device(8).Item1, Device(8).Item2)], new())[0];
        var packed = other.CreateProject(new() { Name = "Packed" }, As("x")).Id; other.AddRevisionsToProject(packed, [added.RevisionId!], As("x"));
        var zip = new MemoryStream(); other.ExportProject(packed, zip, false, false, false, As("x"));
        for (var i = 0; i < 2; i++) (await ann.PostAsync("/api/projects/import", new MultipartFormDataContent { { new ByteArrayContent(zip.ToArray()), "file", "p.zip" } })).EnsureSuccessStatusCode();
        Assert.Equal((6, ("ann", "created", "Packed (private)", 0)), (Trail().Count, Trail()[0]));
    }

    [Fact]
    public async Task A_sync_has_one_entry_for_all_its_files()
    {
        using var app = new Repository(_folder["app"], false);
        using var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        using var client = new SyncClient("http://localhost/", (await signIn.SignInAsync("ann", Password, "LAPTOP-7")).Token, _server.Server.CreateHandler());
        // More than one request takes.
        var ids = app.Import(Enumerable.Range(1, 350).Select(n => new InputFile(Device(n).Item1, Device(n).Item2)), new() { Author = "someone else" }).Select(r => r.RevisionId!).ToList();
        var shared = app.CreateProject(new() { Name = "Line 1", Access = "edit" }, As("ann")).Id; app.AddRevisionsToProject(shared, ids[..2], As("ann"));
        var secret = app.CreateProject(new() { Name = "Mine" }, As("ann")).Id; app.AddRevisionsToProject(secret, ids[..2], As("ann"));
        app.CreateProject(new() { Name = "Empty" }, As("ann"));
        Assert.Empty((await client.SyncAsync(app)).Warnings);
        Assert.Equal([("ann", "added", "350 device files", 350), ("ann", "created", "Line 1", 0), ("ann", "created", "Mine (private)", 0)], Trail().OrderBy(e => e.Action).ThenBy(e => e.Name));
        Assert.All(Library.GetAudit(null, 10), e => Assert.Equal("LAPTOP-7", e.Via));

        // The next sync is another batch. An existing project that gets a new file is logged as changed, and one that gets an old file is not.
        var late = app.Import([new(Device(400).Item1, Device(400).Item2)], new())[0].RevisionId!;
        app.AddRevisionsToProject(shared, [late], As("ann")); app.AddRevisionsToProject(secret, [ids[5]], As("ann"));
        await client.SyncAsync(app);
        Assert.Equal([("ann", "added", "EXW00190.gsd (Example Works Pump 400)", 1), ("ann", "changed", "Line 1", 0)], Trail()[..2].OrderBy(e => e.Action));
        // A saved version stands for the change of the project, so that it is not there twice.
        app.AddRevisionsToProject(shared, [app.Import([new(Device(401).Item1, Device(401).Item2)], new())[0].RevisionId!], As("ann")); app.SaveVersion(shared, false, "With 401", As("ann"));
        await client.SyncAsync(app);
        Assert.Equal((7, "added", "saved"), (Trail().Count, Trail()[..2].Min(e => e.Action), Trail()[..2].Max(e => e.Action)));
        app.ChangeProject(secret, new() { Access = "view" }, As("ann")); app.SaveText(late, "#Profibus_DP\r\n; new", "x", "ann");
        await client.SyncAsync(app); await client.SyncAsync(app);
        Assert.Equal(9, Trail().Count);
        Assert.Equal([("ann", "added", 1), ("ann", "made public", 0)], Trail()[..2].OrderBy(e => e.Action).Select(e => (e.User, e.Action, e.Files)));
    }

    [Fact]
    public async Task Apps_that_do_not_name_their_sync_have_one_entry_too()
    {
        using var app = new Repository(_folder["app"], false);
        app.Import([new(Device(1).Item1, Device(1).Item2), new(Device(2).Item1, Device(2).Item2)], new());
        var ann = await Browser("ann");
        var details = app.Search(new()).Items.Select(d => app.GetDevice(d.Id)).ToList();
        var all = new SyncBatch { Devices = [.. details.Select(d => d.Device)], Revisions = [.. details.SelectMany(d => d.Lines[0].Revisions).Select(r => r with { Author = "someone else", CreatedAt = DateTimeOffset.UtcNow.AddYears(-3) })] };
        foreach (var r in all.Revisions) await ann.PutAsync("/api/blobs/" + r.Sha256, new ByteArrayContent(app.Blobs.Read(r.Sha256)));
        foreach (var r in all.Revisions) Assert.Empty((await Push(ann, new() { Devices = all.Devices, Revisions = [r] })).Rejected);
        Assert.Equal(("ann", "added", "2 device files", 2), Assert.Single(Trail()));
        // Whatever the app says, the server's own clock counts.
        Assert.True(Library.GetAudit(null, 1)[0].At > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    // ---------------------------------------------------------------- the recycle bin

    [Fact]
    public async Task Everyone_restores_what_they_deleted_and_administrators_anything()
    {
        var first = Library.Import([Samples.GsdFile()], new())[0]; var second = Library.Import([Samples.GsdFile(extra: "; two")], new())[0]; var id = first.DeviceId!;
        var picture = Library.AddPicture(id, "a.png", Samples.Png, null, "bob").Id; var manual = Library.AddDocument(id, "manual.pdf", Pdf, "User manual", "bob").Id;
        var project = Library.CreateProject(new() { Name = "Line 4" }, As("ann")).Id;
        var ann = await Browser("ann"); var bob = await Browser("bob"); var boss = await Browser("boss");
        async Task<List<string>> Bin(HttpClient http) => [.. (await http.GetFromJsonAsync<JsonElement>("/api/recycled")).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
        Task<HttpResponseMessage> Restore(HttpClient http, string what) => http.PostAsync($"/api/recycled/{what}/restore", null);

        foreach (var path in new[] { "attachments/" + picture, "attachments/" + manual, "revisions/" + second.RevisionId, "projects/" + project, "devices/" + id })
            Assert.True((await ann.DeleteAsync("/api/" + path)).IsSuccessStatusCode, path);
        Assert.Equal(["EXWO0ABC.gsd", "Line 4", "User manual", "a.png"], (await Bin(ann)).Where(n => n != Library.GetRecycled(As("boss")).Single(i => i.Kind == "device").Name));
        Assert.Empty(await Bin(bob)); Assert.Equal(5, (await Bin(boss)).Count);

        var all = new[] { id, picture, manual, second.RevisionId!, project };
        foreach (var what in all) Assert.Equal(HttpStatusCode.NotFound, (await Restore(bob, what)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PostAsync($"/api/devices/{id}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Restore(ann, picture)).StatusCode); // its device comes first
        foreach (var what in all) Assert.True((await Restore(ann, what)).IsSuccessStatusCode, what);
        var detail = Library.GetDevice(id);
        Assert.Equal((false, 2, 1, 1), (detail.Device.Deleted, detail.Lines[0].Revisions.Count, detail.Pictures.Count, detail.Documents.Count));
        Assert.Single(Library.ListProjects(As("ann"))); Assert.Empty(await Bin(boss));

        (await ann.DeleteAsync("/api/devices/" + id)).EnsureSuccessStatusCode();
        (await Restore(boss, id)).EnsureSuccessStatusCode();

        var trail = await boss.GetFromJsonAsync<List<AuditEntry>>("/api/audit");
        Assert.Equal((12, "boss", "restored", "device", "Web browser"), (trail!.Count, trail[0].User, trail[0].Action, trail[0].Kind, trail[0].Via));
        Assert.Equal(6, trail.Count(e => e is { User: "ann", Action: "deleted" }));
        Assert.Equal(trail.Skip(3).Take(2), await boss.GetFromJsonAsync<List<AuditEntry>>($"/api/audit?before={trail[2].Number}&limit=2"));
    }

    [Fact]
    public async Task What_someone_else_deleted_does_not_come_back_by_adding_it_again()
    {
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Library.AddDocument(id, "manual.pdf", Pdf, null, "boss");
        var manual = Library.GetDevice(id).Documents[0];
        var ann = await Browser("ann"); var bob = await Browser("bob");
        (await ann.DeleteAsync("/api/attachments/" + manual.Id)).EnsureSuccessStatusCode();
        MultipartFormDataContent Upload() => new() { { new ByteArrayContent(Pdf), "files", "manual.pdf" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.PostAsync($"/api/devices/{id}/documents", Upload())).StatusCode);
        var answer = await Push(bob, new() { Pictures = [manual] });
        Assert.Contains("the person who deleted it", Assert.Single(answer.Rejected).Reason); Assert.True(Assert.Single(answer.Restore.Pictures).Deleted);
        Assert.Empty(Library.GetDevice(id).Documents);
        (await ann.PostAsync($"/api/devices/{id}/documents", Upload())).EnsureSuccessStatusCode();
        Assert.Single(Library.GetDevice(id).Documents); Assert.Empty(Library.GetRecycled(As("boss")));
    }

    [Fact]
    public async Task Deletions_from_an_app_reach_the_bin_and_the_trail()
    {
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        var second = Library.Import([Samples.GsdFile(extra: "; two")], new())[0].RevisionId!;
        Library.AddDocument(id, "manual.pdf", Pdf, null, "boss");
        using var app = new Repository(_folder["app"], false);
        using var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        using var client = new SyncClient("http://localhost/", (await signIn.SignInAsync("ann", Password, "LAPTOP-7")).Token, _server.Server.CreateHandler());
        await client.SyncAsync(app);
        app.DeleteAttachment(app.GetDevice(id).Documents[0].Id, "x"); app.DeleteRevision(second, "x");
        Assert.Empty((await client.SyncAsync(app)).Warnings);
        Assert.Equal(["document", "revision"], Library.GetRecycled(As("ann")).Select(i => i.Kind).Order());
        Assert.All(Library.GetAudit(null, 10), e => Assert.Equal(("ann", "deleted", "LAPTOP-7"), (e.User, e.Action, e.Via)));
        Library.RestoreDeleted(second, As("ann"));
        await client.SyncAsync(app);
        Assert.Equal(2, app.GetDevice(id).Lines[0].Revisions.Count);
    }

    /// <summary>Otherwise connecting a private library, in which someone tidied up, would delete the same files for the whole company.</summary>
    [Fact]
    public async Task Deletions_from_before_an_app_knew_the_server_do_not_count()
    {
        using var app = new Repository(_folder["app"], false);
        var id = app.Import([Samples.GsdFile()], new())[0].DeviceId!; var second = app.Import([Samples.GsdFile(extra: "; two")], new())[0].RevisionId!;
        app.DeleteRevision(second, null); app.SetDeviceDeleted(id, true, null);
        Library.Import([Samples.GsdFile()], new()); Library.Import([Samples.GsdFile(extra: "; two")], new());
        using var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        using var client = new SyncClient("http://localhost/", (await signIn.SignInAsync("ann", Password, "test")).Token, _server.Server.CreateHandler());
        await client.SyncAsync(app);
        foreach (var repo in new[] { Library, app }) Assert.Equal((false, 2), (repo.GetDevice(id).Device.Deleted, repo.GetDevice(id).Lines[0].Revisions.Count));
        Assert.Empty(Library.GetAudit(null, 10));
    }

    [Fact]
    public async Task An_administrator_sets_how_long_deleted_files_stay()
    {
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Library.AddDocument(id, "manual.pdf", Pdf, null, "ann");
        var ann = await Browser("ann"); var boss = await Browser("boss"); var bob = await Browser("bob");
        Assert.Equal(30, (await ann.GetFromJsonAsync<JsonElement>("/api/recycled")).GetProperty("days").GetInt32());
        foreach (var days in new[] { 0, -1, 4000 }) Assert.Equal(HttpStatusCode.BadRequest, (await boss.PatchAsJsonAsync("/api/settings", new { recycleDays = days })).StatusCode);
        (await boss.PatchAsJsonAsync("/api/settings", new { recycleDays = 5 })).EnsureSuccessStatusCode();
        (await ann.DeleteAsync("/api/devices/" + id)).EnsureSuccessStatusCode();
        var now = DateTimeOffset.UtcNow;
        Library.RemoveUnusedContents(now.AddDays(4));
        Assert.Single(Library.GetRecycled(As("ann")));
        Assert.Equal(2, Library.RemoveUnusedContents(now.AddDays(6)).Files);
        Assert.Empty(Library.GetRecycled(As("boss")));
        Assert.Equal((null, "removed"), (Library.GetAudit(null, 1)[0].User, Library.GetAudit(null, 1)[0].Action));
        Assert.Equal(HttpStatusCode.NotFound, (await boss.PostAsync($"/api/recycled/{id}/restore", null)).StatusCode);
        Assert.Equal(0, Library.Search(new() { DeletedOnly = true }).Total);

        // From then on it is a file like any other, and anyone may add it. The rest of the old device stays gone.
        var form = new MultipartFormDataContent { { new ByteArrayContent(Samples.GsdFile().Data), "files", "EXWO0ABC.gsd" } };
        (await bob.PostAsync("/api/import", form)).EnsureSuccessStatusCode();
        Assert.Equal((false, 1, 0), (Library.GetDevice(id).Device.Deleted, Library.GetDevice(id).Lines[0].Revisions.Count, Library.GetDevice(id).Documents.Count));
        Library.RemoveUnusedContents(now.AddDays(20));
        Assert.NotEmpty(Library.GetContent(Library.GetRevision(Library.GetDevice(id).Lines[0].CurrentId)));
    }

    [Fact]
    public async Task A_new_person_with_an_old_name_does_not_get_the_old_bin()
    {
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Library.SetDeviceDeleted(id, true, "ann");
        var boss = await Browser("boss");
        (await boss.DeleteAsync("/api/users/ann")).EnsureSuccessStatusCode();
        (await boss.PostAsJsonAsync("/api/users", new { userName = "Ann", password = Password, isAdmin = false })).EnsureSuccessStatusCode();
        Assert.Empty(Library.GetRecycled(As("Ann"))); Assert.Single(Library.GetRecycled(As("boss")));
        Assert.Contains(Library.GetAudit(null, 10), e => e is { User: "boss", Action: "changed a user", Name: "ann was removed" });
    }

    [Fact]
    public async Task An_upgrade_keeps_accounts_and_gives_old_deletions_a_full_period()
    {
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Library.SetDeviceDeleted(id, true, "ann");
        _server.Dispose();
        // As a server of version 2.3 leaves it.
        using (var db = new SqliteConnection($"Data Source={_folder["server/library/library.db"]};Pooling=False"))
        {
            db.Open(); using var c = db.CreateCommand(); c.CommandText = "DROP TABLE recycled; DROP TABLE audit"; c.ExecuteNonQuery();
        }
        _server = Start();
        Assert.Empty(Library.GetRecycled(As("ann")));
        var item = Assert.Single(Library.GetRecycled(As("boss")));
        Assert.Null(item.DeletedBy); Assert.True(item.Until > DateTimeOffset.UtcNow.AddDays(29));
        Assert.False(Library.AllowsVisitors);
        Assert.Equal([("ann", false), ("bob", false), ("boss", true)], _server.Services.GetRequiredService<Accounts>().List().Select(a => (a.UserName, a.IsAdmin)));
        Assert.Equal(HttpStatusCode.Forbidden, (await (await Browser("ann")).GetAsync("/api/users")).StatusCode);
    }
}
