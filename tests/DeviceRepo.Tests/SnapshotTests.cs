using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Updates;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Tests;

public sealed class SnapshotTests : IDisposable
{
    private const string Password = "correct horse battery";
    private static readonly DateTimeOffset Start = new(2026, 3, 10, 2, 0, 0, TimeSpan.Zero);
    private static readonly Viewer Boss = new("boss", true);
    private readonly TempFolder _folder = new();
    private readonly List<string> _log = [];
    private Repository _repo;
    private int _restores;
    private string Data => _folder["data"];
    private string Copies => _folder["copies"];

    public SnapshotTests() { _repo = Open(); new Accounts(Path.Combine(Data, "accounts.db")).Add("boss", Password, true); }
    public void Dispose() { _repo.Dispose(); SqliteConnection.ClearAllPools(); _folder.Dispose(); }

    private Repository Open() => new(Path.Combine(Data, "library"), isServer: true);
    private Snapshots Make(string place = "", int daily = 14, int weekly = 8, int monthly = 12) => new(new SnapshotOptions(Data, Copies, place, daily, weekly, monthly), "9.9.9", _log.Add);
    private string Add(InputFile file) => _repo.Import([file], new ImportOptions { Author = "boss" })[0].DeviceId!;
    private static InputFile File(int number) => Samples.GsdFile($"D{number}.gsd", $"0x{number:X4}", model: "Model " + number);
    private int Devices => _repo.Search(new()).Total;
    private void Restore(string name, bool withAccounts = false, bool incomplete = false) => Restore(Make(), name, withAccounts, incomplete);
    private RestoreReport Restore(Snapshots snapshots, string name, bool withAccounts = false, bool incomplete = false)
    {
        _repo.Dispose(); SqliteConnection.ClearAllPools();
        try { return snapshots.Restore(name, Start.AddYears(1).AddMinutes(_restores++), withAccounts, incomplete); }
        finally { _repo = Open(); }
    }
    private string[] Contents() => [.. Directory.EnumerateFiles(Path.Combine(Copies, "files"), "*", SearchOption.AllDirectories)];

    [Fact]
    public void Files_that_wait_for_an_administrator_are_in_a_snapshot()
    {
        var sent = _repo.Submit(new(File(1).Name, File(1).Data, TrustStates.Vendor, null, null), "ann");
        var name = Make().Make(Start);
        _repo.Decline(sent.Id, null, Boss);
        Assert.False(_repo.Blobs.Exists(sent.Sha256!));
        Assert.Equal(0, Restore(Make(), name).Incomplete);
        _repo.Approve(sent.Id, null, Boss);
        Assert.Equal(1, Devices);
        // The library of an older server has no such table.
        using (var db = new SqliteConnection($"Data Source={Path.Combine(Data, "library", "library.db")}")) { db.Open(); using var drop = db.CreateCommand(); drop.CommandText = "DROP TABLE submissions"; drop.ExecuteNonQuery(); }
        Assert.Equal(1, Make().Make(Start.AddDays(1)) is null ? 0 : Make().Status.Files);
    }

    [Fact]
    public void A_snapshot_of_a_running_server_brings_everything_back()
    {
        var id = Add(File(1));
        _repo.UpdateDevice(id, new() { Notes = "Good notes" }, "boss");
        _repo.AddDocument(id, "manual.pdf", Samples.Pdf("One"), "Manual", "boss");
        _repo.StartRun();
        var name = Make().Make(Start);
        Assert.Equal((1, 2, Start), (Make().Status.Count, Make().Status.Files, Make().Status.LastGood));

        // A second one adds only what is new.
        Add(File(2));
        Make().Make(Start.AddDays(1));
        Assert.Equal(3, Contents().Length);

        _repo.UpdateDevice(id, new() { Notes = "Bad notes" }, "boss");
        _repo.SetDeviceDeleted(id, true, "boss");
        _repo.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(31));
        var report = Restore(Make(), name);
        Assert.Equal((false, 0, "boss"), (report.AccountsRestored, report.Incomplete, Assert.Single(report.UsersNow)));

