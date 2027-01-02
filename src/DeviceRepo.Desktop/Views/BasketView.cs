using Avalonia;
using Avalonia.Controls;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>
/// Devices that someone collects while looking around, to export them together. Each has either the IDs of the chosen files, or null for
/// the current files, whichever those are at the time. It is kept in the settings of this computer and is not synced.
/// </summary>
internal sealed class BasketView : UserControl, IRefreshable
{
    private readonly MainWindow _main;
    public BasketView(MainWindow main) { _main = main; Refresh(); }

    private static Dictionary<string, List<string>?> Load(MainWindow main) => new(main.State.Settings.Basket);
    private static void Save(MainWindow main, Dictionary<string, List<string>?> all) => main.State.Save(main.State.Settings with { Basket = all });

    /// <summary>Adds the current files of these devices. One that is there already stays as it was.</summary>
    public static void Add(MainWindow main, IReadOnlyCollection<string> devices)
    {
        var all = Load(main);
        var added = devices.Count(id => all.TryAdd(id, null));
        var before = devices.Count - added;
        if (added > 0) Save(main, all);
        main.Toast(added == 0 ? devices.Count == 1 ? "This device is already in the basket." : "These devices are already in the basket."
            : $"{Plural(added, "device")} added to the basket.{(before == 0 ? "" : $" {before} {(before == 1 ? "was" : "were")} there already.")}");
    }

    /// <summary>Adds one version of a file. What the basket has of the device already stays in it.</summary>
    public static void AddVersion(MainWindow main, Revision r)
    {
        var all = Load(main);
        var had = all.TryGetValue(r.DeviceId, out var chosen) ? chosen ?? Current(main.State.Repository.GetDevice(r.DeviceId)) : [];
        if (had.Contains(r.Id)) { main.Toast("This version is already in the basket."); return; }
        all[r.DeviceId] = [.. had, r.Id];
        Save(main, all);
        main.Toast(had.Count > 0 ? $"Added to the basket, which has {had.Count + 1} versions of this device now." : "This version was added to the basket.");
    }

    private static List<string> Current(DeviceDetail d) => [.. d.Lines.Select(l => l.CurrentId)];

    public void Refresh()
    {
        var (repo, all) = (_main.State.Repository, Load(_main));
        var gone = 0;
        var shown = new List<DeviceDetail>();
        foreach (var (id, chosen) in all.ToList())
        {
            var device = repo.HasDevice(id) ? repo.GetDevice(id) : null;
            var left = device is null ? null : chosen?.Where(device.Lines.SelectMany(l => l.Revisions).Select(r => r.Id).Contains).ToList();
            if (device is null || left is { Count: 0 }) { all.Remove(id); gone++; continue; }
            if (left?.Count < chosen?.Count) { all[id] = left; gone++; }
            shown.Add(device);
        }
        if (gone > 0) Save(_main, all);

        var head = Head(Text("Export basket", "h1"), shown.Count == 0 ? null : Ui.Button("Empty the basket", async () =>
            {
                if (!await Dialogs.Form(this, "Empty the basket?", Text("The devices stay in the library.", wrap: true), "Empty", () => { })) return;
                Save(_main, []); Refresh();
            }), shown.Count == 0 ? null : Ui.Button("Export", () => Dialogs.Export(_main, [.. all.Keys], all), "export", "primary"));
        var note = gone == 0 ? null : Note("warn", "Something in the basket is not in the library any more, so it was taken out. Check what is left before you export.");
        Content = Page(head, note, shown.Count == 0
            ? Panel(null, Empty("Collect devices here while you look around, then export them together. Choose Add to basket in the Library, on the page of a device or beside one version of a file.", Ui.Button("Open the library", () => _main.Open("browse"), "browse")))
            : Panel(Text(Plural(shown.Count, "device"), "h2"), Col(0, [.. shown.Select(Row)])));

        Control Row(DeviceDetail d)
        {
            var chosen = all[d.Device.Id];
            var files = d.Lines.SelectMany(l => l.Revisions.Where(r => chosen?.Contains(r.Id) ?? r.Id == l.CurrentId).Select(r => (Control)Wrap(
                Text((d.Lines.Count > 1 ? Join(", ", l.Variant, Language(l.Language)) + ": " : "") + (Community(r) ?? (r.Origin == Origins.Modified ? "Edited from " + (r.SourceVersion ?? "an unknown version") : VendorVersion(r.SourceVersion))), "muted small", true),
                r.Id == l.CurrentId ? Tag("Current", "current") : null)));
            var open = Ui.Button(Name(d.Device), () => _main.ShowDevice(d.Device.Id), null, "link");
            var row = Head(Col(3, [Wrap(open, Pill(d.Device.Format), Text(d.Device.Vendor ?? "Unknown vendor", "muted small")), .. files]),
                d.Lines.Sum(l => l.Revisions.Count) < 2 ? null : Ui.Button("Versions", async () =>
                {
                    if (await Dialogs.ChooseVersions(_main, d, chosen ?? Current(d)) is not { } ids) return;
                    // The current files again, so later ones take their place as for a device that was just added.
                    all[d.Device.Id] = ids.ToHashSet().SetEquals(Current(d)) ? null : ids;
                    Save(_main, all); Refresh();
                }, tip: "Choose which versions to export"),
                Ui.Button(null, () => { all.Remove(d.Device.Id); Save(_main, all); Refresh(); }, "close", "plain", $"Take {Name(d.Device)} out of the basket"));
            var line = new Border { Padding = new Thickness(14, 9, 10, 9), BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
            line[!Border.BorderBrushProperty] = Resource("Line");
            return line;
        }
    }
}
