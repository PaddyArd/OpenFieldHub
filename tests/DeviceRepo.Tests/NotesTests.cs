using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>The Markdown notes of a device: their size, and what happens to them in a sync.</summary>
public sealed class NotesTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly List<Repository> _apps = [];

    public NotesTests()
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => { b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); });
        foreach (var name in new[] { "ann", "bob" }) _server.Services.GetRequiredService<DeviceRepo.Server.Accounts>().Add(name, Password, false);
    }

    public void Dispose() { _apps.ForEach(a => a.Dispose()); _server.Dispose(); _folder.Dispose(); }

    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private Repository App(string name) { var r = new Repository(_folder["app-" + name], false); _apps.Add(r); return r; }
    private static string? Notes(Repository repo, string id) => repo.GetDevice(id).Device.Notes;
    private static void Write(Repository repo, string id, string notes) => repo.UpdateDevice(id, new() { Notes = notes }, "someone");
    private static readonly string Most = new('x', DeviceNotes.MaxBytes);

    private async Task<SyncReport> Sync(Repository app, string user)
    {
        using var signIn = new SyncClient("http://localhost/", null, _server.Server.CreateHandler());
        using var client = new SyncClient("http://localhost/", (await signIn.SignInAsync(user, Password, "test")).Token, _server.Server.CreateHandler());
        return await client.SyncAsync(app);
    }

    private async Task<HttpClient> Browser(string user)
    {
        var http = _server.CreateClient();
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    /// <summary>One device that both apps and the server know, with the same notes.</summary>
    private async Task<(Repository Ann, Repository Bob, string Id)> Shared(string notes)
    {
        var (ann, bob) = (App("ann"), App("bob"));
        var id = ann.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Write(ann, id, notes);
        await Sync(ann, "ann"); await Sync(bob, "bob"); await Sync(ann, "ann");
        return (ann, bob, id);
    }

    [Fact]
    public async Task The_page_gets_blocks_and_the_server_keeps_the_limit()
    {
        var ann = await Browser("ann");
        var id = Library.Import([Samples.GsdFile()], new())[0].DeviceId!;
        Task<HttpResponseMessage> Save(string notes, string? from = null) => ann.PatchAsJsonAsync("/api/devices/" + id, new { notes, notesFrom = from });

        (await Save("# Setup\r\nfirst\r\nsecond <script>x</script> [bad](javascript:alert(1))", "")).EnsureSuccessStatusCode();
        var device = await ann.GetFromJsonAsync<JsonElement>("/api/devices/" + id);
        Assert.StartsWith("# Setup\nfirst\n", device.GetProperty("device").GetProperty("notes").GetString());
        var blocks = device.GetProperty("notes");
        Assert.Equal("heading", blocks[0].GetProperty("kind").GetString());
        var run = Assert.Single(blocks[1].GetProperty("text").EnumerateArray());
        // Line breaks stay, HTML is only text and an unsafe link is none.
        Assert.Equal("first\nsecond <script>x</script> bad", run.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("url").ValueKind);

        // Someone who started from other notes does not overwrite these.
        var late = await Save("mine", "older");
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode); Assert.Contains("Someone else", await late.Content.ReadAsStringAsync());

        (await Save(Most)).EnsureSuccessStatusCode();
        // Bytes count and not letters.
        foreach (var tooLong in new[] { Most + "x", new string('ü', DeviceNotes.MaxBytes / 2 + 1) })
        {
            var refused = await Save(tooLong);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode); Assert.Contains("64 KB at most", await refused.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.BadRequest, (await ann.PostAsJsonAsync("/api/notes/preview", new { notes = tooLong })).StatusCode);
        }
        Assert.Equal(Most, Notes(Library, id));
        Assert.Equal("quote", (await (await ann.PostAsJsonAsync("/api/notes/preview", new { notes = "> x" })).Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await _server.CreateClient().PostAsJsonAsync("/api/notes/preview", new { notes = "x" })).StatusCode);
        (await Save("")).EnsureSuccessStatusCode();
        Assert.Null(Notes(Library, id));
    }

    [Fact]
    public void Notes_from_before_the_limit_stay_until_they_are_changed()
    {
        using var app = new Repository(_folder["old"], false);
        var id = app.Import([Samples.GsdFile()], new())[0].DeviceId!;
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(_folder["old"], "library.db")))
        {
            db.Open(); using var c = db.CreateCommand(); c.CommandText = "UPDATE devices SET notes = $n"; c.Parameters.AddWithValue("$n", Most + "x"); c.ExecuteNonQuery();
        }
        app.UpdateDevice(id, new() { Vendor = "Other" }, "pat");
        Assert.Equal(Most + "x", Notes(app, id));
        Assert.Throws<DeviceRepoException>(() => Write(app, id, Most + "xy"));
    }

    [Fact]
    public async Task Offline_changes_replace_notes_that_nobody_else_touched()
    {
        var (ann, bob, id) = await Shared("Address 5\n\nOld hint");
        // Something else about the device changes on the server, so its number is a newer one.
        Library.UpdateDevice(id, new() { Category = "Drives" }, "boss");
        Write(ann, id, "Address 5"); Write(ann, id, "Address 7");
        await Sync(ann, "ann");
        Assert.Equal("Address 7", Notes(Library, id));
        await Sync(bob, "bob");
        Assert.Equal("Address 7", Notes(bob, id));

        // Clearing them travels too, and the next change starts from what the server has by then.
        Library.UpdateDevice(id, new() { Category = "Pumps" }, "boss");
        Write(bob, id, "");
        await Sync(bob, "bob");
        Assert.Null(Notes(Library, id));
    }

    [Fact]
    public async Task Notes_changed_in_two_places_are_both_kept()
    {
        var (ann, bob, id) = await Shared("Start");
        Write(ann, id, "From Ann"); Write(bob, id, "From Bob");
        await Sync(ann, "ann"); await Sync(bob, "bob"); await Sync(ann, "ann");
        Assert.Equal("From Ann\n\n---\n\nAlso written by bob while offline:\n\nFrom Bob", Notes(Library, id));
        Assert.Equal(Notes(Library, id), Notes(ann, id)); Assert.Equal(Notes(Library, id), Notes(bob, id));
    }

    [Fact]
    public async Task Notes_that_do_not_fit_together_become_a_document()
    {
        var (ann, bob, id) = await Shared("Start");
        var (one, two) = (new string('a', 40_000), new string('b', 40_000));
        Write(ann, id, one); Write(bob, id, two);
        await Sync(ann, "ann");
        var report = await Sync(bob, "bob");
        Assert.Contains("now a document", Assert.Single(report.Warnings));
        Assert.Equal(one, Notes(Library, id)); Assert.Equal(one, Notes(bob, id));
        var document = Assert.Single(bob.GetDevice(id).Documents);
        Assert.Equal(("notes-bob.md", "bob"), (document.FileName, document.CreatedBy));
        Assert.Equal(two, Encoding.UTF8.GetString(Library.Blobs.Read(document.Sha256!)));
        Assert.Empty((await Sync(bob, "bob")).Warnings);
        Assert.Equal(0, bob.CountUnsent());
    }

    [Fact]
    public async Task An_app_cannot_push_notes_over_the_limit()
    {
        var ann = await Browser("ann");
        var id = Identity.New();
        var device = new Device { Id = id, Format = "GSD", Notes = Most + "x", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var answer = (await (await ann.PostAsJsonAsync("/api/sync/push", new SyncBatch { Devices = [device] })).Content.ReadFromJsonAsync<PushResponse>())!;
        Assert.Single(answer.Rejected);
        Assert.Null(Notes(Library, id));
        Assert.Equal(DeviceNotes.MaxBytes + 1, Assert.Single(Library.GetDevice(id).Documents).Size);
    }

    [Theory]
    [InlineData("["), InlineData("*a "), InlineData("> "), InlineData("`"), InlineData("![a]("), InlineData("|a"), InlineData("- a\n"), InlineData("**_~~"), InlineData("<a "), InlineData("[a]: b\n"), InlineData("\n"), InlineData("|a|\n|-|\n")]
    public void No_notes_within_the_limit_take_long_to_read(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, DeviceNotes.MaxBytes / piece.Length));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        JsonSerializer.Serialize(DeviceNotes.Read(text));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed.TotalSeconds:0.0} s");
    }
}
