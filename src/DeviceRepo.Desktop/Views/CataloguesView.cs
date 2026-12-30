using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>Searches catalogues on other servers and copies from them. They are apart from the server that the app syncs with, and need no account.</summary>
internal sealed class CataloguesView : UserControl
{
    private const int PageSize = 50;
    private readonly MainWindow _main;
    private readonly StackPanel _found = new() { Spacing = 10 }, _lines = new();
    private readonly TextBox _text = Input(hint: "Vendor, model, ident number or file name");
    private Catalogue? _from;
    private CancellationTokenSource? _asking;
    private Repository Repo => _main.State.Repository;

    public CataloguesView(MainWindow main)
    {
        _main = main;
        _text.KeyDown += (_, e) => { if (e.Key == Key.Enter) Search(); };
        DetachedFromVisualTree += (_, _) => _asking?.Cancel();
        Build(null);
    }

    private void Build(string? id)
    {
        var all = Repo.GetCatalogues();
        _from = all.FirstOrDefault(c => c.Id == id) ?? all.FirstOrDefault();
        (_text.Parent as Panel)?.Children.Remove(_text); (_found.Parent as Panel)?.Children.Remove(_found);
        var head = Head(Text("Catalogues", "h1"), Ui.Button("Add a catalogue", Add, "add"), _from is null ? null : Ui.Button("Remove", Remove, "trash", "plain"));
        var about = Text("Search a catalogue on another server and copy device files into this library. Each file is checked here again, and keeps a note of where it came from.", "muted", true);
        _found.Children.Clear();
        if (_from is null) { Content = Page(head, about, Panel(null, Empty("No catalogue has been added yet."))); return; }
        var choice = Choice(all.Select(c => (c.Id, c.Name)), _from.Id, chosen => Build(chosen)); choice.HorizontalAlignment = HorizontalAlignment.Stretch;
        Content = Page(head, about, Field("Catalogue", choice), Head(_text, Ui.Button("Search", Search, "search")), _found);
        Search();
    }

    private async Task Add()
    {
        var address = Input(hint: "https://example.com/repo");
        Catalogue? made = null;
        await Dialogs.Form(this, "Add a catalogue", Col(10, Field("Address", address), Text("You need no account. The app does not send it anything from your library.", "muted small", true)), "Add", async () =>
        {
            var url = CatalogueClient.Address(address.Text);
            string? certificate = null;
            try { await Check(url, null); }
            catch (UntrustedCertificateException ex)
            {
                if (!await Dialogs.TrustCertificate(this, ex)) throw new DeviceRepoException("The catalogue was not added.");
                await Check(url, certificate = ex.Fingerprint);
            }
            made = Repo.AddCatalogue(url, certificate, _main.State.Author);
        });
        if (made is not null) Build(made.Id);

        static async Task Check(string url, string? certificate) { using var client = new CatalogueClient(new Catalogue("", url, certificate)); await client.CheckAsync(); }
    }

    private async Task Remove()
    {
        if (!await Dialogs.Confirm(this, "Remove this catalogue?", $"{_from!.Name} will not be searched any more. Files that were copied from it stay.", "Remove")) return;
        Repo.RemoveCatalogue(_from.Id, _main.State.Author);
        Build(null);
    }

    private async void Search()
    {
        _asking?.Cancel();
        var asking = _asking = new CancellationTokenSource();
        _found.Children.Clear(); _lines.Children.Clear();
        _found.Children.Add(Text($"Asking {_from!.Name}", "muted"));
        try { await Load(_from, _text.Text, asking.Token); }
        catch (OperationCanceledException) { }
        catch (DeviceRepoException ex) { if (!asking.IsCancellationRequested) { _found.Children.Clear(); _found.Children.Add(Note("error", ex.Message)); } }
    }

    private async Task Load(Catalogue from, string? text, CancellationToken stop)
    {
        using var client = new CatalogueClient(from);
        var page = await client.SearchAsync(text, _lines.Children.Count, PageSize, stop);
        stop.ThrowIfCancellationRequested();
        var here = Repo.HasDevices(page.Items.Select(d => d.Id));
        foreach (var d in page.Items) _lines.Children.Add(Line(from, d, here.Contains(d.Id) ? d.Id : null));
        _found.Children.Clear();
        if (_lines.Children.Count == 0) { _found.Children.Add(Panel(null, Empty("Nothing was found."))); return; }
        (_lines.Parent as Border)?.SetValue(Border.ChildProperty, null);
        (_lines.Parent as Panel)?.Children.Remove(_lines);
        _found.Children.Add(Text(Plural(page.Total, "device"), "h2"));
        _found.Children.Add(_lines);
        if (page.Items.Count > 0 && _lines.Children.Count < page.Total) _found.Children.Add(Ui.Button("Show more", () => Load(from, text, stop)));
    }

    /// <param name="local">The ID of the device in this library, or null if it is not there.</param>
    private Border Line(Catalogue from, DeviceSummary d, string? local)
    {
        var row = new Border { Padding = new Thickness(14, 8, 10, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
        row[!Border.BorderBrushProperty] = Resource("Line");
        void Draw() => row.Child = Head(Col(3, Text(Name(d), wrap: true), Text(Join("  ·  ", d.Vendor, d.Ident), "muted small", true), Wrap([Pill(d.Format), .. d.Trust.Select(TrustTag)])),
            local is null ? null : Ui.Button("Open", () => _main.ShowDevice(local), null, "plain"), Ui.Button(local is null ? "Copy" : "Copy again", Copy, null, local is null ? "" : "plain"));
        async Task Copy()
        {
            var extras = new CheckBox { Content = "Also copy pictures and manuals", IsChecked = true };
            CopyReport? done = null;
            await Dialogs.Form(this, "Copy to the library", Col(10, Text($"{Name(d)} from {from.Name}.", wrap: true), Text("Its current files are copied. A file that is Internal Verified there is Unverified here, until it was checked here.", "muted small", true), extras), "Copy", async () =>
            {
                using var client = new CatalogueClient(from);
                var (with, repo, author, admin) = (extras.IsChecked == true, Repo, _main.State.Author, _main.State.RestoresAnything);
                done = await Task.Run(() => client.CopyAsync(repo, d.Id, with, author, admin));
            });
            if (done is null) return;
            var fresh = done.Files.Count(f => f.Status is not (ImportStatus.Failed or ImportStatus.Skipped or ImportStatus.Duplicate));
            _main.Toast(fresh + done.Extras == 0 ? "The library already had everything." : $"Copied {Plural(fresh, "file")}{(done.Extras > 0 ? $" and {Plural(done.Extras, "picture or manual", "pictures and manuals")}" : "")}.");
            foreach (var problem in done.Problems.Take(4)) _main.Toast(problem, true);
            local = done.DeviceId; Draw();
        }
        Draw();
        return row;
    }
}