        var device = _repo.GetDevice(id);
        Assert.Equal(("Good notes", false, 1), (device.Device.Notes, device.Device.Deleted, Devices));
        Assert.Equal(File(1).Data, _repo.GetContent(device.Lines[0].Revisions[0]));
        Assert.Equal(Samples.Pdf("One"), _repo.Blobs.Read(device.Documents[0].Sha256!));
        Assert.Equal(("restored", $"The library, from the snapshot {name}"), (_repo.GetAudit(null, 1)[0].Action, _repo.GetAudit(null, 1)[0].Name));
        Assert.Single(Directory.GetDirectories(Data, "library-before-restore-*"));
        Assert.Single(Make().RemoveOld());
        Assert.Empty(Directory.GetDirectories(Data, "library-before-restore-*"));
    }

    [Fact]
    public void Files_that_only_a_version_of_a_project_holds_are_in_it()
    {
        var project = _repo.CreateProject(new() { Name = "Line 4" }, Boss).Id;
        _repo.AddFileToProject(project, "plan.txt", Samples.Bytes("one"), null, Boss);
        _repo.SaveVersion(project, false, "As ordered", Boss);
        _repo.RemoveFromProject(project, [.. _repo.GetProject(project, Boss).Files.Select(f => f.Item.Id)], Boss);
        _repo.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(31)); _repo.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(62));
        var name = Make().Make(Start);
        _repo.DeleteProject(project, Boss);
        Assert.Equal(0, Restore(Make(), name).Incomplete);
        var version = Assert.Single(_repo.GetVersions(project, Boss));
        Assert.Equal("As ordered", version.Comment);
        Assert.Equal(Samples.Bytes("one"), _repo.Blobs.Read(Assert.Single(_repo.GetVersion(project, version.Id, Boss).Files).Item.Sha256));
    }

    [Fact]
    public async Task Snapshots_during_constant_writing_are_whole()
    {
        var stop = false; var number = 0;
        var writers = Enumerable.Range(0, 3).Select(_ => Task.Run(() => { while (!Volatile.Read(ref stop)) Add(File(Interlocked.Increment(ref number))); })).ToList();
        var cleaner = Task.Run(() => { while (!Volatile.Read(ref stop)) _repo.RemoveUnusedContents(DateTimeOffset.UtcNow); });
        try
        {
            for (var i = 0; i < 8; i++)
            {
                var least = Devices;
                Make().Make(Start.AddDays(i));
                var info = Make().All()[0].Info;
                Assert.Equal(0, info.Missing); Assert.InRange(info.Devices, least, int.MaxValue); Assert.Equal(info.Devices, info.Files);
            }
        }
        finally { stop = true; await Task.WhenAll([.. writers, cleaner]); }
        var newest = Make().All()[0].Info;
        Restore("latest");
        Assert.Equal(newest.Devices, Devices);
        foreach (var d in _repo.Search(new() { Limit = 5000 }).Items) _repo.GetContent(_repo.GetDevice(d.Id).Lines[0].Revisions[0]);
    }

    [Fact]
    public void Secrets_and_runs_stay_out()
    {
        var accounts = new Accounts(Path.Combine(Data, "accounts.db"));
        accounts.SignIn(accounts.List()[0], "PC-UNIQUE-NAME", false);
        accounts.Begin(new Pending(Pending.Mail, "PC-UNIQUE-NAME@example.com"));
        accounts.Join(accounts.Begin(new Pending("github", Subject: "7")), "carl", null, "PC-UNIQUE-NAME");
        var run = _repo.StartRun();
        Directory.CreateDirectory(Path.Combine(Data, "https")); System.IO.File.WriteAllText(Path.Combine(Data, "https", "own.pfx"), "key");
        var name = Make().Make(Start);
        // Not even in the unused parts of the files.
        Assert.DoesNotContain("PC-UNIQUE-NAME", System.IO.File.ReadAllText(Path.Combine(Copies, name, "accounts.db"), System.Text.Encoding.Latin1));
        Assert.DoesNotContain(run, System.IO.File.ReadAllText(Path.Combine(Copies, name, "library.db"), System.Text.Encoding.Latin1));
        Assert.DoesNotContain(Directory.EnumerateFiles(Copies, "*", SearchOption.AllDirectories), f => f.EndsWith(".pfx"));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(Path.Combine(Copies, name, "accounts.db")));
    }

    [Fact]
    public void Old_snapshots_go_and_take_only_their_own_contents()
    {
        string[] names = [.. Enumerable.Range(0, 400).Select(i => Start.AddDays(-i).ToString("yyyy-MM-dd") + "_020000")];
        var keep = Snapshots.ToKeep(names, 14, 8, 12);
        Assert.All(names[..14], n => Assert.Contains(n, keep));
        // 14 days, then Sundays back to the 8th week, then the last day of each month.
        Assert.Contains("2026-01-25_020000", keep); Assert.DoesNotContain("2026-01-18_020000", keep);
        Assert.Contains("2025-04-30_020000", keep); Assert.DoesNotContain("2025-03-31_020000", keep);
        Assert.Equal(["2026-03-10_090000"], Snapshots.ToKeep(["2026-03-10_020000", "2026-03-10_090000"], 14, 8, 12));

        var first = Add(File(1)); Add(File(2));
        Make(daily: 2, weekly: 0, monthly: 0).Make(Start);
        _repo.SetDeviceDeleted(first, true, "boss"); _repo.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(31));
        Make(daily: 2, weekly: 0, monthly: 0).Make(Start.AddDays(1));
        Assert.Equal(2, Contents().Length);
        Make(daily: 2, weekly: 0, monthly: 0).Make(Start.AddDays(2));
        Assert.Equal((1, 2), (Contents().Length, Make().All().Count));

        // One that is made by hand does not push out the one of the night.
        Make(daily: 1, weekly: 0, monthly: 0).Make(Start.AddDays(2).AddHours(9));
        Assert.Equal(3, Make().All().Count);

        // Nothing is removed while it is not known what a snapshot needs.
        System.IO.File.WriteAllText(Path.Combine(Copies, Make().All()[0].Name, "files.txt"), "");
        Add(File(3)); Make(daily: 2, weekly: 0, monthly: 0).Make(Start.AddDays(3));
        Assert.Contains(_log, l => l.Contains("no files are removed"));
        Assert.Equal(2, Contents().Length);
    }

    [Fact]
    public void A_folder_that_is_suddenly_empty_or_of_another_library_is_refused()
    {
        Add(File(1)); Make("/mnt/share").Make(Start);
        Directory.Move(Copies, _folder["away"]); Directory.CreateDirectory(Copies);
        var error = Assert.Throws<DeviceRepoException>(() => Make("/mnt/share").Make(Start.AddDays(1)));
        Assert.Contains("may not be connected", error.Message);
        Assert.Equal((error.Message, Start), (Make().Status.Error, Make().Status.LastGood));
        Assert.Empty(Directory.EnumerateDirectories(Copies));

        // Another setting, or a word from the administrator, makes it a new place. That also goes for one that fails at first.
        Directory.CreateDirectory(Path.Combine(Copies, "2026-01-01_020000"));
        Assert.Throws<DeviceRepoException>(() => Make("/mnt/other").Make(Start.AddDays(2)));
        Assert.Equal("/mnt/other", Make().Status.Place);
        Directory.Delete(Path.Combine(Copies, "2026-01-01_020000"));
        Make("/mnt/other").Make(Start.AddDays(2));
        Assert.Null(Make().Status.Error);
        Directory.Delete(Copies, true);
        Make("/mnt/other").Make(Start.AddDays(3), newFolder: true);

        _repo.Dispose(); SqliteConnection.ClearAllPools(); Directory.Delete(Path.Combine(Data, "library"), true); _repo = Open();
        Assert.Contains("another library", Assert.Throws<DeviceRepoException>(() => Make("/mnt/other").Make(Start.AddDays(4))).Message);
    }

    [Fact]
    public void A_library_of_another_version_is_refused()
    {
        var version = Make().Make(Start);
        void Set(string sql) { using var db = new SqliteConnection($"Data Source={Path.Combine(Data, "library", "library.db")}"); db.Open(); using var c = db.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }
        Set("PRAGMA user_version = 999");
        Assert.Contains("newer than the container", Assert.Throws<DeviceRepoException>(() => Make().Make(Start.AddDays(1))).Message);
        Set("PRAGMA user_version = 1");
        Assert.Contains("not started with this version", Assert.Throws<DeviceRepoException>(() => Make().Make(Start.AddDays(1))).Message);
        Assert.Equal(version, Make().Status.Newest);
    }

    [Fact]
    public void Damage_is_found_and_put_right_or_reported()
    {
        Add(File(1)); var name = Make().Make(Start);
        var content = Contents().Single(); var sha = Path.GetFileName(content);
        void Damage(string file) { var bytes = System.IO.File.ReadAllBytes(file); bytes[0] ^= 1; System.IO.File.WriteAllBytes(file, bytes); }

        // The check of the next month finds it and copies the file again.
        Damage(content);
        Make().Make(Start.AddDays(1)); Assert.Null(Make().Status.Warning);
        Make().Make(Start.AddMonths(1)); Assert.Contains("were damaged", Make().Status.Warning);
        Assert.Equal(sha, Identity.Sha256(System.IO.File.ReadAllBytes(content)));

        // A restore takes a damaged file from the server if that still has it, and otherwise changes nothing.
        Damage(content); Add(File(2));
        Assert.Equal(0, Restore(Make(), name).Incomplete); Assert.Equal(1, Devices);
        Damage(Path.Combine(Data, "library", "blobs", sha[..2], sha));
        Add(File(3));
        Assert.Contains("Nothing was changed", Assert.Throws<DeviceRepoException>(() => Restore(name)).Message);
        Assert.Equal(2, Devices);
        Assert.Equal(1, Restore(Make(), name, incomplete: true).Incomplete); Assert.Equal(1, Devices);

        Damage(Path.Combine(Copies, name, "library.db"));
        Assert.Contains("is damaged", Assert.Throws<DeviceRepoException>(() => Restore(name)).Message);

        // What the server has lost does not stop the snapshots, but it is said.
        Make().Make(Start.AddMonths(2)); Assert.Contains("missing on the server", Make().Status.Warning);
    }

    [Fact]
    public void Users_stay_unless_they_are_lost_or_asked_for()
    {
        var file = Path.Combine(Data, "accounts.db");
        new Accounts(file).Add("eve", Password, false);
        var name = Make().Make(Start);
        new Accounts(file).Remove("eve");
        var report = Restore(Make(), name);
        Assert.Equal((false, "boss", "boss,eve"), (report.AccountsRestored, string.Join(',', report.UsersNow), string.Join(',', report.UsersInSnapshot)));
        Assert.False(new Accounts(file).Exists("eve"));
        Restore(name, withAccounts: true); Assert.True(new Accounts(file).Exists("eve"));

        SqliteConnection.ClearAllPools();
        foreach (var end in new[] { "-wal", "-shm" }) System.IO.File.Delete(file + end);
        System.IO.File.WriteAllText(file, "This is not a database, and it is long enough to be taken for one by its size alone.");
        Assert.True(Restore(Make(), name).AccountsRestored);
        Assert.NotNull(new Accounts(file).Check("boss", Password));
    }

    [Fact]
    public void A_restore_waits_for_nobody_and_starts_over_after_a_break()
    {
        Add(File(1)); var name = Make().Make(Start);
        using (Snapshots.HoldData(Data)) Assert.Contains("server is running", Assert.Throws<DeviceRepoException>(() => Restore(name)).Message);
        Assert.Throws<DeviceRepoException>(() => Restore("../../data")); Assert.Throws<DeviceRepoException>(() => Restore("2020-01-01_000000"));

        // Broken off between the two moves.
        _repo.Dispose(); SqliteConnection.ClearAllPools();
        Assert.False(Snapshots.IsHalfRestored(Data));
        Directory.Move(Path.Combine(Data, "library"), Path.Combine(Data, "library.restoring"));
        Assert.True(Snapshots.IsHalfRestored(Data));
        Make().Restore(name, Start.AddYears(1)); _repo = Open();
        Assert.False(Snapshots.IsHalfRestored(Data)); Assert.Equal(1, Devices);
    }

    [Fact]
    public void The_next_one_is_due_at_the_set_time_and_an_hour_after_a_failure()
    {
        var at = new TimeOnly(2, 0); var now = new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.FromHours(10));
        bool Due(DateTimeOffset? good, DateTimeOffset? tried, DateTimeOffset? when = null) => Snapshots.IsDue(new SnapshotStatus { LastGood = good, LastTry = tried }, when ?? now, at);
        Assert.True(Due(null, null));
        Assert.False(Due(now.AddHours(-7), now.AddHours(-7)));
        Assert.False(Due(now.AddHours(-7), now.AddHours(-7), now.AddHours(16)));
        Assert.True(Due(now.AddHours(-7), now.AddHours(-7), now.AddHours(17)));
        Assert.False(Due(now.AddDays(-2), now.AddMinutes(-30))); Assert.True(Due(now.AddDays(-2), now.AddMinutes(-61)));
        Assert.True(Due(now.AddDays(-1), now.AddHours(-7.5)));
    }

    [Fact]
    public async Task Administrators_see_when_snapshots_fail()
    {
        await using var server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => { b.UseSetting("DATA_DIR", _folder["web"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); });
        using var http = server.CreateClient(); http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        async Task SignIn(string name) => (await http.PostAsJsonAsync("/api/auth/login", new { userName = name, password = Password })).EnsureSuccessStatusCode();
        async Task<(bool On, bool Late, bool SameDisk)> See() { var s = await http.GetFromJsonAsync<JsonElement>("/api/snapshots"); return (s.GetProperty("on").GetBoolean(), s.GetProperty("late").GetBoolean(), s.GetProperty("sameDisk").GetBoolean()); }
        await SignIn("boss");
        Assert.Equal((false, false, false), await See());
        void Say(SnapshotStatus status) => UpdateFiles.Write(Snapshots.StatusIn(_folder["web"]), status);
        Say(new() { LastGood = DateTimeOffset.UtcNow.AddHours(-30), Error = "No" }); Assert.Equal((true, false, true), await See());
        Say(new() { LastGood = DateTimeOffset.UtcNow.AddHours(-51), Place = "/mnt/share" }); Assert.Equal((true, true, false), await See());
        Say(new() { Error = "No", Place = "/mnt/share" }); Assert.Equal((true, true, false), await See());

        (await http.PostAsJsonAsync("/api/users", new { userName = "ann", password = Password, isAdmin = false })).EnsureSuccessStatusCode();
        await SignIn("ann");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/snapshots")).StatusCode);
    }
}
