using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

internal sealed class BrowseView : UserControl, IRefreshable
{
    private readonly MainWindow _main;
    private readonly TextBox _search = Input(hint: "Vendor, model, ident, order or file name");
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly WrapPanel _chips = new() { ItemSpacing = 6, LineSpacing = 4 }, _actions = new() { ItemSpacing = 8, LineSpacing = 6 };
    private readonly StackPanel _filters = new() { Margin = new Thickness(6, 6, 12, 24) };
    private readonly Border _side, _detail;
    private readonly DataGrid _grid;
    private readonly ContentControl _middle = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _count = Text("", "muted small");
    private readonly HashSet<string> _picked = [], _open = ["File type", "Vendor", "Device type"];
    private readonly DispatcherTimer _typing;
    private DeviceQuery _query = new() { Limit = 5000 };
    private string? _selected;
    private string _vendorText = "";
    private int _load;
    private bool _openNarrow;
    private const double Narrow = 640;

    private static readonly (string Label, Func<DeviceQuery, List<string>> Get, Func<DeviceQuery, List<string>, DeviceQuery> Set, Func<Facets, List<Facet>> Values)[] Groups =
    [
        ("File type", q => q.Formats, (q, v) => q with { Formats = v }, f => f.Formats), ("Vendor", q => q.Vendors, (q, v) => q with { Vendors = v }, f => f.Vendors),
        ("Device type", q => q.Categories, (q, v) => q with { Categories = v }, f => f.Categories), ("Network", q => q.Networks, (q, v) => q with { Networks = v }, f => f.Networks),
        ("Language", q => q.Languages, (q, v) => q with { Languages = v }, f => f.Languages), ("Source", q => q.Trust, (q, v) => q with { Trust = v }, f => f.Trust),
    ];

