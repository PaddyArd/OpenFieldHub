using DeviceRepo.Core.Storage;

namespace DeviceRepo.Tests;

public sealed class MirrorTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly Repository _repo;
    private readonly Mirror _mirror;
    private readonly string _gsd, _docs;

    public MirrorTests()
    {
        _repo = new Repository(_folder["library"], isServer: false);
        _mirror = new Mirror(_repo, _folder["mirror.json"]);
        _gsd = Directory.CreateDirectory(_folder["gsd"]).FullName;
        _docs = Directory.CreateDirectory(_folder["docs"]).FullName;
    }

    public void Dispose() { _repo.Dispose(); _folder.Dispose(); }

    private MirrorReport Update(bool flat = true, params (string Type, string Folder)[] folders) =>
        _mirror.Update(new MirrorOptions { Enabled = true, Flat = flat, Folders = (folders.Length > 0 ? folders : [("GSD", _gsd), (Mirror.Documents, _docs)]).ToDictionary(f => f.Type, f => f.Folder) });

    private static string[] Files(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];
    private string Add(params InputFile[] files) => _repo.Import([.. files], new ImportOptions()).First(r => r.DeviceId is not null).DeviceId!;
    /// <summary>The vendor's next file of the device. An edited file would not become the current one, which is what is copied.</summary>
    private void Release(string device, string line)
    {
        var current = _repo.GetRevision(_repo.GetDevice(device).Lines[0].CurrentId);
        _repo.Import([new InputFile(current.FileName, Samples.Bytes(_repo.GetText(current).Text + line + "\r\n"))], new ImportOptions());
    }

    [Fact]
    public void Each_type_goes_to_its_own_folder_unchanged()
    {
        var file = Samples.GsdFile();
        var id = Add(file);
        Add(Samples.Eds());
        _repo.AddDocument(id, "manual.pdf", Samples.Pdf("Page"), null, null);
        _repo.LinkDocument(id, "https://example.com/a?b=1", "Vendor page", null);
        _repo.AddPicture(id, "pump.png", Samples.Png, null, null);

        Assert.Equal((3, 3, 0), Counts(Update()));
        Assert.Equal(["EXWO0ABC.gsd"], Files(_gsd)); // the EDS file and the picture have no folder
        Assert.Equal(file.Data, File.ReadAllBytes(Path.Combine(_gsd, "EXWO0ABC.gsd")));
        Assert.Equal(["Example Works/Pump 1 0x0ABC/Vendor page.url", "Example Works/Pump 1 0x0ABC/manual.pdf"], Files(_docs));
        Assert.Equal((3, 0, 0), Counts(Update()));

        // In folders for each device, the same files move, and turning that back leaves no empty folders.
        Assert.Equal((3, 1, 1), Counts(Update(flat: false)));
        Assert.Equal(["Example Works/Pump 1 0x0ABC/EXWO0ABC.gsd"], Files(_gsd));
        Update();
        Assert.Equal([Path.Combine(_gsd, "EXWO0ABC.gsd")], Directory.EnumerateFileSystemEntries(_gsd));
    }

    private static (int, int, int) Counts(MirrorReport r) { Assert.Empty(r.Problems); return (r.Files, r.Written, r.Removed); }

    [Fact]
    public void New_revisions_replace_the_copy_and_removed_devices_take_it_away()
    {
        var id = Add(Samples.GsdFile());
        Update();
        Release(id, "; two");
        Assert.Equal((1, 1, 0), Counts(Update()));
        Assert.Contains("; two", File.ReadAllText(Path.Combine(_gsd, "EXWO0ABC.gsd")));
        File.Delete(Path.Combine(_gsd, "EXWO0ABC.gsd")); // deleted by hand: comes back
        Assert.Equal((1, 1, 0), Counts(Update()));
        _repo.SetDeviceDeleted(id, true, null);
        Assert.Equal((0, 0, 1), Counts(Update()));
        Assert.Empty(Files(_gsd));
    }

    [Fact]
    public void Files_that_someone_changed_or_added_are_never_replaced_or_removed()
    {
        var id = Add(Samples.GsdFile());
        var copy = Path.Combine(_gsd, "EXWO0ABC.gsd");
        File.WriteAllText(copy, "mine");
        Assert.Contains("did not write it", Assert.Single(Update().Problems));
        Assert.Equal("mine", File.ReadAllText(copy));
        File.Delete(copy); Update();

        // Same length and time, so only the contents give it away.
        var time = File.GetLastWriteTimeUtc(copy);
        var bytes = File.ReadAllBytes(copy); bytes[^1] = (byte)'#';
        File.WriteAllBytes(copy, bytes); File.SetLastWriteTimeUtc(copy, time.AddSeconds(5));
        Release(id, "; two");
        for (var i = 0; i < 2; i++) Assert.Contains("was changed in the folder", Assert.Single(Update().Problems));
        Assert.Equal(bytes, File.ReadAllBytes(copy));
        _repo.SetDeviceDeleted(id, true, null);
        Assert.Contains("so it was kept", Assert.Single(Update().Problems));
        Assert.Equal(bytes, File.ReadAllBytes(copy));
        Assert.Empty(Update().Problems);
    }

    [Fact]
    public void An_equal_file_from_someone_else_is_used_but_not_removed()
    {
        var file = Samples.GsdFile();
        var id = Add(file);
        File.WriteAllBytes(Path.Combine(_gsd, file.Name), file.Data);
        Assert.Equal((1, 0, 0), Counts(Update()));
        _repo.SetDeviceDeleted(id, true, null);
        Assert.Equal((0, 0, 0), Counts(Update()));
        Assert.Single(Files(_gsd));
    }

    [Fact]
    public void Files_with_one_name_keep_their_places()
    {
        var first = Add(Samples.GsdFile("same.gsd"));
        var second = Add(Samples.GsdFile("same.gsd", ident: "0x0DEF", model: "Pump 2"));
        Update();
        Assert.Equal(["2/same.gsd", "same.gsd"], Files(_gsd));
        var before = File.ReadAllText(Path.Combine(_gsd, "2", "same.gsd"));
        var (inNumbered, other) = before.Contains("Pump 2") ? (second, first) : (first, second);
        Release(inNumbered, "; two"); Update();
        Assert.EndsWith("; two\r\n", File.ReadAllText(Path.Combine(_gsd, "2", "same.gsd")));
        // The remaining file stays where tools already look for it.
        _repo.SetDeviceDeleted(other, true, null); Update();
        Assert.Equal(["2/same.gsd"], Files(_gsd));
    }

    [Fact]
    public void Giving_up_a_folder_or_losing_it_removes_nothing()
    {
        Add(Samples.GsdFile());
        Update();
        var other = Directory.CreateDirectory(_folder["other"]).FullName;
        Update(true, ("GSD", other));
        Update(true, (Mirror.Documents, _docs));
        Assert.Single(Files(_gsd)); Assert.Single(Files(other));

        Directory.Move(other, _folder["away"]); // like a drive that is unplugged
        Assert.Contains("cannot be reached", Assert.Single(Update(true, ("GSD", other)).Problems));
        Assert.False(Directory.Exists(other));
        Directory.Move(_folder["away"], other);
        Assert.Equal((1, 0, 0), Counts(Update(true, ("GSD", other))));
    }

    [Fact]
    public void Only_what_is_kept_offline_is_copied_and_the_old_copy_waits_for_the_new_one()
    {
        var id = Add(Samples.GsdFile());
        var manual = _repo.AddDocument(id, "manual.pdf", Samples.Pdf("Page"), null, null);
        Update();
        _repo.KeepOffline([id], new OfflineChoice(true, false));
        Assert.Equal((1, 0, 1), Counts(Update()));
        Assert.Empty(Files(_docs));

        // A newer revision whose contents have not arrived yet.
        Release(id, "; two");
        var sha = _repo.GetDevice(id).Lines[0].Revisions[0].Sha256;
        var stored = Path.Combine(_folder["library"], "blobs", sha[..2], sha);
        File.Move(stored, stored + ".x");
        Update();
        Assert.DoesNotContain("; two", File.ReadAllText(Path.Combine(_gsd, "EXWO0ABC.gsd")));
        File.Move(stored + ".x", stored);
        Assert.Equal((1, 1, 0), Counts(Update()));

        _repo.ReleaseOffline([id]);
        Assert.Equal((0, 0, 1), Counts(Update()));
        // A project that is kept offline brings the files of its devices.
        var project = _repo.CreateProject(new() { Name = "Line 4" }, new Viewer("pat", true));
        _repo.AddDevicesToProject(project.Id, [id], new Viewer("pat", true));
        _repo.KeepOffline([project.Id], new OfflineChoice(false, true));
        Assert.Equal((2, 2, 0), Counts(Update()));
        Assert.Equal(["Example Works/Pump 1 0x0ABC/" + manual.FileName], Files(_docs));
    }

    [Fact]
    public void Names_cannot_leave_the_folder_or_be_refused_by_Windows()
    {
        var id = Add(Samples.GsdFile("nul.gsd", vendor: ".."));
        _repo.AddDocument(id, "../../out.txt", Samples.Bytes("x"), null, null);
        _repo.AddDocument(id, new string('a', 150) + ".pdf", Samples.Pdf("Page"), null, null);
        Assert.Empty(Update(false).Problems);
        Assert.Equal("_nul.gsd", Path.GetFileName(Assert.Single(Files(_gsd))));
        Assert.Equal(2, Files(_docs).Length);
        Assert.Contains(Files(_docs), f => f.EndsWith("a.pdf"));
        Assert.False(File.Exists(_folder["out.txt"]));
    }

    [Fact]
    public void A_copy_that_was_interrupted_is_still_known()
    {
        var id = Add(Samples.GsdFile());
        Update();
        var before = File.ReadAllText(_folder["mirror.json"]);
        Release(id, "; two"); Update();
        // As if the app stopped between writing the file and the list, when the list names both contents.
        var (old, now) = (_repo.GetDevice(id).Lines[0].Revisions[1].Sha256, _repo.GetDevice(id).Lines[0].Revisions[0].Sha256);
        File.WriteAllText(_folder["mirror.json"], before.Replace($"\"Sha256\":\"{old}\",\"Before\":null", $"\"Sha256\":\"{now}\",\"Before\":\"{old}\""));
        Release(id, "; three");
        Assert.Equal((1, 1, 0), Counts(Update()));
        Assert.EndsWith("; three\r\n", File.ReadAllText(Path.Combine(_gsd, "EXWO0ABC.gsd")));
    }
}
