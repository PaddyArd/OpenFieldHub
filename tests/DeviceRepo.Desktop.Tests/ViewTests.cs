using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Desktop;
using DeviceRepo.Desktop.Services;
using DeviceRepo.Desktop.Views;
using DeviceRepo.Tests;

namespace DeviceRepo.Desktop.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Draws the real window without a screen. Set DEVICEREPO_SHOTS to a folder to keep the pictures, and DEVICEREPO_LIBRARY to a
/// folder of device files to use instead of the made-up ones.
/// </summary>
public sealed class ViewTests : IDisposable
{
    internal static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private static async Task Settle()
    {
        for (var i = 0; i < 12; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Task.Delay(25); }
    }

    internal static void Shot(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("DEVICEREPO_SHOTS") is { Length: > 0 } folder) { Directory.CreateDirectory(folder); frame.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); }
    }

    private static List<InputFile> Library() => Environment.GetEnvironmentVariable("DEVICEREPO_LIBRARY") is { Length: > 0 } folder
        ? [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => new InputFile(Path.GetFileName(f), File.ReadAllBytes(f)))]
        : [Samples.GsdFile(), Samples.GsdFile("EXWO0ABC.gsg", extra: "; de"), Samples.Eds(), Samples.CanopenEds(), Samples.Gsdml(), Samples.Esi(), Samples.Iodd(), new("PUMP_N.png", Samples.Png)];

    /// <summary>Text or a button that sticks out of the window cannot be used.</summary>
    internal static void AssertFits(Window window, string where)
    {
        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.FindAncestorOfType<DataGrid>() is null))
        {
            var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X;
            var tabs = button.Classes.Contains("tab");
            Assert.True(tabs || right <= window.ClientSize.Width + 1, $"{where}: '{(button.Content as TextBlock)?.Text ?? ToolTip.GetTip(button) ?? "a button"}' ends at {right:0}, outside the window of {window.ClientSize.Width:0}.");
        }
    }

    [Theory]
    [InlineData("dark", 1280, 800), InlineData("light", 1280, 800), InlineData("dark", 640, 480), InlineData("light", 1920, 1080), InlineData("dark", 3840, 2160)]
    public Task Every_view_opens_and_fits(string theme, int width, int height) => Session.Dispatch(async () =>
    {
        using var state = AppState.Open(_folder.Path);
        App.ApplyTheme(theme);
        var repo = state.Repository;
        repo.Import(Library(), new ImportOptions { Notes = "First import" });
        if (Environment.GetEnvironmentVariable("DEVICEREPO_LINKTOOL") is { Length: > 0 } tool) repo.AddLinkTemplates([new("t.zip", File.ReadAllBytes(tool))], null);
        else repo.AddLinkTemplates([new("pa_link_2bax1.dat", Samples.Bytes("; automatically generated GSD-File for IM153-2 (PA-Link)\n#Profibus_DP\nGSD_Revision = 5\n"))], null);
        var gsd = repo.Search(new() { Formats = ["GSD"] }).Items[0].Id;
        var first = repo.GetDevice(gsd).Lines[0].CurrentId;
        var text = repo.GetText(repo.GetRevision(first)).Text;
        var project = repo.CreateProject(new() { Name = "Line 4 retrofit", Number = "P-2041", Customer = "Example Paper Ltd", Site = "Riverside mill", Area = "Pulp drying", Plc = "PLC01", Description = "Replace the drives" }, state.Viewer);
        repo.AddDevicesToProject(project.Id, repo.Search(new()).Items.Take(6).Select(d => d.Id), state.Viewer);
        // One device whose firmware fits its file, one whose does not, and one where nobody can tell.
        foreach (var (f, i) in repo.GetProject(project.Id, state.Viewer).Files.Where((_, i) => i is 0 or 1 or 3).Select((f, i) => (f, i)))
        {
            if (i < 2) repo.SetCompatibility(f.Item.RevisionId!, new(null, "V2.1 to V3.4"), "pat");
            repo.SetInstalledFirmware(project.Id, f.Item.Id, new[] { "V3.0", "V4.0", "V1.7" }[i], state.Viewer);
        }
        var a = repo.SaveText(first, text.Replace("Max_Module", "Max_Module ") + "; one more line\n", "Added a line", "pat").Id;
        repo.SaveText(first, text + "; another line\n", "Other edit", "sam");

        var manual = repo.AddDocument(gsd, "DP adapter manual.pdf", Environment.GetEnvironmentVariable("DEVICEREPO_PDF") is { Length: > 0 } pdf ? File.ReadAllBytes(pdf) : Samples.Pdf([.. Enumerable.Range(1, 40).Select(i => $"Page {i}")]), "Hardware manual, English", "pat");
        var notes = repo.AddDocument(gsd, "notes.md", Samples.Bytes("# Commissioning\n\nSet the **address** with `S1`, then [read more](https://example.com).\n\n> Do not hot plug.\n\n1. Fit\n2. Set\n   - 98.02\n   - 51.01\n\n| Switch | Meaning |\n|---|---|\n| S1 | Tens |\n\n```\n51.02 = 3\n```\n"), null, "pat");
        var plain = repo.AddDocument(gsd, "readme.txt", Samples.Bytes("one\ntwo\n"), null, "pat");
        repo.LinkDocument(gsd, "https://example.com/manual", "Vendor page", "pat");
        const string written = "## Commissioning\n\nSet the **address** with `S1`.\nThen switch the power off and on.\n\n1. Fit the module\n2. Set the address\n\n| Switch | Meaning |\n|---|---|\n| S1 | Tens |\n| S2 | Ones |\n\n> Do not hot plug.";
        repo.UpdateDevice(gsd, new() { Notes = written }, "pat");
        // As after signing in, so that the choices for working offline are there. Nothing is sent.
        state.Save(state.Settings with { Server = "http://127.0.0.1:9/", UserName = "pat", AutoSync = false });

        var window = new MainWindow(state) { Width = width, Height = height };
        window.Show();
        await Settle();
        var name = $"{theme}-{width}-";
        async Task See(string view) { await Settle(); Shot(window, name + view); AssertFits(window, view); }

        await See("browse");
        var grid = window.GetVisualDescendants().OfType<DataGrid>().Single();
        Assert.Equal(repo.Search(new()).Total, grid.ItemsSource.Cast<object>().Count());
        grid.SelectedIndex = 2;
        await See("browse-detail");
        window.ShowDevice(gsd); await See("device");
        // Links have their own section, apart from the files.
        List<string?> Section(string title) => [.. window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("panel")).Single(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title)).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)];
        Assert.Contains("Vendor page", Section("Links")); Assert.DoesNotContain("Vendor page", Section("Manuals and documents")); Assert.Contains("notes.md", Section("Manuals and documents"));
        window.GetVisualDescendants().OfType<Button>().Single(b => (b.Content as Panel)?.Children.OfType<TextBlock>().Any(t => t.Text == "Edit notes") == true).BringIntoView(); await See("device-notes");
        string? saved = null;
        _ = Dialogs.EditNotes(window, written, text => saved = text); await Settle();
        var writing = window.OwnedWindows.Single(); Shot(writing, name + "notes"); AssertFits(writing, "notes");
        Button In(string label) => writing.GetVisualDescendants().OfType<Button>().Single(b => (b.Content as string ?? (b.Content as TextBlock)?.Text) == label);
        void Press(string label) => In(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Press("Preview"); await Settle(); Shot(writing, name + "notes-preview"); Press("Write");
        writing.GetVisualDescendants().OfType<TextBox>().Single().Text = "changed"; await Settle();
        // Leaving asks first, because the text would be lost.
        Press("Cancel"); await Settle();
        Assert.True(writing.IsVisible); writing.OwnedWindows.Single().Close(); await Settle();
        Assert.True(writing.IsVisible); Press("Save"); await Settle();
        Assert.Equal("changed", saved); Assert.Empty(window.OwnedWindows);
        await window.OpenDocument(manual);
        Assert.True(PdfDocument.IsInstalled);
        // Pages are drawn in the background, which can take a while on a busy computer.
        bool Drawn() => window.GetVisualDescendants().OfType<PdfView>().Single().GetVisualDescendants().OfType<Image>().FirstOrDefault()?.Source is not null;
        await Settle();
        for (var i = 0; i < 40 && !Drawn(); i++) await Settle();
        Assert.True(Drawn());
        await See("read-pdf");
        window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText == "Find in this PDF").Text = "page 33";
        await Task.Delay(400); await See("read-find");
        if (Environment.GetEnvironmentVariable("DEVICEREPO_PDF") is null) Assert.Single(window.GetVisualDescendants().OfType<PdfView>().Single().GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>(), r => r.Fill is not null && r.IsEffectivelyVisible && r.Parent is Canvas);
        await window.OpenDocument(notes); await See("read-md");
        await window.OpenDocument(plain); await See("read-text");
        _ = Dialogs.KeepOffline(window, [gsd], "this device"); await Settle();
        var keep = window.OwnedWindows.Single(); Shot(keep, name + "keep"); keep.Close();
        _ = Dialogs.SaveRevision(window, repo.GetRevision(first)); await Settle();
        var save = window.OwnedWindows.Single(); Shot(save, name + "save"); save.Close();
        // Every state has its name beside the colour.
        var released = repo.GetDevice(repo.Search(new() { Formats = ["EDS"] }).Items[0].Id); var release = released.Lines[0].CurrentId;
        foreach (var state2 in new[] { TrustStates.Vendor, TrustStates.Verified })
        {
            repo.SetTrust([release], state2, "Tested on the bench", "pat", true); repo.SetCompatibility(release, new("Common spec 3.2", "V2.1 to V3.4"), "pat");
            window.ShowDevice(released.Device.Id); await See("trust-" + state2);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == TrustStates.Label(state2));
        }
        foreach (var devices in new[] { false, true })
        {
            _ = TrustDialogs.Set(window, state, TrustStates.Vendor, "Tested on the bench", devices, (_, _) => { }); await Settle();
            var source = window.OwnedWindows.Single(); Shot(source, name + (devices ? "source-devices" : "source")); AssertFits(source, "source"); source.Close();
        }
        _ = TrustDialogs.Fits(window, repo.GetRevision(release), repo.GetDevice(released.Device.Id).Trust[release], _ => { }); await Settle();
        var fits = window.OwnedWindows.Single(); Shot(fits, name + "fits"); AssertFits(fits, "fits"); fits.Close();
        window.Show("browse", () => new FileView(window, first, false)); await See("view");
        window.Show("browse", () => new FileView(window, first, true)); await See("edit");
        window.ShowCompare(first, a); await See("compare");
        window.Open("projects"); await See("projects");
        window.ShowProject(project.Id); await See("project");
        window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Versions").BringIntoView(); await See("project-no-versions");
        _ = Versions.Save(window, project.Id); await Settle();
        var version = window.OwnedWindows.Single(); Shot(version, name + "version-first"); AssertFits(version, "version");
        version.GetVisualDescendants().OfType<TextBox>().Single().Text = "As ordered";
        version.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Save version").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle();
        Assert.Equal(("1.0", "As ordered"), (repo.GetVersions(project.Id, state.Viewer)[0].Number, repo.GetVersions(project.Id, state.Viewer)[0].Comment));
        repo.ChangeProject(project.Id, new() { Plc = "PLC02" }, state.Viewer);
        repo.AddFileToProject(project.Id, "combined link file with a rather long name.gsd", Samples.Bytes("x"), null, state.Viewer);
        repo.SaveVersion(project.Id, false, "Second PLC, and the link file for it. " + string.Join(" ", Enumerable.Repeat("More words", 12)), state.Viewer);
        repo.SaveVersion(project.Id, true, "Accepted by the customer", state.Viewer);
        repo.ChangeProject(project.Id, new() { Number = "P-2042" }, state.Viewer);
        window.RefreshView(); await See("project-changed");
        window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "As ordered").BringIntoView(); await See("project-versions");
        _ = Versions.Save(window, project.Id); await Settle(); version = window.OwnedWindows.Single(); Shot(version, name + "version"); AssertFits(version, "version"); version.Close();
        var first10 = repo.GetVersions(project.Id, state.Viewer)[^1];
        window.Show("projects", () => new VersionView(window, project.Id, first10)); await See("version-view");
        _ = Versions.Restore(window, project.Id, first10.Id, first10.Number); await Settle();
        version = window.OwnedWindows.Single(); Shot(version, name + "version-restore"); AssertFits(version, "restore");
        version.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Restore").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle();
        Assert.Equal(("PLC01", "P-2041", "2.1"), (repo.GetProject(project.Id, state.Viewer).Project.Plc, repo.GetProject(project.Id, state.Viewer).Project.Number, repo.GetProject(project.Id, state.Viewer).Version));
        window.Open("add"); await See("add");
        window.Open("link"); await See("link"); window.Open("catalogues"); await See("catalogues-none");
        window.Open("recycled"); await See("recycled");
        window.Open("settings"); await See("settings");
        using var copies = new TempFolder();
        await state.SetMirrorAsync(new MirrorOptions { Enabled = true, Folders = new() { ["GSD"] = copies.Path, [Mirror.Documents] = Path.Combine(Path.GetTempPath(), "not-there") } });
        window.Open("settings"); await Settle();
        window.GetVisualDescendants().OfType<MirrorSettings>().Single().BringIntoView(); await See("settings-mirror");
        foreach (var confirmed in new[] { null, string.Join(':', Enumerable.Repeat("0A", 32)) })
        {
            _ = Dialogs.TrustCertificate(window, new(string.Join(':', Enumerable.Repeat("9F", 32)), "It is self-signed: the server made it itself, so no authority vouches for it.", confirmed)); await Settle();
            var trust = window.OwnedWindows.Single(); Shot(trust, name + (confirmed is null ? "certificate" : "certificate-changed")); AssertFits(trust, "certificate"); trust.Close();
        }
        _ = Dialogs.NewProject(window); await Settle();
        var dialog = window.OwnedWindows.Single(); Shot(dialog, name + "dialog"); dialog.Close();
        _ = Dialogs.FromPlc(window, "Line.L5X", repo.ReadPlcProject(PlcSamples.Logix())); await Settle();
        var plc = window.OwnedWindows.Single(); Shot(plc, name + "plc"); AssertFits(plc, "plc"); plc.Close();
        window.Open("browse"); await Settle();
        Assert.IsType<BrowseView>(window.GetVisualDescendants().OfType<BrowseView>().Single());
        window.Close();
        return true;
    }, CancellationToken.None);

    [Fact]
    public void Pdf_pages_are_drawn_and_searched()
    {
        using var pdf = new PdfDocument(Samples.Pdf("Set the node address", "Then the baud rate"));
        Assert.Equal([new Size(595, 842), new Size(595, 842)], pdf.Pages);
        Assert.Empty(pdf.Find(0, "baud"));
        var box = Assert.Single(Assert.Single(pdf.Find(1, "BAUD")).Box);
        Assert.InRange(box.Y, 100, 145);
        var pixels = new byte[298 * 421 * 4];
        unsafe { fixed (byte* p = pixels) pdf.Render(0, (nint)p, 298, 421, 298 * 4); }
        Assert.Contains(pixels, p => p < 128);
        Assert.Equal(255, pixels[0]);
        Assert.Throws<DeviceRepo.Core.DeviceRepoException>(() => new PdfDocument("%PDF- nothing"u8.ToArray()));
    }

    [Fact]
    public async Task The_mirror_is_off_until_it_is_turned_on_and_then_follows_changes()
    {
        using var state = AppState.Open(Path.Combine(_folder.Path, "app"));
        var folder = Directory.CreateDirectory(Path.Combine(_folder.Path, "mirror")).FullName;
        state.Repository.Import([Samples.GsdFile()], new ImportOptions());
        Assert.False(state.Settings.Mirror.Enabled);
        Assert.Null(await state.UpdateMirrorAsync());
        await Assert.ThrowsAsync<DeviceRepo.Core.DeviceRepoException>(() => state.SetMirrorAsync(new MirrorOptions { Enabled = true, Folders = new() { ["GSD"] = state.Repository.Folder } }));

        Assert.Equal(1, (await state.SetMirrorAsync(new MirrorOptions { Enabled = true, Folders = new() { ["GSD"] = folder, ["EDS"] = folder } }))!.Written);
        state.Repository.Import([Samples.Eds()], new ImportOptions()); // copied by itself, a moment later
        for (var i = 0; i < 100 && !File.Exists(Path.Combine(folder, "drive.eds")); i++) await Task.Delay(100);
        Assert.True(File.Exists(Path.Combine(folder, "drive.eds")));

        await state.SetMirrorAsync(state.Settings.Mirror with { Enabled = false });
        Assert.Equal(2, Directory.EnumerateFiles(folder).Count());
        using var again = AppState.Open(Path.Combine(_folder.Path, "app"));
        Assert.Equal((false, folder), (again.Settings.Mirror.Enabled, again.Settings.Mirror.Folders["GSD"]));
    }

    [Fact]
    public Task A_closed_window_no_longer_follows_the_library() => Session.Dispatch(() =>
    {
        var folder = new TempFolder();
        var state = AppState.Open(folder.Path);
        var window = new MainWindow(state);
        window.Show(); Dispatcher.UIThread.RunJobs(); window.Close();
        // A sync that still runs reports its state, and what that starts comes after the library is gone.
        state.Save(state.Settings with { SlimMenu = true });
        state.Dispose(); folder.Dispose();
        Dispatcher.UIThread.RunJobs();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task A_plc_project_becomes_a_project() => Session.Dispatch(async () =>
    {
        using var state = AppState.Open(_folder.Path);
        state.Repository.Import([Samples.Eds()], new());
        var window = new MainWindow(state) { Width = 1200, Height = 800 };
        window.Show(); await Settle();
        var making = Dialogs.FromPlc(window, "Line.L5X", state.Repository.ReadPlcProject(PlcSamples.Logix())); await Settle();
        var dialog = window.OwnedWindows.Single();
        Assert.Equal([true, false], dialog.GetVisualDescendants().OfType<CheckBox>().Select(t => t.IsChecked)); // The second one is for another revision.
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Create project").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var project = await making;
        Assert.Equal("Line_4", project!.Name);
        Assert.Equal("Fan_1 (192.0.2.10), Fan_2 (192.0.2.11, inhibited)", Assert.Single(state.Repository.GetProject(project.Id, state.Viewer).Files).Item.Note);
        window.Close();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task Editing_and_adding_files_work_through_the_window() => Session.Dispatch(async () =>
    {
        using var state = AppState.Open(_folder.Path);
        var window = new MainWindow(state) { Width = 1200, Height = 800 };
        window.Show(); await Settle();
        window.Show("add", () => new AddView(window, [Samples.GsdFile(), Samples.Eds()])); await Settle();
        Click("Add to library"); await Settle();
        Assert.Equal(2, state.Repository.Search(new()).Total);

        var id = state.Repository.Search(new() { Formats = ["GSD"] }).Items[0].Id;
        window.ShowDevice(id); await Settle();
        Click("Edit"); await Settle();
        window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single().AppendText("; typed\r\n");
        Click("Save as new revision"); await Settle();
        Assert.Single(state.Repository.GetDevice(id).Lines[0].Revisions); // refused: no note
        window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText == "What did you change?").Text = "Typed a line";
        Click("Save as new revision"); await Settle();
        Assert.Equal(2, state.Repository.GetDevice(id).Lines[0].Revisions.Count);

        // The first edit is 1.0. The vendor's file stays the current one and the first in the list, and who edits it again is told. From then on the window asks whether the change is a major one.
        Click("Edit"); await Settle();
        window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single().AppendText("; more\r\n");
        window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText == "What did you change?").Text = "More";
        window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsEffectivelyVisible && c.ItemCount == 2).SelectedIndex = 1;
        Click("Save as new revision"); await Settle();
        var line = state.Repository.GetDevice(id).Lines[0];
        Assert.Equal([null, "2.0", "1.0"], line.Revisions.Select(r => r.CommunityVersion));
        Assert.Equal((line.Revisions[0].Id, false), (line.CurrentId, line.Conflict));

        // A project gets the vendor's file, unless another version is chosen.
        var project = state.Repository.CreateProject(new() { Name = "Line 4" }, state.Viewer).Id;
        foreach (var (pick, version) in new[] { (0, null), (1, "2.0") })
        {
            window.ShowDevice(id); await Settle();
            Click("Add to project"); await Settle();
            var dialog = window.OwnedWindows.Single(); Shot(dialog, "add-version");
            // All versions, the vendor's one, its file and two community variants. Only the file is ticked at first.
            var ticks = dialog.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.Equal([null, null, true, false, false], ticks.Select(t => t.IsChecked));
            if (pick == 1)
            {
                void Tick(int i) => ticks[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Tick(0); Assert.All(ticks, t => Assert.True(t.IsChecked)); // a part becomes all
                Tick(1); Assert.All(ticks, t => Assert.False(t.IsChecked));
                Press("Add"); await Settle(); Assert.True(dialog.IsVisible); // refused: nothing is ticked
                ticks[3].IsChecked = true; Tick(3);
            }
            Press("Add"); await Settle();
            void Press(string label) => dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains(version, state.Repository.GetProject(project, state.Viewer).Files.Select(f => f.Revision!.CommunityVersion));
            Assert.Equal(pick + 1, state.Repository.GetProject(project, state.Viewer).Files.Count);
        }
        Click("Export"); await Settle();
        var export = window.OwnedWindows.Single(); Shot(export, "export-version"); AssertFits(export, "export");
        Assert.Equal(5, export.GetVisualDescendants().OfType<CheckBox>().Count(c => c.IsEffectivelyVisible));
        export.Close();

        // The basket takes the current files of a device or one version, and forgets what is not in the library any more.
        var drive = state.Repository.Search(new() { Formats = ["EDS"] }).Items[0].Id;
        window.Open("basket"); await Settle(); Shot(window, "basket-empty");
        BasketView.Add(window, [drive]); BasketView.Add(window, [drive, id]); BasketView.AddVersion(window, line.Revisions[1]);
        Assert.Equal([null, 2], new[] { drive, id }.Select(d => state.Settings.Basket[d]?.Count));
        window.Open("basket"); await Settle(); Shot(window, "basket"); AssertFits(window, "basket");
        Click("Export"); await Settle(); Shot(window.OwnedWindows.Single(), "basket-export"); window.OwnedWindows.Single().Close();
        Click("Versions"); await Settle();
        Assert.Equal([null, null, true, true, false], window.OwnedWindows.Single().GetVisualDescendants().OfType<CheckBox>().Select(t => t.IsChecked)); window.OwnedWindows.Single().Close();
        state.Repository.DeleteRevision(line.Revisions[1].Id, "pat"); state.Repository.SetDeviceDeleted(drive, true, "pat");
        window.Open("basket"); await Settle();
        Assert.Equal([line.Revisions[0].Id], Assert.Single(state.Settings.Basket).Value!);
        state.Repository.SetDeviceDeleted(drive, false, "pat");

        window.Open("browse"); await Settle();
        window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText!.StartsWith("Vendor, model")).Text = "drive";
        await Task.Delay(300); await Settle();
        Assert.Equal("EDS", Assert.Single(window.GetVisualDescendants().OfType<DataGrid>().Single().ItemsSource.Cast<DeviceSummary>()).Format);
        window.Close();
        return true;

        void Click(string label) => window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Label(b) == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static string? Label(Button b) => (b.Content as TextBlock)?.Text ?? ((b.Content as Panel)?.Children.LastOrDefault() as TextBlock)?.Text;
    }, CancellationToken.None);

    [Fact]
    public Task The_list_has_a_tag_for_each_source_of_a_device() => Session.Dispatch(async () =>
    {
        using var state = AppState.Open(_folder.Path);
        var repo = state.Repository;
        repo.Import([Samples.GsdFile(), Samples.GsdFile("EXWO0ABC.gsg", extra: "; de"), Samples.GsdFile("EXWO0ABC.gsf", extra: "; fr"), Samples.Eds()], new());
        var lines = repo.GetDevice(repo.Search(new() { Formats = ["GSD"] }).Items[0].Id).Lines;
        repo.SetTrust([lines[0].CurrentId], TrustStates.Vendor, null, "pat", false);
        repo.SetTrust(lines.Skip(1).Select(l => l.CurrentId), TrustStates.Draft, null, "pat", false);

        var window = new MainWindow(state) { Width = 1280, Height = 800 };
        window.Show(); await Settle(); Shot(window, "browse-sources");
        var rows = window.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible).ToDictionary(r => ((DeviceSummary)r.DataContext!).Format);
        // The least trusted first, and two files with the same source share a tag.
        Assert.Equal([TrustStates.Label(TrustStates.Draft), TrustStates.Label(TrustStates.Vendor)], Tags(rows["GSD"]).Select(Label));
        Assert.Equal([TrustStates.Label(TrustStates.Unverified)], Tags(rows["EDS"]).Select(Label));
        Assert.InRange(rows["EDS"].Bounds.Height, 44, 46);
        foreach (var tag in Tags(rows["GSD"]))
        {
            var top = tag.TranslatePoint(default, rows["GSD"])!.Value.Y;
            Assert.True(top >= 0 && top + tag.Bounds.Height <= rows["GSD"].Bounds.Height, $"'{Label(tag)}' is cut off.");
        }
        window.Close();
        return true;

        static List<Border> Tags(DataGridRow row) => [.. row.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("trust"))];
        static string? Label(Border tag) => tag.GetVisualDescendants().OfType<TextBlock>().Single().Text;
    }, CancellationToken.None);
}