    public BrowseView(MainWindow main)
    {
        _main = main;
        _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _typing.Tick += (_, _) => { _typing.Stop(); Change(_query with { Text = _search.Text }); };
        _search.TextChanged += (_, _) => { _typing.Stop(); _typing.Start(); };
        _search.KeyDown += (_, e) => { if (e.Key == Key.Escape) _search.Text = ""; if (e.Key == Key.Down) _grid?.Focus(); };
        _search.InnerLeftContent = new Border { Padding = new Thickness(9, 0, 0, 0), Child = Icon("search") };
        _search.MinWidth = 200; _search.MaxWidth = 460;

        _grid = new DataGrid { SelectionMode = DataGridSelectionMode.Single, AutoGenerateColumns = false };
        _grid.Columns.Add(Column("", 40, d => { var box = new CheckBox { IsChecked = _picked.Contains(d.Id), HorizontalAlignment = HorizontalAlignment.Center }; Avalonia.Automation.AutomationProperties.SetName(box, "Select " + Name(d)); box.IsCheckedChanged += (_, _) => { if (box.IsChecked == true) _picked.Add(d.Id); else _picked.Remove(d.Id); DrawActions(); }; return box; }));
        _grid.Columns.Add(Column("", 38, d => Picture(_main.Pictures, d.PictureSha, 26)));
        _grid.Columns.Add(Column("Vendor", -1.3, d => Cell(d.Vendor), d => d.Vendor));
        _grid.Columns.Add(Column("Model", -2, Model, d => Name(d)));
        _grid.Columns.Add(Column("Ident", 104, d => Cell(d.Ident, "mono"), d => d.Ident));
        _grid.Columns.Add(Column("Format", 104, d => { var t = Pill(d.Format); t.Margin = new Thickness(8, 0); return t; }, d => d.Format));
        _grid.Columns.Add(Column("Device type", 112, d => Cell(d.Category), d => d.Category));
        _grid.Columns.Add(Column("Network", 122, d => Cell(d.Network), d => d.Network));
        _grid.Columns.Add(Column("Source", 158, d => { var t = TrustTags(d.Trust); t.Margin = new Thickness(8, 4); return t; }, d => (d.Trust.Count == 0 ? 0 : TrustStates.Rank(d.Trust[0])).ToString()));
        _grid.Columns.Add(Column("Changed", 100, d => Cell(d.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd"), "muted small"), d => d.UpdatedAt.ToString("O")));
        _grid.Columns.Add(Column("State", 150, d => { var r = Row(4, d.Conflict ? Tag("Conflict", "bad") : null, d.Modified ? Tag("Edited") : null, d.Unsynced && _main.State.Settings.Server is not null ? Tag("Not sent") : null, d.Offline && _main.State.ChoosesOffline ? Kept() : null); r.Margin = new Thickness(6, 0); return r; }));
        _grid.SelectionChanged += (_, _) => { if (_grid.SelectedItem is DeviceSummary d && d.Id != _selected) { _selected = d.Id; DrawDetail(); } };
        _grid.DoubleTapped += (_, e) => { if (e.Source is Visual v && v.FindAncestorOfType<DataGridRow>() is not null) OpenSelected(); };
        _grid.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } if (e.Key == Key.Space && _selected is not null) { if (!_picked.Remove(_selected)) _picked.Add(_selected); Refresh(); e.Handled = true; } }, RoutingStrategies.Tunnel);

        _side = new Border { Width = 230, BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { Content = _filters, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, IsVisible = !main.State.Settings.HideFilters };
        _side[!Border.BackgroundProperty] = Resource("Nav"); _side[!Border.BorderBrushProperty] = Resource("Line");
        _detail = new Border { Width = 330, BorderThickness = new Thickness(1, 0, 0, 0), IsVisible = false };
        _detail[!Border.BackgroundProperty] = Resource("Surface"); _detail[!Border.BorderBrushProperty] = Resource("Line");

        var bar = Line(Head(Wrap(_search, Ui.Button("Filters", () => { 
            // In a narrow window the filters open only for now, and the choice for wide windows stays as it was.
            if (Bounds.Width < Narrow) _openNarrow = !_openNarrow; else main.State.Save(main.State.Settings with { HideFilters = _side.IsVisible });
            Fit();
        }, "filter"), _chips), _actions), new Thickness(14, 10, 14, 9), 0);
        var tabs = Line(new ScrollViewer { Content = _tabs, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto }, new Thickness(14, 0, 14, 10));
        var foot = new Border { Child = _count, Padding = new Thickness(14, 5) };
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(tabs, Dock.Top); DockPanel.SetDock(_side, Dock.Left); DockPanel.SetDock(_detail, Dock.Right); DockPanel.SetDock(foot, Dock.Bottom);
        Content = new DockPanel { Children = { bar, tabs, _side, _detail, foot, _middle } };
        SizeChanged += (_, _) => Fit();
        AcceptFiles(this, files => { _main.Show("add", () => new AddView(_main, files)); return Task.CompletedTask; });

        static Border Line(Control child, Thickness padding, double edge = 1) { var b = new Border { Child = child, Padding = padding, BorderThickness = new Thickness(0, 0, 0, edge) }; b[!Border.BorderBrushProperty] = Resource("Line"); return b; }
        static Control Kept() { var i = Icon("offline"); i[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = Resource("Accent"); var b = new Border { Background = Avalonia.Media.Brushes.Transparent, Child = i }; ToolTip.SetTip(b, "Kept on this computer"); return b; }
        static Control Model(DeviceSummary d)
        {
            var name = Text(Name(d)); name.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            var cell = Col(0, name, Text(d.Vendor ?? "Unknown vendor", "muted small vendor"));
            cell.Margin = new Thickness(8, 0); cell.VerticalAlignment = VerticalAlignment.Center; ToolTip.SetTip(cell, Join(" ", d.Vendor, Name(d)));
            return cell;
        }
        static Control Cell(string? text, string classes = "") { var t = Text(text, classes); t.Margin = new Thickness(8, 0); if (text is { Length: > 14 }) ToolTip.SetTip(t, text); return t; }
    }

    private static DataGridTemplateColumn Column(string header, double width, Func<DeviceSummary, Control> cell, Func<DeviceSummary, string?>? sort = null) => new()
    {
        Header = header, Width = width > 0 ? new DataGridLength(width) : new DataGridLength(-width, DataGridLengthUnitType.Star), MinWidth = width > 0 ? Math.Min(width, 40) : 90,
        CellTemplate = new FuncDataTemplate<DeviceSummary>((d, _) => d is null ? null : cell(d)), CanUserSort = sort is not null, CanUserResize = width is < 0 or > 60,
        CustomSortComparer = sort is null ? null : Comparer<object>.Create((a, b) => Compare(sort((DeviceSummary)a), sort((DeviceSummary)b))),
    };
    /// <summary>Devices without a value go last.</summary>
    private static int Compare(string? a, string? b) => a is null || b is null ? (a is null ? 1 : 0) - (b is null ? 1 : 0) : StringComparer.OrdinalIgnoreCase.Compare(a, b);

    public void FocusSearch() { _search.Focus(); _search.SelectAll(); }
    private void OpenSelected() { if (_selected is not null) _main.ShowDevice(_selected); }
    private void Change(DeviceQuery query) { if (query != _query) { _query = query; Refresh(); } }

    /// <summary>In a narrow window the list needs the room more than the details do.</summary>
    private void Fit()
    {
        if (Bounds.Width >= Narrow) _openNarrow = false;
        _side.IsVisible = Bounds.Width < Narrow ? _openNarrow : !_main.State.Settings.HideFilters;
        _search.Width = Math.Clamp(Bounds.Width - 140, 200, 460);
        _detail.IsVisible = _selected is not null && Bounds.Width > 900;
        _detail.Width = Math.Clamp(Bounds.Width * 0.24, 330, 480);
        var room = Bounds.Width - (_side.IsVisible ? 230 : 0) - (_detail.IsVisible ? _detail.Width : 0);
        foreach (var (column, need) in new[] { ("Changed", 1240), ("Device type", 1120), ("Network", 760), ("State", 640), ("Source", 540) })
            _grid.Columns.First(c => (string)c.Header! == column).IsVisible = room > need;
        // Too narrow for two columns of names, so the vendor goes below the model.
        var compact = room < 1000;
        _grid.Classes.Set("compact", compact);
        _grid.Columns.First(c => (string)c.Header! == "Vendor").IsVisible = !compact;
    }

    public async void Refresh()
    {
        var mine = ++_load;
        var query = _query;
        var repo = _main.State.Repository;
        var (page, facets) = await Task.Run(() => (repo.Search(query), repo.GetFacets(query)));
        if (mine != _load) return;
        if (_selected is not null && page.Items.All(d => d.Id != _selected)) _selected = null;
        var keep = _selected;
        _grid.ItemsSource = page.Items;
        _grid.SelectedItem = page.Items.FirstOrDefault(d => d.Id == keep);
        _middle.Content = page.Total > 0 ? _grid : HasFilter ? Empty("Nothing matches this search.", Ui.Button("Show everything", ClearAll))
            : Empty(_main.State.Settings.Server is null ? "The library is empty. Add device files, or connect to a server to fetch its library." : "The library is empty.", Ui.Button("Add files", () => _main.Open("add"), "add", "primary"));
        DrawTabs(facets); DrawFilters(facets); DrawDetail(); DrawActions();
        _count.Text = page.Items.Count < page.Total ? $"{page.Items.Count:N0} of {Plural(page.Total, "device")}. Search or filter to see the others." : Plural(page.Total, "device");
    }

    private bool HasFilter => !string.IsNullOrWhiteSpace(_query.Text) || _query.ModifiedOnly || _query.ConflictsOnly || _query.WithPicture || _query.WithDocument || _query.OfflineOnly || _query.DeletedOnly || Groups.Any(g => g.Get(_query).Count > 0);
    private void ClearAll() { _search.Text = ""; _query = new() { Limit = 5000 }; Refresh(); }

    private void DrawTabs(Facets facets)
    {
        _tabs.Children.Clear();
        void Tab(string label, int count, bool on, List<string> formats, string? tip)
        {
            var b = new Button { Classes = { "tab" }, Content = Row(6, formats is [var code] ? FormatIcon(code) : null, Text(label), Text(count.ToString("N0"), "muted small")) };
            b.Classes.Set("on", on);
            if (tip is not null) ToolTip.SetTip(b, tip);
            b.Click += (_, _) => Change(_query with { Formats = formats });
            _tabs.Children.Add(b);
        }
        Tab("All", facets.Formats.Sum(f => f.Count), _query.Formats.Count == 0, [], null);
        foreach (var f in facets.Formats) Tab(f.Value, f.Count, _query.Formats is [var only] && only == f.Value, [f.Value], FormatCodes.All.FirstOrDefault(x => x.Code == f.Value).Description);
    }

    private void DrawFilters(Facets facets)
    {
        _filters.Children.Clear(); _chips.Children.Clear();
        foreach (var (label, get, set, values) in Groups)
        {
            var chosen = get(_query);
            var list = values(facets);
            list.AddRange(chosen.Where(c => list.All(f => !Same(f.Value, c))).Select(c => new Facet(c, 0)).ToList());
            if (list.Count == 0) continue;
            string Show(string v) => label switch { "Language" => Language(v), "Source" => TrustStates.Label(v), _ => v };
            void Toggle(string value, bool on) => Change(set(_query, on ? [.. get(_query), value] : [.. get(_query).Where(v => !Same(v, value))]));
            var options = list.Select(f => (f.Value, Box: Option(Show(f.Value), f.Count, chosen.Any(c => Same(c, f.Value)), on => Toggle(f.Value, on)))).ToList();
            var panel = Col(0, [.. options.Select(o => (Control)o.Box)]);
            Control body = list.Count > 9 ? new ScrollViewer { MaxHeight = 230, Content = panel } : panel;
            if (label == "Vendor" && list.Count > 8)
            {
                var find = Input(_vendorText, "Find a vendor");
                void Narrow() { _vendorText = find.Text ?? ""; foreach (var o in options) o.Box.IsVisible = o.Value.Contains(_vendorText, StringComparison.OrdinalIgnoreCase); }
                find.TextChanged += (_, _) => Narrow(); Narrow();
                body = Col(6, find, body);
            }
            _filters.Children.Add(Section(label, body, _open.Contains(label) || chosen.Count > 0));
            foreach (var c in chosen) Chip(Show(c), () => Toggle(c, false));
        }
        var states = Col(0,
            Option("Has a conflict", facets.Conflicts, _query.ConflictsOnly, on => Change(_query with { ConflictsOnly = on })), Option("Edited here", facets.Modified, _query.ModifiedOnly, on => Change(_query with { ModifiedOnly = on })),
            Option("Has a picture", facets.WithPicture, _query.WithPicture, on => Change(_query with { WithPicture = on })), Option("Has a manual or link", facets.WithDocument, _query.WithDocument, on => Change(_query with { WithDocument = on })),
            _main.State.ChoosesOffline ? Option("Kept offline", facets.Offline, _query.OfflineOnly, on => Change(_query with { OfflineOnly = on })) : null, _main.State.RestoresAnything ? Option("Deleted", null, _query.DeletedOnly, on => Change(_query with { DeletedOnly = on })) : null);
        _filters.Children.Add(Section("State", states, true));
        if (_query.ConflictsOnly) Chip("Has a conflict", () => Change(_query with { ConflictsOnly = false }));
        if (_query.ModifiedOnly) Chip("Edited here", () => Change(_query with { ModifiedOnly = false }));
        if (_query.WithPicture) Chip("Has a picture", () => Change(_query with { WithPicture = false }));
        if (_query.WithDocument) Chip("Has a manual or link", () => Change(_query with { WithDocument = false }));
        if (_query.OfflineOnly) Chip("Kept offline", () => Change(_query with { OfflineOnly = false }));
        if (_query.DeletedOnly) Chip("Deleted", () => Change(_query with { DeletedOnly = false }));
        if (_chips.Children.Count > 1) _chips.Children.Add(Ui.Button("Clear all", ClearAll, null, "link"));

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        void Chip(string text, Action remove) { var b = Ui.Button(text, remove, "close", "", "Remove this filter"); b.MinHeight = 26; b.Padding = new Thickness(8, 0); b[!BackgroundProperty] = Resource("Tint"); b[!ForegroundProperty] = Resource("TintText"); _chips.Children.Add(b); }
        CheckBox Option(string text, int? count, bool on, Action<bool> set)
        {
            var line = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Text(text), Text(count?.ToString("N0"), "muted small") } };
            Grid.SetColumn(line.Children[1], 1);
            var box = new CheckBox { Content = line, IsChecked = on, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 8, 0) };
            ToolTip.SetTip(box, text); Avalonia.Automation.AutomationProperties.SetName(box, text);
            box.IsCheckedChanged += (_, _) => set(box.IsChecked == true);
            return box;
        }
        Expander Section(string header, Control body, bool open)
        {
            var e = new Expander { Header = header, Content = body, IsExpanded = open };
            e.Expanded += (_, _) => _open.Add(header); e.Collapsed += (_, _) => _open.Remove(header);
            return e;
        }
    }

    private string Names(List<string> ids)
    {
        var names = ids.Take(8).Select(id => _main.State.Repository.GetDevice(id).Device).Select(d => Join(" ", d.Vendor, Name(d)));
        return string.Join(", ", names) + (ids.Count > 8 ? $" and {ids.Count - 8} more" : "");
    }

    private void DrawActions()
    {
        _actions.Children.Clear();
        var state = _main.State;
        if (_picked.Count == 0)
        {
            _actions.Children.Add(Ui.Button("Export result", () => Dialogs.Export(_main, state.Repository.Search(_query).Items.Select(d => d.Id).ToList()), "export"));
            if (state.ChoosesOffline && HasFilter && !_query.DeletedOnly) _actions.Children.Add(Ui.Button("Keep offline", () => { var all = state.Repository.Search(_query).Items.Select(d => d.Id).ToList(); return Dialogs.KeepOffline(_main, all, $"the {Plural(all.Count, "device")} in this result"); }, "offline", tip: "Keep the files of every device in this result on this computer"));
            _actions.Children.Add(Ui.Button("Add files", () => _main.Open("add"), "add"));
            return;
        }
        var ids = _picked.ToList();
        var shown = (_grid.ItemsSource?.Cast<DeviceSummary>() ?? []).Select(d => d.Id).ToHashSet();
        var hidden = ids.Count(id => !shown.Contains(id));
        _actions.Children.Add(Text($"{ids.Count} selected{(hidden > 0 ? $", {hidden} not shown" : "")}", "muted"));
        _actions.Children.Add(Ui.Button("Export", () => Dialogs.Export(_main, ids), "export"));
        _actions.Children.Add(Ui.Button("Add to basket", () => BasketView.Add(_main, ids), "basket", tip: "Collect devices from several searches, and export them together"));
        _actions.Children.Add(Ui.Button("Add to project", () => Dialogs.AddToProject(_main, ids, []), "project"));
        if (!_query.DeletedOnly) _actions.Children.Add(Ui.Button("Source", async () => { if (await TrustDialogs.Set(this, state, "", null, true, (s, n) => state.Repository.SetDeviceTrust(ids, s, n, state.Author, state.MayVerify))) Refresh(); }, "verified", tip: "Say where the current files of these devices come from"));
        if (state.ChoosesOffline) _actions.Children.Add(Ui.Button("Keep offline", () => Dialogs.KeepOffline(_main, ids, Plural(ids.Count, "device")), "offline"));
        _actions.Children.Add(_query.DeletedOnly
            ? Ui.Button("Put back", () => { foreach (var id in ids) state.Repository.SetDeviceDeleted(id, false, state.Author); _picked.Clear(); Refresh(); })
            : Ui.Button("Delete", async () =>
            {
                if (!await Dialogs.Confirm(this, "Delete these devices?", $"{Names(ids)}. {(hidden > 0 ? $"{hidden} of these {ids.Count} are not in the list you see now. " : "")}They will leave the library here{(state.Settings.Server is null ? "" : " and, after a sync, everywhere else")}. You can restore them from the recycle bin.", "Delete")) return;
                foreach (var id in ids) state.Repository.SetDeviceDeleted(id, true, state.Author);
                _picked.Clear(); Refresh();
            }, "trash", "danger"));
        _actions.Children.Add(Ui.Button("Clear", () => { _picked.Clear(); Refresh(); }, null, "plain"));
    }

    private void DrawDetail()
    {
        Fit();
        if (_selected is null) return;
        var detail = _main.State.Repository.GetDevice(_selected);
        var (d, lines, pictures, documents) = detail;
        var picture = pictures.FirstOrDefault(p => p.Sha256 is not null)?.Sha256;
        var rows = lines.Select(l =>
        {
            var r = l.Revisions.First(x => x.Id == l.CurrentId);
            return (Control)Head(Col(0, Text(r.FileName, "mono", true), Text(Join(", ", Language(l.Language), r.VendorRevision, Community(r), Plural(l.Revisions.Count, "revision")), "muted small", true), TrustTag(detail.Trust[r.Id].State)),
                Ui.Button(null, () => Dialogs.SaveRevision(_main, r), "export", "plain", "Save " + r.FileName));
        }).ToArray();
        var column = Col(12, Head(Text(Name(d), "h2", true), Ui.Button(null, () => { _selected = null; _grid.SelectedItem = null; Fit(); }, "close", "plain", "Close")), picture is null ? null : Picture(_main.Pictures, picture, 110),
            Block(2, [("Vendor", d.Vendor, "wide"), ("Model", d.Model, "wide"), ("Ident number", d.Ident, "mono"), ("Format", d.Format, "format"), ("Device type", d.Category, ""), ("Network", d.Network, ""), .. d.Notes is null ? Array.Empty<(string, string?, string)>() : [("Notes", d.Notes, "wide")]]),
            Text(Plural(lines.Count, "current file"), "h2"), Col(8, rows), Attached("Manuals and documents", documents.Where(a => a.Url is null)), Attached("Links", documents.Where(a => a.Url is not null)), Wrap(Ui.Button("Open device", OpenSelected, "open"), Ui.Button("Add to basket", () => BasketView.Add(_main, [d.Id]), "basket"), Ui.Button("Add to project", () => Dialogs.AddToProject(_main, [d.Id], []), "project"), _main.State.ChoosesOffline ? Ui.Button(_main.State.Repository.GetOffline(d.Id) is null ? "Keep offline" : "Kept offline", () => Dialogs.KeepOffline(_main, [d.Id], Name(d)), "offline") : null));
        column.Margin = new Thickness(14);
        _detail.Child = new ScrollViewer { Content = column };

        Control? Attached(string title, IEnumerable<Attachment> list)
        {
            var names = list.Select(a => { var b = Ui.Button(a.Caption ?? a.Url ?? a.FileName, () => _main.OpenDocument(a), null, "link"); b.HorizontalAlignment = HorizontalAlignment.Left; return (Control)b; }).ToArray();
            return names.Length == 0 ? null : Col(12, Text(title, "h2"), Col(4, names));
        }
    }
}
