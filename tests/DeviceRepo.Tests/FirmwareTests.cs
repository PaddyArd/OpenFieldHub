using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>The installed firmware of the devices in a project, and whether each file is meant for it.</summary>
public sealed class FirmwareTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly Viewer _ann = new("ann", false);
    public void Dispose() => _folder.Dispose();

    [Theory]
    // A range, however it is written.
    [InlineData("V2.1 to V3.4", "2.1", "in"), InlineData("V2.1 to V3.4", "V3.0.7", "in"), InlineData("V2.1 to V3.4", "V2.0.9", "out"), InlineData("V2.1 to V3.4", "3.5", "out")]
    [InlineData("2.1 - 3.4", "FW 2.10", "in"), InlineData("2.1–3.4", "V02.05.01", "in"), InlineData("from 2.1 up to 3.4", "4", "out"), InlineData("Firmware V2.1...V3.4", "1.9", "out")]
    [InlineData("V2.1 to V3.4", "V3.4.2", "in"), InlineData(">= 2.0, < 3.0", "2.9.9", "in"), InlineData(">= 2.0, < 3.0", "3.0", "out"), InlineData("< 3.0", "3", "out")]
    [InlineData("V2.1 or later", "V7", "in"), InlineData("2.1+", "2.0", "out"), InlineData("up to 3.4", "3.4", "in"), InlineData("3.4 and older", "3.5", "out"), InlineData("> 2.1", "2.1", "out")]
    [InlineData("2.x", "2.7.1", "in"), InlineData("2.x", "3.0", "out"), InlineData("1.x, 3.0 to 3.2", "2.0", "out"), InlineData("1.x; 3.0 to 3.2", "3.1", "in"), InlineData("1.0 to 1.5 or 2.0 or later", "2.3", "in")]
    // Too short to tell.
    [InlineData("V2.1 to V3.4", "V2", "unknown"), InlineData("V2.1 to V3.4", "V3", "unknown"), InlineData("2.0 to 3.4", "2", "in")]
    // One version says what the file was made for, and does not rule out another.
    [InlineData("V2.1", "2.1", "in"), InlineData("V2.1", "2.2", "unknown"), InlineData("2.1, 2.3", "2.2", "unknown"), InlineData("2.1, 2.3", "V2.3", "in"), InlineData("1.x, 3.0", "2.0", "unknown")]
    // What is not understood in full is never guessed.
    [InlineData("most of them", "2.1", "unknown"), InlineData("V2.1 to V3.4 except 3.0", "3.0", "unknown"), InlineData("3.4 to 2.1", "3.0", "unknown"), InlineData("V2.1 to V3.4", "build 7", "unknown"), InlineData("2024-01-05", "2024", "unknown")]
    [InlineData("B 07 beta", "b 07  Beta", "in"), InlineData("99999999999 or later", "1", "unknown"), InlineData(", ;", "1", "unknown"), InlineData("V2.1a", "2.1", "unknown")]
    public void The_installed_firmware_is_compared_with_what_was_typed(string typed, string installed, string expected) =>
        Assert.Equal(expected, FirmwareCheck.Check(new(null, typed, "ann"), installed)!.State);

    [Fact]
    public void What_the_file_states_is_one_revision_and_what_was_typed_comes_first()
    {
        Assert.Null(FirmwareCheck.Check(new("Device revision 1.2", null, null), " "));
        Assert.Equal("in", FirmwareCheck.Check(new("Device revision 1.2", null, null), "V1.2")!.State);
        Assert.Contains("single version", FirmwareCheck.Check(new("Device revision 1.2", null, null), "V1.3") is { State: "unknown" } f ? f.Text : "");
        Assert.Equal("out", FirmwareCheck.Check(new("Device revision 1.2", "1.0 to 1.1", "ann"), "V1.2")!.State);
        Assert.Contains("Nothing says", FirmwareCheck.Check(new(null, null, null), "1")!.Text);
    }

    [Fact]
    public void A_project_keeps_the_firmware_through_updates_copies_versions_and_packages()
    {
        using var repo = new Repository(_folder["library"], true);
        var file = repo.Import([Samples.GsdFile()], new() { Author = "ann" })[0].RevisionId!;
        var project = repo.CreateProject(new() { Name = "Line 4" }, _ann).Id;
        repo.AddRevisionsToProject(project, [file], _ann);
        ProjectFile File(string p) => Assert.Single(repo.GetProject(p, _ann).Files);
        Assert.Null(File(project).Firmware);
        var before = repo.SaveVersion(project, false, null, _ann);

        repo.SetCompatibility(file, new(null, "V2.1 to V3.4"), "ann");
        repo.SetInstalledFirmware(project, File(project).Item.Id, " V3.5 ", _ann);
        Assert.Equal(("V3.5", "out"), (File(project).Item.Installed, File(project).Firmware!.State));
        Assert.False(repo.GetProject(project, _ann).IsSaved);
        Assert.Throws<DeviceRepoException>(() => repo.SetInstalledFirmware(project, File(project).Item.Id, new string('1', 201), _ann));
        Assert.Throws<NotFoundException>(() => repo.SetInstalledFirmware(project, File(project).Item.Id, "1", new("bob", false)));

        var saved = repo.SaveVersion(project, false, null, _ann);
        Assert.Equal(["Changed the installed firmware of " + File(project).Item.FileName], repo.GetVersions(project, _ann)[0].Changes);
        Assert.Equal("V3.5", File(repo.CopyProject(project, null, _ann).Id).Item.Installed);
        repo.RestoreVersion(project, before.Id, false, _ann); Assert.Null(File(project).Firmware);
        repo.RestoreVersion(project, saved.Id, false, _ann); Assert.Equal("V3.5", File(project).Item.Installed);
        Assert.True(repo.GetProject(project, _ann).IsSaved);

        var zip = new MemoryStream();
        repo.ExportProject(project, zip, true, false, false, _ann);
        using (var package = new ZipArchive(new MemoryStream(zip.ToArray())))
        using (var reader = new StreamReader(package.GetEntry("contents.csv")!.Open(), Encoding.UTF8))
        {
            var lines = reader.ReadToEnd().Split("\r\n");
            Assert.EndsWith("Installed firmware,Firmware check,Community version,Edited from", lines[0]); Assert.EndsWith(",V3.5,does not fit,,", lines[1]);
        }
        Assert.Equal("V3.5", File(repo.ImportProject(zip.ToArray(), _ann).Id).Item.Installed);

        // The device is still the same one after its file was updated. The new file is checked by itself.
        repo.SaveText(file, Samples.Gsd().Replace("Pump 1", "Pump 1 "), "Edited", "ann");
        Assert.Equal(1, repo.UpdateProjectFiles(project, null, _ann));
        Assert.Equal(("V3.5", "unknown"), (File(project).Item.Installed, File(project).Firmware!.State));
    }

    [Fact]
    public async Task It_reaches_other_apps_and_an_older_app_does_not_clear_it()
    {
        await using var server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => { b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", "long-enough-1"); });
        var library = server.Services.GetRequiredService<Repository>();
        var http = server.CreateClient(); http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await http.PostAsJsonAsync("/api/auth/login", new { userName = "boss", password = "long-enough-1" })).EnsureSuccessStatusCode();
        var boss = new Viewer("boss", true);
        var file = library.Import([Samples.GsdFile()], new() { Author = "boss" })[0].RevisionId!;
        var project = library.CreateProject(new() { Name = "Line 4" }, boss).Id;
        library.AddRevisionsToProject(project, [file], boss);
        ProjectItem Item() => Assert.Single(library.GetProject(project, boss).Files).Item;

        var address = $"/api/projects/{project}/items/{Item().Id}/firmware";
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync(address, new { installed = "V2.2" })).StatusCode);
        Assert.Contains("\"firmware\":{\"state\":\"unknown\"", await http.GetStringAsync("/api/projects/" + project));

        Assert.Empty(library.ApplyPush(new SyncBatch { ProjectItems = [Item() with { Installed = null, Note = "Cabinet 3" }] }, "boss", true).Rejected);
        Assert.Equal(("V2.2", "Cabinet 3"), (Item().Installed, Item().Note));
        Assert.Empty(library.ApplyPush(new SyncBatch { ProjectItems = [Item() with { Installed = "" }] }, "boss", true).Rejected);
        Assert.Null(Item().Installed);
    }
}
