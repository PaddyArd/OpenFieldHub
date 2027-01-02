using System.IO.Compression;
using System.Text;
using DeviceRepo.Core;
using DeviceRepo.Core.Reading;
using DeviceRepo.Core.Storage;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Tests;

public sealed class RepositoryTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly Repository _repo;
    public RepositoryTests() => _repo = new Repository(_folder["lib"], isServer: false);
    public void Dispose() { _repo.Dispose(); _folder.Dispose(); }

    private ImportResult Add(InputFile file, ImportOptions? options = null) => Assert.Single(_repo.Import([file], options ?? new ImportOptions { Author = "pat" }));

    [Fact]
    public void Cleaning_up_after_a_test_survives_a_file_that_is_gone()
    {
        TempFolder.MakeWritable(new FileInfo(_folder["library.db-wal"]));
    }

    [Fact]
    public void Languages_share_one_entry_and_do_not_replace_each_other()
    {
        var results = _repo.Import([Samples.GsdFile("EXWO0ABC.gsd"), Samples.GsdFile("EXWO0ABC.gse", extra: "; english"), Samples.GsdFile("EXWO0ABC.gsg", extra: "; deutsch")], new());
        var detail = _repo.GetDevice(Assert.Single(results.Select(r => r.DeviceId).Distinct())!);
        Assert.Equal(["de", "default", "en"], detail.Lines.Select(l => l.Language).Order(StringComparer.Ordinal));
        Assert.All(detail.Lines, l => Assert.Single(l.Revisions));
        Assert.Equal(1, _repo.Search(new()).Total);
    }

    [Fact]
    public void Same_ident_from_another_vendor_is_another_device()
    {
        Assert.NotEqual(Add(Samples.GsdFile()).DeviceId, Add(Samples.GsdFile("OTHER.gsd", vendor: "Other Ltd")).DeviceId);
    }

    [Fact]
    public void Adding_the_same_file_twice_does_nothing()
    {
        Add(Samples.GsdFile());
        Assert.Equal(ImportStatus.Duplicate, Add(Samples.GsdFile()).Status);
    }

    [Fact]
    public void Newer_release_becomes_current_and_older_one_goes_into_history()
    {
        var middle = Add(Samples.Gsdml("20240101"));
        var newest = Add(Samples.Gsdml("20250101"));
        var oldest = Add(Samples.Gsdml("20230101"));
        Assert.Equal((ImportStatus.NewRevision, ImportStatus.NewRevision), (newest.Status, oldest.Status));
        var line = Assert.Single(_repo.GetDevice(middle.DeviceId!).Lines);
        Assert.Equal(newest.RevisionId, line.CurrentId);
        Assert.Equal(3, line.Revisions.Count);
        Assert.False(line.Conflict);
    }

    [Fact]
    public void Edit_restore_and_history()
    {
        var first = Add(Samples.GsdFile());
        var text = _repo.GetText(_repo.GetRevision(first.RevisionId!)).Text;
        var edit = _repo.SaveText(first.RevisionId!, text.Replace("Pump 1", "Pump 9"), "Renamed", "pat");
        var device = _repo.GetDevice(first.DeviceId!);
        // The vendor's file stays the current one.
        Assert.Equal((first.RevisionId, edit.Id), (device.Lines[0].CurrentId, Assert.Single(device.Lines[0].EndIds)));
        Assert.Equal((Origins.Modified, "Renamed", "pat"), (edit.Origin, edit.Notes, edit.Author));
        Assert.Equal(1, _repo.Search(new() { ModifiedOnly = true }).Total);
        // The original bytes are untouched.
        Assert.Equal(Samples.GsdFile().Data, _repo.GetContent(_repo.GetRevision(first.RevisionId!)));
        Assert.Throws<DeviceRepoException>(() => _repo.Restore(first.RevisionId!, "pat"));
        Assert.Throws<DeviceRepoException>(() => _repo.Restore(edit.Id, "pat"));
        // Restoring makes an older edit the latest one of its version, and nothing more.
        _repo.SaveText(edit.Id, text.Replace("Pump 1", "Pump 10"), "Renamed again", "pat");
        var back = _repo.Restore(edit.Id, "pat");
        var line = _repo.GetDevice(first.DeviceId!).Lines[0];
        Assert.Equal((first.RevisionId, back.Id, false), (line.CurrentId, Assert.Single(line.EndIds), line.Conflict));
        Assert.Equal(_repo.GetContent(edit), _repo.GetContent(back));
    }

    [Fact]
    public void Edited_files_count_their_own_versions_beside_the_vendors()
    {
        var first = Add(Samples.GsdFile());
        var text = _repo.GetText(_repo.GetRevision(first.RevisionId!)).Text;
        Revision Save(string on, string line, bool major = false) => _repo.SaveText(on, text + line + "\n", "x", "pat", major);
        var original = _repo.GetRevision(first.RevisionId!);
        Assert.Null(original.CommunityVersion);
        var one = Save(original.Id, "; 1");
        Assert.Equal(("1.0", original.VendorRevision), (one.CommunityVersion, one.VendorRevision));
        var two = Save(one.Id, "; 2");
        var three = Save(two.Id, "; 3", major: true);
        Assert.Equal(("1.1", "2.0", "2.1"), (two.CommunityVersion, three.CommunityVersion, Save(three.Id, "; 4").CommunityVersion));
        // What comes back has the number that it had.
        Assert.Equal("1.1", _repo.Restore(two.Id, "pat").CommunityVersion);
        // A number is not used again, also if its file was deleted.
        var five = Save(original.Id, "; 5"); Assert.Equal("2.2", five.CommunityVersion);
        _repo.DeleteRevision(five.Id, "pat");
        Assert.Equal("2.3", Save(original.Id, "; 6").CommunityVersion);
    }

    [Fact]
    public void Each_version_of_the_vendors_file_has_a_count_of_its_own()
    {
        (string, string) Id(Revision r) => (r.CommunityVersion!, r.CommunityBase!);
        string Gsd(string version, string line = "") => Samples.Gsd().Replace("Revision = \"V1.0\"", "Revision = \"" + version + "\"") + line;
        Revision Put(string text, bool ours = false, bool major = false) =>
            _repo.GetRevision(_repo.Import([new InputFile("EXWO0ABC.gsd", Samples.Bytes(text))], new() { Modified = ours, Major = major })[0].RevisionId!);
        Revision Save(Revision on, string line, bool major = false) => _repo.SaveText(on.Id, _repo.GetText(on).Text + line + "\n", "x", "pat", major);
        var first = Put(Gsd("V2.3"));
        var edit = Save(first, "; a"); var next = Save(edit, "; b");
        Assert.Equal([("1.0", "V2.3"), ("1.1", "V2.3")], new[] { Id(edit), Id(next) });
        // A newer and an older release start at 1.0 again, and the count of the first goes on where it was.
        var newer = Put(Gsd("V2.4")); var older = Put(Gsd("V1.2"));
        Assert.Null(newer.CommunityVersion);
        var onNewer = Save(newer, "; c");
        Assert.Equal([("1.0", "V2.4"), ("1.0", "V1.2"), ("2.0", "V2.3")], new[] { Id(onNewer), Id(Save(older, "; d")), Id(Save(next, "; e", major: true)) });
        // What was restored belongs to its own source and not to the file that was current before.
        var back = _repo.Restore(edit.Id, "pat");
        Assert.Equal([("1.0", "V2.3"), ("2.1", "V2.3")], new[] { Id(back), Id(Save(back, "; f")) });
        // Another version number in the text makes it no other file of the vendor.
        var renamed = _repo.SaveText(onNewer.Id, _repo.GetText(onNewer).Text.Replace("V2.4", "V1.2"), "x", "pat");
        Assert.Equal(("V1.2", ("1.1", "V2.4")), (renamed.VendorRevision, Id(renamed)));
        // A file that was edited elsewhere goes by the version that it states, or else by the current file.
        Assert.Equal([("2.0", "V1.2"), ("1.2", "V2.4")], new[] { Id(Put(Gsd("V1.2", "; ours\n"), true, true)), Id(Save(renamed, "; g")) });
        // One that states a version which is not here belongs to the current file.
        Assert.Equal(newer.Id, _repo.GetDevice(first.DeviceId).Lines[0].CurrentId);
        Assert.Equal(("1.3", "V2.4"), Id(Put(Gsd("V9", "; ours\n"), true)));
    }

    [Fact]
    public void Edits_of_different_versions_stand_side_by_side_and_those_of_one_version_conflict()
    {
        string Gsd(string version) => Samples.Gsd().Replace("Revision = \"V1.0\"", "Revision = \"" + version + "\"");
        Revision Put(string text, bool ours = false) => _repo.GetRevision(_repo.Import([new InputFile("EXWO0ABC.gsd", Samples.Bytes(text))], new() { Modified = ours })[0].RevisionId!);
        Revision Save(Revision on, string line) { Thread.Sleep(3); return _repo.SaveText(on.Id, _repo.GetText(on).Text + line + "\n", "x", "pat"); }
        var old = Put(Gsd("V2.3")); var a = Save(old, "; a"); Thread.Sleep(3);
        var newer = Put(Gsd("V2.4"));
        void Is(Revision current, params Revision[] choices)
        {
            var line = _repo.GetDevice(old.DeviceId).Lines[0];
            Assert.Equal((current.Id, choices.Length > 0), (line.CurrentId, line.Conflict));
            if (choices.Length > 0) Assert.Equal(choices.Select(c => c.Id).Order(), line.HeadIds.Order());
            Assert.Equal(choices.Length > 0 ? 1 : 0, _repo.Search(new() { ConflictsOnly = true }).Total);
        }
        // No edit takes the place of the vendor's latest file, whichever version it is of and wherever it comes from.
        var b = Save(a, "; b"); Is(newer);
        var c = Save(newer, "; c"); Is(newer);
        var d = Save(b, "; d"); Is(newer);
        var e = Put(Gsd("V2.3") + "; e\n", ours: true); Is(newer);
        Assert.Equal(("1.3", d.Id), (e.CommunityVersion, e.ParentId));
        // Two edits of the same version are a conflict, whichever version is current, and resolving it does not change that.
        var f = Save(d, "; f"); Is(newer, e, f);
        Assert.Throws<DeviceRepoException>(() => _repo.Restore(a.Id, "pat"));
        var kept = _repo.ResolveConflict(f.Id, null, "pat"); Is(newer);
        Assert.Equal("1.4", kept.CommunityVersion);
        Thread.Sleep(3); var back = _repo.Restore(a.Id, "pat"); Is(newer);
        Save(back, "; g"); Is(newer);
        // Who knows of the other edits and starts from the vendor's file all the same makes no conflict.
        _repo.SaveText(newer.Id, _repo.GetText(newer).Text + "; h\n", "x", "pat", seen: [c.Id]); Is(newer);
        // Each version stands with its edits below it, the latest first.
        var older = Put(Gsd("V1.2")); var last = Put(Gsd("V2.10")); Is(last);
        var all = _repo.GetDevice(old.DeviceId).Lines[0].Revisions;
        Assert.Equal(["V2.10", "V2.4", "V2.3", "V1.2"], all.Select(r => r.SourceVersion).Distinct());
        Assert.Equal([null, "1.1", "1.0"], all.Where(r => r.SourceVersion == "V2.4").Select(r => r.CommunityVersion));
        Assert.Equal(older.Id, all[^1].Id);
    }

    [Fact]
    public void The_vendors_latest_version_is_the_current_one()
    {
        var made = 0;
        Revision File(string? version, string? date = null, bool edit = false) => new()
        {
            Id = $"{++made:00}", Sha256 = $"{made}", VendorRevision = version, FileDate = date, Origin = edit ? Origins.Modified : Origins.Vendor, CommunityBase = edit ? version : null, CreatedAt = DateTimeOffset.UnixEpoch.AddDays(made),
        };
        // Each list starts with the version that has to win, so what was added last does not decide.
        void Wins(params Revision[] all) { var line = Repository.BuildLines([.. all])[0]; Assert.Equal((all[0].Id, false), (line.CurrentId, line.Conflict)); }
        Wins(File("V2.10"), File("V2.9"), File("V1.99"), File(null, "2026-01-01"));
        Wins(File("0x10"), File("0x0F"));
        Wins(File("2.1.1"), File("2.1"));
        Wins(File("V2.3-20250101", "20250101"), File("V2.35-20240101", "20240101")); // GSDML names the version of its language
        Wins(File("V2", "2025-01-01"), File("V2", "2024-01-01"));
        Wins(File(null, "2025-01-01"), File(null, "2024-01-01"));
        Wins(File("V1"), File("V2", edit: true), File("V1", edit: true));
        // Without any file of the vendor, the latest edit has to do.
        Wins(File("V2", edit: true), File("V1", edit: true));
        // Nothing but the time of adding is left to tell these apart.
        var (one, two) = (File("V2"), File("V2"));
        Assert.Equal(two.Id, Repository.BuildLines([one, two])[0].CurrentId);
    }

    [Fact]
    public void Any_version_can_be_exported_and_added_to_a_project()
    {
        static string Gsd(string version) => Samples.Gsd().Replace("Revision = \"V1.0\"", "Revision = \"" + version + "\"");
        Revision Put(string version) => _repo.GetRevision(Add(new InputFile("EXWO0ABC.gsd", Samples.Bytes(Gsd(version)))).RevisionId!);
        var old = Put("V2.3"); var edit = _repo.SaveText(old.Id, Gsd("V2.3") + "; ours\n", "x", "pat"); var latest = Put("V2.4");
        string[] Names(ExportOptions options, out string text)
        {
            var output = new MemoryStream();
            _repo.Export([old.DeviceId], output, options);
            using var zip = new ZipArchive(new MemoryStream(output.ToArray()));
            using var reader = new StreamReader(zip.Entries.First(e => e.Name.EndsWith(".gsd")).Open());
            text = reader.ReadToEnd();
            return [.. zip.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".gsd"))];
        }
        Assert.Equal(["EXWO0ABC.gsd"], Names(new() { Flat = true }, out var text)); Assert.Contains("V2.4", text);
        Assert.Equal(["EXWO0ABC.gsd"], Names(new() { Flat = true, Chosen = [edit.Id] }, out text)); Assert.Contains("; ours", text);
        Assert.Equal([edit.Sha256], _repo.NeededForExport([old.DeviceId], new() { Chosen = [edit.Id] }).Files);
        // Of several versions, the current one or else the latest keeps its place, and the others are in folders that say which they are.
        Assert.Equal(["EXWO0ABC.gsd", "other versions/V2.3, community v1.0/EXWO0ABC.gsd", "other versions/V2.3/EXWO0ABC.gsd"], Names(new() { Flat = true, AllRevisions = true }, out _).Order(StringComparer.Ordinal));
        Assert.Equal(["EXWO0ABC.gsd", "other versions/V2.3, community v1.0/EXWO0ABC.gsd"], Names(new() { Flat = true, Chosen = [edit.Id, old.Id] }, out text)); Assert.DoesNotContain("; ours", text);
        Assert.Throws<DeviceRepoException>(() => _repo.Export([old.DeviceId], new MemoryStream(), new() { Chosen = ["elsewhere"] }));

        // In one export, a device with chosen files gives exactly those, and one without gives its current files.
        var drive = Add(Samples.Eds()); var both = new MemoryStream();
        Assert.Equal(2, _repo.Export([old.DeviceId, drive.DeviceId!], both, new() { Flat = true, Chosen = [edit.Id] }));
        Assert.Equal(new[] { edit.Sha256, _repo.GetRevision(drive.RevisionId!).Sha256 }.Order(), _repo.NeededForExport([old.DeviceId, drive.DeviceId!], new() { Chosen = [edit.Id] }).Files.Order());

        // A project that took the edit is offered the next edit of that version, and the vendor's newer file while there is none.
        var pat = new Viewer("pat", true);
        string Offered(string project) => _repo.GetProject(project, pat).Files.Single().Newer?.Id ?? "";
        var standard = _repo.CreateProject(new() { Name = "Standard" }, pat).Id; _repo.AddDevicesToProject(standard, [old.DeviceId], pat);
        Assert.Equal((latest.Id, ""), (_repo.GetProject(standard, pat).Files.Single().Item.RevisionId, Offered(standard)));
        var ours = _repo.CreateProject(new() { Name = "Ours" }, pat).Id; _repo.AddRevisionsToProject(ours, [edit.Id], pat);
        Assert.Equal(latest.Id, Offered(ours));
        var next = _repo.SaveText(edit.Id, Gsd("V2.3") + "; ours 2\n", "x", "pat");
        Assert.Equal((next.Id, ""), (Offered(ours), Offered(standard)));

        // Updating everything leaves an edited file alone. It only changes when it is named.
        string InProject() => _repo.GetProject(ours, pat).Files.Single().Item.RevisionId!;
        var drives = _repo.CreateProject(new() { Name = "Both" }, pat).Id; _repo.AddRevisionsToProject(drives, [edit.Id, old.Id], pat);
        Assert.Equal(1, _repo.UpdateProjectFiles(drives, null, pat));
        Assert.Equal(new[] { edit.Id, latest.Id }.Order(), _repo.GetProject(drives, pat).Files.Select(f => f.Item.RevisionId!).Order());
        Assert.Equal((0, edit.Id), (_repo.UpdateProjectFiles(ours, null, pat), InProject()));
        Assert.Equal((1, next.Id), (_repo.UpdateProjectFiles(ours, [_repo.GetProject(ours, pat).Files.Single().Item.Id], pat), InProject()));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Files_edited_before_community_versions_get_them_in_order(bool server)
    {
        var folder = _folder["old"];
        string id; long seq;
        using (var old = new Repository(folder, server))
        {
            var first = old.Import([Samples.GsdFile()], new())[0]; id = first.DeviceId!;
            var text = old.GetText(old.GetRevision(first.RevisionId!)).Text;
            var one = old.SaveText(first.RevisionId!, text + "; 1\n", "first", "pat"); Thread.Sleep(5);
            old.SaveText(one.Id, text + "; 2\n", "second", "pat"); Thread.Sleep(5);
            old.Restore(one.Id, "pat");
            seq = old.GetChanges(0, new Viewer(null, true)).Cursor;
        }
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "library.db")};Pooling=False"))
        {
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "ALTER TABLE revisions DROP COLUMN community_major; ALTER TABLE revisions DROP COLUMN community_minor; ALTER TABLE revisions DROP COLUMN community_base; PRAGMA user_version = 6"; c.ExecuteNonQuery();
        }
        using var repo = new Repository(folder, server);
        Assert.Equal([null, "1.0", "1.1", "1.0"], repo.GetDevice(id).Lines[0].Revisions.Select(r => r.CommunityVersion));
        // Apps hear of the server's numbers as of any other change.
        Assert.Equal(server ? 3 : 0, repo.GetChanges(seq, new Viewer(null, true)).Changes.Revisions.Count);
    }

    [Fact]
    public void Saving_without_a_change_is_refused()
    {
        var first = Add(Samples.GsdFile());
        Assert.Throws<DeviceRepoException>(() => _repo.SaveText(first.RevisionId!, _repo.GetText(_repo.GetRevision(first.RevisionId!)).Text, "x", "pat"));
    }

    [Fact]
    public void Two_edits_of_the_same_revision_are_a_conflict_until_resolved()
    {
        var first = Add(Samples.GsdFile());
        var text = _repo.GetText(_repo.GetRevision(first.RevisionId!)).Text;
        var a = _repo.SaveText(first.RevisionId!, text + "; a\n", "a", "pat");
        _repo.SaveText(first.RevisionId!, text + "; b\n", "b", "sam");
        Assert.True(_repo.GetDevice(first.DeviceId!).Lines[0].Conflict);
        Assert.Equal(1, _repo.Search(new() { ConflictsOnly = true }).Total);
        _repo.ResolveConflict(a.Id, "Keep a", "pat");
        var line = _repo.GetDevice(first.DeviceId!).Lines[0];
        Assert.False(line.Conflict);
        Assert.Contains("; a", _repo.GetText(line.Revisions.First(r => r.Id == Assert.Single(line.EndIds))).Text);
    }

    [Fact]
    public void Search_finds_vendor_model_ident_and_treats_wildcards_as_text()
    {
        Add(Samples.GsdFile()); Add(Samples.Eds()); Add(Samples.Gsdml());
        Assert.Equal(3, _repo.Search(new() { Text = "example" }).Total);
        Assert.Equal(1, _repo.Search(new() { Text = "0abc" }).Total);
        Assert.Equal(1, _repo.Search(new() { Text = "example drive" }).Total);
        Assert.Equal(1, _repo.Search(new() { Formats = ["EDS"] }).Total);
        Assert.Equal(0, _repo.Search(new() { Text = "%" }).Total);
        Assert.Equal(0, _repo.Search(new() { Text = "\"' OR 1=1 --" }).Total);
    }

    [Fact]
    public void Filters_combine_and_facets_count_what_is_left()
    {
        _repo.Import([Samples.GsdFile(), Samples.Eds(), Samples.Gsdml(), Samples.GsdFile("OTHER.gsd", vendor: "Other Ltd"), Samples.GsdFile("OTHER.gsg", vendor: "Other Ltd")], new());
        Assert.Equal(3, _repo.Search(new() { Formats = ["GSD", "EDS"] }).Total);
        Assert.Equal(1, _repo.Search(new() { Formats = ["GSD", "EDS"], Vendors = ["other ltd"] }).Total);
        Assert.Equal(1, _repo.Search(new() { Networks = ["EtherNet/IP"] }).Total);
        Assert.Equal(1, _repo.Search(new() { Languages = ["de"] }).Total);
        Assert.Equal(1, _repo.Search(new() { Categories = ["AC Drive"] }).Total);
        var facets = _repo.GetFacets(new() { Vendors = ["Other Ltd"] });
        // Other vendors stay on offer, but file types only count the chosen vendor.
        Assert.Equal(2, facets.Vendors.Count);
        Assert.Equal(new Facet("GSD", 1), Assert.Single(facets.Formats));
        Assert.Equal(1, facets.Total);
    }

    [Fact]
    public void A_manual_joins_the_only_device_in_its_zip()
    {
        static InputFile Zip(string name, params InputFile[] files)
        {
            var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create)) foreach (var f in files) { using var s = zip.CreateEntry(f.Name).Open(); s.Write(f.Data); }
            return new(name, data.ToArray());
        }
        InputFile manual = new("Manual.pdf", Samples.Bytes("%PDF-")), stray = new("Stray.docx", [1]);
        var results = _repo.Import([Zip("a.zip", Samples.GsdFile(), manual), Zip("b.zip", Samples.Eds()), stray], new());
        var pump = results.First(r => r.FileName == "EXWO0ABC.gsd").DeviceId!;
        Assert.Equal(pump, results.Single(r => r.FileName == "Manual.pdf").DeviceId);
        Assert.Equal(ImportStatus.Skipped, results.Single(r => r.FileName == "Stray.docx").Status);
        Assert.Equal(pump, Assert.Single(_repo.Search(new() { WithDocument = true }).Items).Id);
        Assert.Equal(2, _repo.Search(new()).Total);
        _repo.DeleteAttachment(_repo.GetDevice(pump).Documents[0].Id, null);
        Assert.Empty(_repo.Search(new() { WithDocument = true }).Items);
    }

    [Fact]
    public void A_library_of_the_first_version_is_upgraded_and_keeps_everything()
    {
        var folder = _folder["old"];
        string id;
        using (var old = new Repository(folder, false)) id = old.Import([Samples.GsdFile(), new("PUMP_N.png", Samples.Png)], new())[0].DeviceId!;
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "library.db")};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "ALTER TABLE revisions DROP COLUMN community_major; ALTER TABLE revisions DROP COLUMN community_minor; ALTER TABLE revisions DROP COLUMN community_base; ALTER TABLE project_items DROP COLUMN installed; DROP TABLE marks; ALTER TABLE devices DROP COLUMN trust; DROP TABLE project_version_files; DROP TABLE project_versions; ALTER TABLE devices DROP COLUMN document_count; ALTER TABLE pictures DROP COLUMN kind; ALTER TABLE pictures DROP COLUMN size; DROP TABLE offline; ALTER TABLE projects DROP COLUMN site; ALTER TABLE projects DROP COLUMN area; ALTER TABLE projects DROP COLUMN plc; INSERT INTO meta VALUES ('sync_cursor', '7'); PRAGMA user_version = 1";
            c.ExecuteNonQuery();
        }
        using var repo = new Repository(folder, false);
        Assert.Equal(Samples.Png.Length, Assert.Single(repo.GetDevice(id).Pictures).Size);
        Assert.Equal(new OfflineChoice(true, true), repo.GetOffline(id));
        Assert.Null(repo.GetSetting("sync_cursor"));
        Assert.True(File.Exists(Path.Combine(folder, "library-before-upgrade.db")));
    }

    [Fact]
    public void Projects_from_before_the_site_field_keep_their_customer_and_their_unsent_changes()
    {
        var folder = _folder["old"];
        var me = new Viewer(null, false);
        string id;
        using (var old = new Repository(folder, false)) id = old.CreateProject(new() { Name = "Line", Customer = "ACME - North works" }, me).Id;
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "library.db")};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "ALTER TABLE revisions DROP COLUMN community_major; ALTER TABLE revisions DROP COLUMN community_minor; ALTER TABLE revisions DROP COLUMN community_base; ALTER TABLE project_items DROP COLUMN installed; DROP TABLE marks; ALTER TABLE devices DROP COLUMN trust; DROP TABLE project_version_files; DROP TABLE project_versions; ALTER TABLE projects DROP COLUMN site; ALTER TABLE projects DROP COLUMN area; ALTER TABLE projects DROP COLUMN plc; INSERT INTO meta VALUES ('sync_cursor', '7'); PRAGMA user_version = 2";
            c.ExecuteNonQuery();
        }
        using var repo = new Repository(folder, false);
        var project = repo.GetProject(id, me).Project;
        Assert.Equal(("ACME - North works", null, null, null), (project.Customer, project.Site, project.Area, project.Plc));
        Assert.Equal(1, repo.CountUnsent());
        Assert.Null(repo.GetSetting("sync_cursor"));
        project = repo.ChangeProject(id, new() { Customer = "ACME", Site = "North works", Area = "Pumping", Plc = "PLC01" }, me);
        Assert.Equal(("ACME", "North works", "Pumping", "PLC01"), (project.Customer, project.Site, project.Area, project.Plc));
    }

    [Fact]
    public void A_library_from_before_project_versions_can_save_them()
    {
        var folder = _folder["old"];
        var me = new Viewer(null, false);
        string id;
        using (var old = new Repository(folder, false)) id = old.CreateProject(new() { Name = "Line", Site = "North works" }, me).Id;
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "library.db")};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "ALTER TABLE revisions DROP COLUMN community_major; ALTER TABLE revisions DROP COLUMN community_minor; ALTER TABLE revisions DROP COLUMN community_base; ALTER TABLE project_items DROP COLUMN installed; DROP TABLE marks; ALTER TABLE devices DROP COLUMN trust; DROP TABLE project_version_files; DROP TABLE project_versions; PRAGMA user_version = 3";
            c.ExecuteNonQuery();
        }
        using var repo = new Repository(folder, false);
        Assert.Equal("North works", repo.GetProject(id, me).Project.Site);
        Assert.Equal("1.0", repo.SaveVersion(id, false, "First", me).Number);
        Assert.Equal("First", Assert.Single(repo.GetVersions(id, me)).Comment);
    }

    [Fact]
    public void Markdown_becomes_plain_blocks_without_unsafe_links()
    {
        var blocks = MarkdownDocument.Read("# Title\n\nA **bold** [good](https://example.com) and [bad](javascript:alert(1)) <b>x</b>\n\n3. three\n\n|a|b|\n|-|-|\n|1|2|\n");
        Assert.Equal(["heading", "paragraph", "numbers", "table"], blocks.Select(b => b.Kind));
        Assert.Contains(blocks[1].Text, t => t is { Text: "bold", Bold: true });
        Assert.Equal("https://example.com/", Assert.Single(blocks[1].Text, t => t.Url is not null).Url);
        Assert.Contains("<b>x</b>", string.Concat(blocks[1].Text.Select(t => t.Text)));
        Assert.Equal(3, blocks[2].Level);
        // Depth is limited, so that a hostile file cannot stop the reader.
        Assert.NotEmpty(System.Text.Json.JsonSerializer.Serialize(MarkdownDocument.Read(string.Concat(Enumerable.Repeat("> ", 100)) + "deep")));
        Assert.NotEmpty(MarkdownDocument.Read(string.Concat(Enumerable.Repeat("> ", 5000)) + "deep"));
    }

    [Fact]
    public void Pictures_attach_to_the_device_that_names_them()
    {
        var results = _repo.Import([Samples.GsdFile(), Samples.Eds(), new("pump_n.png", Samples.Png)], new());
        var device = results.First(r => r.FileName == "EXWO0ABC.gsd").DeviceId!;
        Assert.Single(_repo.GetDevice(device).Pictures);
        Assert.Throws<DeviceRepoException>(() => _repo.AddPicture(device, "x.png", Encoding.ASCII.GetBytes("<svg onload=alert(1)>"), null, null));
        Assert.Throws<DeviceRepoException>(() => _repo.LinkPicture(device, "javascript:alert(1)", null, null));
        _repo.LinkPicture(device, "https://example.com/a.png", null, null);
        Assert.Equal(2, _repo.GetDevice(device).Pictures.Count);
    }

    [Fact]
    public void Zip_import_and_export_round_trip()
    {
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
            foreach (var f in new[] { Samples.GsdFile("../../evil.gsd"), Samples.Eds(), new InputFile("setup.exe", [1]) })
                using (var s = archive.CreateEntry(f.Name).Open()) s.Write(f.Data);
        var results = _repo.Import([new("batch.zip", zip.ToArray())], new());
        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.FileName == "evil.gsd");

        var output = new MemoryStream();
        Assert.Equal(2, _repo.Export(results.Select(r => r.DeviceId!), output, new ExportOptions()));
        using var export = new ZipArchive(new MemoryStream(output.ToArray()));
        Assert.Contains(export.Entries, e => e.Name == "evil.gsd");
        Assert.Contains(export.Entries, e => e.Name == "contents.csv");
        Assert.All(export.Entries, e => Assert.DoesNotContain("..", e.FullName));
    }

    [Fact]
    public void Deleted_device_disappears_and_can_be_put_back()
    {
        var id = Add(Samples.GsdFile()).DeviceId!;
        _repo.SetDeviceDeleted(id, true, "pat");
        Assert.Equal(0, _repo.Search(new()).Total);
        _repo.SetDeviceDeleted(id, false, "pat");
        Assert.Equal(1, _repo.Search(new()).Total);
    }
}
