using DeviceRepo.Core;
using DeviceRepo.Core.PlcProjects;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Tests;

public sealed class PlcTests : IDisposable
{
    private static readonly Viewer Me = new("pat", false);
    private readonly TempFolder _folder = new();
    private readonly Repository _repo;
    public PlcTests() => _repo = new Repository(_folder.Path, isServer: false);
    public void Dispose() { _repo.Dispose(); _folder.Dispose(); }

    private static List<(string?, string?)> Devices(PlcProject p) => [.. p.Devices.Select(d => (d.Type.FileName, d.Use))];

    [Fact]
    public void Logix_devices_match_by_vendor_type_code_and_revision()
    {
        _repo.Import([Samples.Eds()], new());
        var read = _repo.ReadPlcProject(PlcSamples.Logix());
        Assert.Equal(("Line_4", "Line_4"), (read.Name, read.Plc));
        Assert.Null(_repo.ReadPlcProject(PlcSamples.Tia()).Plc);
        Assert.Equal("No device file found for: ETHERNET-MODULE, EX-CPU", read.Description);

        var match = Assert.Single(read.Matches, m => m.Suggested is not null);
        Assert.Equal(["Fan_1 (192.0.2.10)", "Fan_2 (192.0.2.11, inhibited)"], match.Uses);
        var other = Assert.Single(read.Matches, m => m.Uses is ["Fan_3"]);
        Assert.Contains("not in this revision", other.Problem);
        Assert.Single(other.Options);
        var generic = Assert.Single(read.Matches, m => m.Title == "ETHERNET-MODULE");
        Assert.Equal(["Scale (Local, ICP 3)"], generic.Uses);
        Assert.Contains("generic", generic.Problem);
    }

    [Fact]
    public void Eds_files_with_hexadecimal_numbers_match_too()
    {
        var hex = System.Text.Encoding.Latin1.GetString(Samples.Eds().Data).Replace("= 321;", "= 0x141;").Replace("= 77;", "= 0x004D;").Replace("ProdType = 2;", "ProdType = 0x02;").Replace("MinRev = 2;", "MinRev = 0x2;");
        _repo.Import([new("drive.eds", Samples.Bytes(hex))], new());
        Assert.Equal(0, _repo.ReadPlcProject(PlcSamples.Logix()).Matches.Single(m => m.Uses.Count == 2).Suggested);
    }

    [Fact]
    public void Several_files_for_one_eds_device_are_left_to_the_user()
    {
        var second = Samples.Bytes(System.Text.Encoding.Latin1.GetString(Samples.Eds().Data).Replace("Example EDS", "Static EDS"));
        _repo.Import([Samples.Eds(), new("drive_static.eds", second)], new());
        var match = Assert.Single(_repo.ReadPlcProject(PlcSamples.Logix()).Matches, m => m.Uses.Count == 2);
        Assert.Equal((2, null), (match.Options.Count, match.Suggested));
    }

    [Fact]
    public void Tia_files_come_from_the_project_and_join_the_library()
    {
        _repo.Import([Samples.GsdFile()], new());
        var read = _repo.ReadPlcProject(PlcSamples.Tia());
        Assert.Equal("Line_7", read.Name);
        var (pump, mixer) = (read.Matches.Single(m => m.Title == "EXWO0ABC.gsd"), read.Matches.Single(m => m.Title == "EXWO0DEF.gsd"));
        Assert.Equal(["Pump 1", "Pümp 2"], pump.Uses);
        Assert.NotNull(pump.Options[pump.Suggested!.Value].RevisionId);
        Assert.Equal(["Mixer"], mixer.Uses);
        var file = mixer.Options[mixer.Suggested!.Value];
        Assert.Null(file.RevisionId);
        Assert.Equal(1, _repo.Search(new()).Total); // Reading changes nothing.

        var project = _repo.CreatePlcProject(new() { Name = "Line" }, read.Matches.Select(m => m.Options[m.Suggested!.Value] is var o ? new PlcChoice(o.RevisionId, o.File, string.Join(", ", m.Uses)) : null!), Me);
        Assert.Equal(2, _repo.Search(new()).Total);
        Assert.Equal([("EXWO0ABC.gsd", "Pump 1, Pümp 2"), ("EXWO0DEF.gsd", "Mixer")], _repo.GetProject(project.Id, Me).Files.Select(f => (f.Item.FileName, f.Item.Note!)).Order());
    }

