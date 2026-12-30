using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceRepo.Tests;

/// <summary>What someone on the network, or an ordinary user, must not be able to do.</summary>
public sealed class SecurityTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly Lines _log = new();

    public SecurityTests()
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password);
            b.ConfigureLogging(l => l.AddProvider(_log));
        });
        foreach (var name in new[] { "ann", "bob" }) Accounts.Add(name, Password, false);
    }

    public void Dispose() { _server.Dispose(); _folder.Dispose(); }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];
        public string Text { get { lock (_lines) return string.Join('\n', _lines); } }
        public ILogger CreateLogger(string category) => this;
        public IDisposable? BeginScope<T>(T state) where T : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<T>(LogLevel level, EventId id, T state, Exception? error, Func<T, Exception?, string> text) { lock (_lines) _lines.Add(text(state, error)); }
        public void Dispose() { }
    }

    private Accounts Accounts => _server.Services.GetRequiredService<Accounts>();
    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private static Viewer As(string name) => new(name, name == "boss");

    private HttpClient Page()
    {
        var http = _server.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        return http;
    }

    private async Task<HttpClient> Browser(string user)
    {
        var http = Page();
        (await SignIn(http, user)).EnsureSuccessStatusCode();
        return http;
    }

    private static Task<HttpResponseMessage> SignIn(HttpClient http, string user, string password = Password) => http.PostAsJsonAsync("/api/auth/login", new { userName = user, password });
    private static async Task<PushResponse> Push(HttpClient http, SyncBatch batch) => (await (await http.PostAsJsonAsync("/api/sync/push", batch)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PushResponse>())!;
    private static Task<HttpResponseMessage> Put(HttpClient http, byte[] data) => http.PutAsync("/api/blobs/" + Identity.Sha256(data), new ByteArrayContent(data));
    private void Sql(string file, string sql) { using var db = new SqliteConnection("Data Source=" + _folder[file]); db.Open(); using var c = db.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }

    private static InputFile Zip(string name, params (string Name, byte[] Data)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (n, data) in files) { using var entry = zip.CreateEntry(n, CompressionLevel.Fastest).Open(); entry.Write(data); }
        return new InputFile(name, stream.ToArray());
    }

    // ---------------------------------------------------------------- signing in

    [Fact]
    public async Task A_sign_in_cannot_be_large()
    {
        foreach (var path in new[] { "/api/auth/login", "/api/auth/token", "/api/Auth/Token" })
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Page().PostAsync(path, new StringContent($$"""{"userName":"ann","password":"{{new string('x', 20_000)}}"}""", Encoding.UTF8, "application/json"))).StatusCode);
    }

    [Fact]
    public async Task Wrong_passwords_of_others_do_not_keep_out_people_who_have_signed_in_before()
    {
        await Browser("boss");
        var http = Page();
        for (var i = 0; i < 40; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(http, "name" + i, "wrong password")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(http, "one more", "wrong password")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(http, "ann")).StatusCode); // never here before
        Assert.Equal(HttpStatusCode.OK, (await SignIn(http, "boss")).StatusCode);
    }

    [Fact]
    public async Task Tries_at_the_same_moment_do_not_get_past_the_limit()
    {
        var http = Page();
        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => SignIn(http, "ann", "wrong password")));
        Assert.Equal(10, answers.Count(a => a.StatusCode == HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task The_current_password_cannot_be_guessed_from_an_open_session()
    {
        var ann = await Browser("ann");
        Task<HttpResponseMessage> Change(string current) => ann.PostAsJsonAsync("/api/me/password", new { current, @new = "another long password" });
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.BadRequest, (await Change("wrong " + i)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Change(Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(Page(), "ann")).StatusCode);
    }

    [Fact]
    public async Task A_sign_in_ends_after_a_while_even_if_it_is_used()
    {
        var ann = await Browser("ann");
        Sql("server/accounts.db", "UPDATE sessions SET created_at = '" + DateTime.UtcNow.AddDays(-29).ToString("yyyy-MM-dd HH:mm:ss.fffK") + "'");
        Assert.Equal(HttpStatusCode.OK, (await ann.GetAsync("/api/devices")).StatusCode);
        Sql("server/accounts.db", "UPDATE sessions SET created_at = '" + DateTime.UtcNow.AddDays(-31).ToString("yyyy-MM-dd HH:mm:ss.fffK") + "'");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ann.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task The_log_tells_who_signed_in_and_who_changed_users()
    {
        var boss = await Browser("boss");
        await SignIn(Page(), "ann", "wrong password"); await SignIn(Page(), "my secret password", "x");
        await boss.PostAsJsonAsync("/api/users", new { userName = "eve", password = Password, isAdmin = false });
        await boss.PatchAsJsonAsync("/api/users/eve", new { isAdmin = true }); await boss.PatchAsJsonAsync("/api/users/eve", new { password = "another long password" });
        await boss.DeleteAsync("/api/users/eve");
        foreach (var line in new[] { "boss signed in", "A sign-in as ann", "A sign-in as an unknown name", "eve was added by boss", "eve was made an administrator by boss", "eve was given a new password by boss", "eve was removed by boss" })
            Assert.Contains(line, _log.Text);
        Assert.DoesNotContain("my secret password", _log.Text); Assert.DoesNotContain("another long password", _log.Text); Assert.DoesNotContain(Password, _log.Text);
    }

    [Fact]
    public async Task A_new_account_does_not_get_the_projects_of_a_removed_one_unasked()
    {
        var id = Library.CreateProject(new() { Name = "Secret" }, As("ann")).Id;
        var boss = await Browser("boss");
        (await boss.DeleteAsync("/api/users/ann")).EnsureSuccessStatusCode();
        Task<HttpResponseMessage> Add(string name, bool? samePerson) => boss.PostAsJsonAsync("/api/users", new { userName = name, password = Password, isAdmin = false, samePerson });
        Assert.Equal(HttpStatusCode.Conflict, (await Add("Ann ", null)).StatusCode);
        Assert.False(Accounts.Exists("ann"));
        (await Add("ann", true)).EnsureSuccessStatusCode();
        Assert.Equal("Secret", Library.GetProject(id, As("ann")).Project.Name);
        (await boss.DeleteAsync("/api/users/ann")).EnsureSuccessStatusCode();
        (await Add("ann", false)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await (await Browser("ann")).GetAsync("/api/projects/" + id)).StatusCode);
        Assert.Equal("boss", Library.GetProject(id, As("boss")).Project.Owner);
    }

    // ---------------------------------------------------------------- HTTP

    [Fact]
    public async Task A_new_server_sends_browsers_to_https_and_leaves_the_apps_alone()
    {
        var http = Page();
        var answer = await http.GetAsync("/?a=b");
        Assert.Equal((HttpStatusCode.TemporaryRedirect, "https://localhost:8443/?a=b"), (answer.StatusCode, answer.Headers.Location?.AbsoluteUri));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/info")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(http, "ann")).StatusCode);
        http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https"); // a proxy that takes care of HTTPS
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/")).StatusCode);
        http.DefaultRequestHeaders.Remove("X-Forwarded-Proto");
        _server.Services.GetRequiredService<Https>().SetRedirect(false); // as on a server from before
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task An_installer_is_not_fetched_without_encryption_or_a_signature()
    {
        Assert.Equal("https://server:18443/", SyncClient.NormaliseUrl("server:18443"));
        Assert.Equal("http://server:18080/", SyncClient.NormaliseUrl("http://server:18080"));
        using var client = new SyncClient("http://files.example.com/", null, _server.Server.CreateHandler(), releaseKey: Core.Updates.ReleaseKey.None);
        Assert.Contains("not encrypted", (await Assert.ThrowsAsync<DeviceRepoException>(() => client.DownloadAppAsync(new("x.exe", "windows-setup", 1, ""), _folder.Path))).Message);
    }

    // ---------------------------------------------------------------- sync

    [Fact]
    public async Task Sync_gives_an_ordinary_user_no_more_rights_than_the_page()
    {
        var added = Library.Import([Samples.GsdFile()], new() { Author = "boss" })[0];
        Library.Import([Samples.GsdFile(extra: "; two")], new() { Author = "boss" });
        var ann = await Browser("ann"); var boss = await Browser("boss");

        var device = Library.GetDevice(added.DeviceId!).Device;
        await Push(ann, new() { Devices = [device with { Format = FormatCodes.LinkTemplate, UpdatedAt = DateTimeOffset.UtcNow }] });
        Assert.Equal(1, Library.Search(new()).Total);

        var revision = Library.GetRevision(added.RevisionId!);
        Library.DeleteRevision(revision.Id, "boss");
        var answer = await Push(ann, new() { Revisions = [revision] });
        Assert.Contains("Only an administrator, or the person who deleted it", Assert.Single(answer.Rejected).Reason);
        Assert.True(Assert.Single(answer.Restore.Revisions).Deleted);
        Assert.Throws<NotFoundException>(() => Library.GetRevision(revision.Id));

        Library.SetDeviceDeleted(device.Id, true, "boss");
        // With the server's own number, and with an old one, as an app sends that has not heard of the deletion.
        foreach (var seq in new[] { Library.GetDevice(device.Id).Device.Seq, 1 })
        {
            answer = await Push(ann, new() { Devices = [device with { Deleted = false, Seq = seq, Notes = "offline " + seq, UpdatedAt = DateTimeOffset.UtcNow }] });
            Assert.True(Assert.Single(answer.Restore.Devices).Deleted);
            Assert.True(Library.GetDevice(device.Id).Device.Deleted);
        }
        // Adding the file again is no way around it either.
        var form = new MultipartFormDataContent { { new ByteArrayContent(Samples.GsdFile().Data), "files", "EXWO0ABC.gsd" } };
        var result = (await (await ann.PostAsync("/api/import", form)).Content.ReadFromJsonAsync<JsonElement>())[0];
        Assert.Equal("Failed", result.GetProperty("status").GetString()); Assert.Contains("Only an administrator", result.GetProperty("message").GetString());
        Assert.True(Library.GetDevice(device.Id).Device.Deleted);

        await Push(boss, new() { Devices = [Library.GetDevice(device.Id).Device with { Deleted = false }], Revisions = [revision] });
        Assert.False(Library.GetDevice(device.Id).Device.Deleted); Assert.False(Library.GetRevision(revision.Id).Deleted);
    }

    [Fact]
    public async Task One_damaged_record_does_not_stop_the_others()
    {
        var ann = await Browser("ann");
        string Device(string id, string format) => $$"""{"id":{{id}},"format":{{format}},"createdAt":"2026-01-01T00:00:00Z","updatedAt":"2026-01-01T00:00:00Z"}""";
        var good = Identity.New();
        var body = $$"""
            {"devices":[null,{{Device("null", "\"GSD\"")}},{{Device("\"" + Identity.New() + "\"", "null")}},{{Device("\"" + good + "\"", "\"GSD\"")}}],
             "revisions":[null,{"id":"{{Identity.New()}}","deviceId":"{{good}}","fileName":null},{"id":"{{Identity.New()}}","deviceId":"{{good}}","fileName":"x","sha256":"x","mergedIds":null}],
             "pictures":[null,{"id":"{{Identity.New()}}","deviceId":"{{good}}","fileName":null,"url":"http://x"},{"id":null}],"projects":null,"projectItems":[null,{"id":"{{Identity.New()}}"}]}
            """;
        var answer = await ann.PostAsync("/api/sync/push", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.True((await answer.Content.ReadFromJsonAsync<PushResponse>())!.Rejected.Count >= 9);
        Assert.Equal(good, Library.GetDevice(good).Device.Id);
    }

    [Fact]
    public async Task A_link_cannot_add_lines_to_a_shortcut()
    {
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        const string url = "https://example.com/a\r\nIconFile=\\\\evil\\s\\i.ico";
        Attachment Link(string text) => new() { Id = Identity.DocumentId(id, text), DeviceId = id, Kind = AttachmentKinds.Document, FileName = "a", Caption = "Manual", Url = text };
        await Push(await Browser("ann"), new() { Pictures = [Link(url)] });
        Assert.DoesNotContain('\n', Library.GetDevice(id).Documents[0].Url!);
        // One that is in the library from before.
        Sql("server/library/library.db", "UPDATE pictures SET url = 'https://example.com/a' || char(13) || char(10) || 'IconFile=x'");
        var output = new MemoryStream(); Library.Export([id], output, new());
        using var zip = new ZipArchive(output);
        using var shortcut = new StreamReader(zip.Entries.Single(e => e.Name.EndsWith(".url")).Open());
        Assert.Equal(2, shortcut.ReadToEnd().TrimEnd().Split('\n').Length);
    }

    // ---------------------------------------------------------------- contents

    [Fact]
    public async Task Files_of_a_private_project_cannot_be_had_by_their_checksum()
    {
        var data = "secret"u8.ToArray(); var sha = Identity.Sha256(data);
        var id = Library.CreateProject(new() { Name = "Private" }, As("ann")).Id;
        Library.AddFileToProject(id, "secret.txt", data, null, As("ann"));
        var ann = await Browser("ann"); var bob = await Browser("bob");
        async Task<HttpStatusCode> Get(HttpClient http) => (await http.GetAsync("/api/blobs/" + sha)).StatusCode;
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NotFound), (await Get(ann), await Get(bob)));

        // Neither does the server say that it has it, nor can a record of one's own be hung on it.
        Assert.Equal([sha], await (await bob.PostAsJsonAsync("/api/sync/missing", new[] { sha })).Content.ReadFromJsonAsync<List<string>>());
        var own = Library.CreateProject(new() { Name = "Mine" }, As("bob")).Id;
        var item = new ProjectItem { Id = Identity.New(), ProjectId = own, FileName = "x", Sha256 = sha, AddedAt = DateTimeOffset.UtcNow };
        Assert.Contains("did not arrive", Assert.Single((await Push(bob, new() { ProjectItems = [item] })).Rejected).Reason);
        Assert.Equal(HttpStatusCode.NotFound, await Get(bob));
        // Whoever has the file may of course send it.
        (await Put(bob, data)).EnsureSuccessStatusCode();
        Assert.Empty((await Push(bob, new() { ProjectItems = [item] })).Rejected);
        Assert.Equal(HttpStatusCode.OK, await Get(bob));

        Library.DeleteProject(id, As("ann")); Library.DeleteProject(own, As("bob"));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await Get(ann), await Get(bob)));
    }

    [Fact]
    public async Task Contents_that_nothing_uses_are_removed_and_the_others_are_not()
    {
        var used = Library.Import([Samples.GsdFile()], new())[0]; var other = Library.Import([Samples.Eds()], new())[0];
        string Of(ImportResult r) => Library.GetDevice(r.DeviceId!).Lines[0].Revisions[0].Sha256;
        Library.SetDeviceDeleted(other.DeviceId!, true, "boss");
        var second = Library.Import([Samples.GsdFile(extra: "; two")], new())[0];
        var deleted = Library.GetRevision(second.RevisionId!).Sha256;
        Library.DeleteRevision(second.RevisionId!, "boss");
        var project = Library.CreateProject(new() { Name = "Old" }, As("ann")).Id;
        var gone = Library.AddFileToProject(project, "old.txt", "old"u8.ToArray(), null, As("ann")).Sha256;
        var stray = "stray"u8.ToArray();
        (await Put(await Browser("ann"), stray)).EnsureSuccessStatusCode();
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(0, Library.RemoveUnusedContents(now).Files);
        Library.DeleteProject(project, As("ann"));
        Assert.Equal(1, Library.RemoveUnusedContents(now.AddDays(2)).Files);
        Assert.False(Library.Blobs.Exists(Identity.Sha256(stray)));
        var bin = new[] { Of(other), deleted, gone };
        Assert.Equal(0, Library.RemoveUnusedContents(now.AddDays(29)).Files);
        Assert.All(bin, sha => Assert.True(Library.Blobs.Exists(sha))); // can still be put back
        Assert.Equal(3, Library.RemoveUnusedContents(now.AddDays(31)).Files);
        Assert.All(bin, sha => Assert.False(Library.Blobs.Exists(sha)));
        Assert.True(Library.Blobs.Exists(Of(used)));
    }

    [Fact]
    public async Task A_full_disk_is_not_filled_further()
    {
        Library.Blobs.KeepFree = long.MaxValue / 2;
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(await Browser("ann"), [1, 2, 3])).StatusCode);
        Assert.Contains("disk space", Assert.Single(Library.Import([Samples.GsdFile()], new())).Message);
    }

    // ---------------------------------------------------------------- uploads

    [Fact]
    public void The_limit_of_a_gigabyte_counts_for_the_whole_upload()
    {
        var big = new byte[60 << 20];
        var zip = Zip("a.zip", [.. Enumerable.Range(0, 9).Select(i => ($"{i}.pdf", big))]);
        var results = Library.Import([zip with { Name = "a.zip" }, zip with { Name = "b.zip" }], new());
        Assert.Contains("1 GB", Assert.Single(results, r => r.FileName == "b.zip").Message);
        Assert.DoesNotContain(results, r => r.FileName == "a.zip" && r.Status == ImportStatus.Failed);
    }

    [Fact]
    public void A_damaged_file_in_a_zip_leaves_the_others()
    {
        var zip = Zip("a.zip", ("EXWO0ABC.gsd", Samples.GsdFile().Data), ("manual.pdf", Encoding.ASCII.GetBytes(new string('x', 5000))));
        zip.Data[zip.Data.AsSpan().IndexOf("manual.pdf"u8) + 10] ^= 0xFF;
        var results = Library.Import([zip], new());
        Assert.Contains(results, r => r.Status == ImportStatus.Added); Assert.Contains(results, r => r.FileName == "manual.pdf" && r.Status == ImportStatus.Failed);
    }

    [Fact]
    public void A_very_long_file_name_costs_no_time()
    {
        var watch = Stopwatch.StartNew();
        var name = "GSDML-V2-a" + string.Concat(Enumerable.Repeat("-a", 15_000)) + ".xml";
        Assert.Equal(ImportStatus.Failed, Library.Import([new(name, "<a/>"u8.ToArray())], new())[0].Status);
        Assert.Equal(ImportStatus.Failed, Library.Import([Zip("a.zip", (name, "<a/>"u8.ToArray()))], new())[0].Status);
        Identity.VariantName(name); DeviceFileParser.Parse(name, "<ISO15745Profile/>"u8.ToArray());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
    }

    [Fact]
    public void A_deleted_older_file_that_is_added_again_does_not_claim_to_be_the_newest()
    {
        var first = Library.Import([Samples.GsdFile()], new())[0];
        var second = Library.Import([Samples.GsdFile(extra: "; two")], new())[0];
        Library.DeleteRevision(first.RevisionId!, "boss");
        var again = Library.Import([Samples.GsdFile()], new())[0];
        Assert.Contains("stays current", again.Message);
        Assert.Equal(second.RevisionId, Library.GetDevice(first.DeviceId!).Lines[0].CurrentId);
    }
}