    [Fact]
    public void A_different_file_with_the_same_name_does_not_replace_the_one_in_the_project()
    {
        _repo.Import([Samples.GsdFile(extra: "Fail_Safe = 1")], new());
        var pump = _repo.ReadPlcProject(PlcSamples.Tia()).Matches.Single(m => m.Title == "EXWO0ABC.gsd");
        Assert.Equal((2, 0), (pump.Options.Count, pump.Suggested));
        Assert.NotNull(pump.Options[0].File);
    }

    [Fact]
    public void Simatic_slaves_are_listed_without_their_modules_or_deleted_rows()
    {
        var read = PlcProjectReader.Read(PlcSamples.Simatic());
        Assert.Equal("Plant", read.Name);
        Assert.Equal([("EXWO0ABC.GSD", "Pump 1 (Line A, address 5)"), ("EXWO0DEF.GSD", "Drive (Line A, address 9)"), (null, "Level (network 8, address 3)")], Devices(read));
        // The project says .GSD, and the library has the file in two languages.
        _repo.Import([Samples.GsdFile("EXWO0DEF.gsg", "0x0DEF", extra: "; de"), Samples.GsdFile("EXWO0DEF.gse", "0x0DEF")], new());
        var drive = _repo.ReadPlcProject(PlcSamples.Simatic()).Matches.Single(m => m.Title == "EXWO0DEF.GSD");
        Assert.StartsWith("EXWO0DEF.gse", drive.Options[drive.Suggested!.Value].Label);
    }

    [Fact]
    public void Omron_devices_are_read_up_to_the_end_of_the_document() =>
        Assert.Equal([("EXWO0ABC.gsd", "Oven (address 2)"), ("EXWO0ABC.gsd", "Paint shop robot (address 10)")], Devices(PlcProjectReader.Read(PlcSamples.Omron())));

    [Fact]
    public void Mitsubishi_devices_match_by_model_when_the_file_has_another_name()
    {
        Assert.Equal([("EXWO0ABC.gsd", "P-101 (address 5)"), ("EXWO0ABC.gsd", "Unnamed (address 6)"), ("renamed.gsd", "XV-1 (address 7)")], Devices(PlcProjectReader.Read(PlcSamples.Mitsubishi())));

        _repo.Import([Samples.GsdFile("OTHER.gsd", "0x0DEF", model: "Other actuator")], new());
        PlcMatch Actuator() => _repo.ReadPlcProject(PlcSamples.Mitsubishi()).Matches.Single(m => m.Title == "Actuator");
        Assert.Equal((1, null), (Actuator().Options.Count, Actuator().Suggested)); // The ident number alone is not enough.
        _repo.Import([Samples.GsdFile("ACT.gsd", "0x0DEF", model: "Actuator")], new());
        Assert.StartsWith("ACT.gsd", Actuator().Options[Actuator().Suggested!.Value].Label);
    }

    [Fact]
    public void Other_and_damaged_files_are_refused_with_a_reason()
    {
        foreach (var file in new[] { Samples.GsdFile(), Samples.Gsdml(), new("empty.L5X", []), new("x.png", Samples.Png), PlcSamples.Zip("files.zip", ("a.gsd", [1])) })
            Assert.Throws<DeviceRepoException>(() => PlcProjectReader.Read(file));
        // Cut short or with bytes changed, a file gives devices or a reason, and nothing else.
        var random = new Random(1);
        foreach (var whole in new[] { PlcSamples.Logix(), PlcSamples.Tia(), PlcSamples.Simatic(), PlcSamples.Omron(), PlcSamples.Mitsubishi() })
            for (var i = 0; i < 300; i++)
            {
                var data = whole.Data[..(i % 2 == 0 ? whole.Data.Length : random.Next(whole.Data.Length))];
                for (var n = 0; n < 5 && data.Length > 0; n++) data[random.Next(data.Length)] = (byte)random.Next(256);
                try { PlcProjectReader.Read(new(whole.Name, data)); } catch (DeviceRepoException) { }
            }
    }
}
