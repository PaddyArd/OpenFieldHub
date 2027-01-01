using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using DeviceRepo.Core;
using DeviceRepo.Core.Compare;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

internal sealed class CompareView : UserControl
{
    private readonly MainWindow _main;
    private string? _left, _right;
    private bool _ignore = true;

    public CompareView(MainWindow main, string? left = null, string? right = null) { (_main, _left, _right) = (main, left, right); Draw(); }

    private async void Draw()
    {
        var repo = _main.State.Repository;
        var (a, b) = (_left is null ? null : repo.GetRevision(_left), _right is null ? null : repo.GetRevision(_right));
        var pick = new Grid { ColumnDefinitions = new("*,12,*"), Children = { Side(a, "First file", id => _left = id), Side(b, "Second file", id => _right = id) } };
        Grid.SetColumn(pick.Children[1], 2);
        var top = Col(12, Head(Row(8, _left is not null ? Ui.Button(null, _main.GoBack, "back", "plain", "Back") : null, Text("Compare", "h1"))), pick);
        top.Margin = new Thickness(20, 16, 20, 12);
        DockPanel.SetDock(top, Dock.Top);
        var dock = new DockPanel { Children = { top } };
        Content = dock;
        if (a is null || b is null) { dock.Children.Add(Empty("Choose two files to see what differs between them.")); return; }

        try { await _main.State.FetchAsync([a.Sha256, b.Sha256]); }
        catch (DeviceRepoException ex) { if (Content == dock) dock.Children.Add(Empty(ex.Message)); return; }
        if (Content != dock) return;
        var (one, two, ignore) = (repo.GetContent(a), repo.GetContent(b), _ignore);
        var result = await Task.Run(() => FileComparer.Compare(a.FileName, one, b.FileName, two, ignore));
        var spacing = new CheckBox { Content = "Ignore spacing", IsChecked = _ignore };
        spacing.IsCheckedChanged += (_, _) => { _ignore = spacing.IsChecked == true; Draw(); };
        top.Children.Add(Head(Wrap(result.Identical ? Tag("The files are the same", "ok") : null, result.Added == 0 ? null : Tag(Plural(result.Added, "line") + " added", "ok"), result.Removed == 0 ? null : Tag(Plural(result.Removed, "line") + " removed", "bad"), result.Changed == 0 ? null : Tag(Plural(result.Changed, "line") + " changed", "warn")),
            spacing, Ui.Button("Swap sides", () => { (_left, _right) = (_right, _left); Draw(); })));
        if (result.Note is not null && !result.Identical) top.Children.Add(Note("info", result.Note));
        if (result.Values.Count > 0)
        {
            var table = new Grid { ColumnDefinitions = new("180,*,*"), RowSpacing = 3, ColumnSpacing = 12 };
            foreach (var v in result.Values)
            {
                var row = table.RowDefinitions.Count; table.RowDefinitions.Add(new(GridLength.Auto));
                foreach (var (t, i) in new[] { Text(v.Name, "muted small", true), Text(v.Left ?? "–", "mono", true), Text(v.Right ?? "–", "mono", true) }.Select((t, i) => (t, i))) { Grid.SetRow(t, row); Grid.SetColumn(t, i); table.Children.Add(t); }
            }
            top.Children.Add(Panel(Text("Different details", "h2"), new ScrollViewer { MaxHeight = 170, Content = table }, 12));
        }
        if (result.Rows.Count == 0 || result.Identical) { dock.Children.Add(new Panel()); return; }
        var rows = new System.Collections.ObjectModel.ObservableCollection<object>(Fold(result.Rows));
        var list = new ListBox { Classes = { "diff" }, ItemsSource = rows, SelectionMode = SelectionMode.Toggle };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        list.ItemTemplate = new FuncDataTemplate<object>((item, _) => item switch { CompareRow r => Line(r), List<CompareRow> fold => Folded(fold, rows), _ => null });
        var frame = new Border { Classes = { "panel" }, Child = list, ClipToBounds = true, Margin = new Thickness(20, 0, 20, 16) };
        frame[!Border.BackgroundProperty] = Resource("Input");
        dock.Children.Add(frame);
    }

    /// <summary>Puts long runs of equal lines behind a button.</summary>
    private static IEnumerable<object> Fold(List<CompareRow> rows)
    {
        for (var i = 0; i < rows.Count;)
        {
            var end = i;
            while (end < rows.Count && rows[end].Left.Change == LineChange.Same) end++;
            if (end - i > 12)
            {
                var (from, to) = (i == 0 ? 0 : i + 3, end == rows.Count ? end : end - 3);
                for (var k = i; k < from; k++) yield return rows[k];
                yield return rows.GetRange(from, to - from);
                for (var k = to; k < end; k++) yield return rows[k];
            }
            else for (var k = i; k < end; k++) yield return rows[k];
            for (i = end; i < rows.Count && rows[i].Left.Change != LineChange.Same; i++) yield return rows[i];
        }
    }

    private static Control Folded(List<CompareRow> fold, System.Collections.ObjectModel.ObservableCollection<object> rows)
    {
        var b = Ui.Button($"Show {fold.Count:N0} equal lines", () => { var at = rows.IndexOf(fold); if (at < 0) return; rows.RemoveAt(at); foreach (var r in fold) rows.Insert(at++, r); }, null, "plain");
        b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Center;
        return b;
    }

    private static Control Line(CompareRow row)
    {
        var grid = new Grid { ColumnDefinitions = new("54,*,54,*") };
        void Add(CompareSide s, int column, string strong)
        {
            var number = Text(s.Number?.ToString(), "mono muted"); number.HorizontalAlignment = HorizontalAlignment.Right; number.VerticalAlignment = VerticalAlignment.Top; number.Margin = new Thickness(0, 1, 8, 1);
            var text = new TextBlock { Classes = { "mono" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 1) };
            foreach (var part in s.Parts)
            {
                var run = new Run(part.Text.Replace("\t", "    "));
                if (part.Changed && s.Change == LineChange.Changed) run[!TextElement.BackgroundProperty] = Resource(strong);
                text.Inlines!.Add(run);
            }
            var key = s.Change switch { LineChange.Added => "Add", LineChange.Removed => "Del", LineChange.Changed => "Chg", LineChange.Gap => "Hover", _ => null };
            foreach (var (child, c) in new[] { ((Control)number, column), (text, column + 1) })
            {
                var cell = new Border { Child = child };
                if (key is not null) cell[!Border.BackgroundProperty] = Resource(key);
                Grid.SetColumn(cell, c); grid.Children.Add(cell);
            }
        }
        Add(row.Left, 0, "Del2"); Add(row.Right, 2, "Add2");
        return grid;
    }

    private Border Side(Revision? r, string empty, Action<string> set) => Panel(null, Head(r is null ? Text(empty, "muted") : Col(0, Text(r.FileName, "mono", true), Text(Join("  ·  ", r.Model, Community(r), Date(r.CreatedAt), r.Author), "muted small", true)),
        Ui.Button(r is null ? "Choose a file" : "Change", async () => { if (await Pick() is { } id) { set(id); Draw(); } })), 12);

    private async Task<string?> Pick()
    {
        var repo = _main.State.Repository;
        string? chosen = null;
        var list = new StackPanel();
        var search = Input(hint: "Search");
        void Show()
        {
            list.Children.Clear();
            var items = repo.Search(new DeviceQuery { Text = search.Text, Limit = 40 }).Items;
            foreach (var d in items)
            {
                var files = new StackPanel();
                var e = new Expander { Header = Text(Join(" ", d.Vendor, Name(d), d.Format)), Content = files };
                e.Expanded += (_, _) =>
                {
                    if (files.Children.Count > 0) return;
                    foreach (var l in repo.GetDevice(d.Id).Lines) foreach (var r in l.Revisions.Where(r => r.IsText))
                    {
                        var option = new RadioButton { GroupName = "file", Content = Text($"{r.FileName}   {Join(", ", Language(l.Language), Community(r), Date(r.CreatedAt))}{(r.Id == l.CurrentId ? ", current" : "")}") };
                        option.IsCheckedChanged += (_, _) => { if (option.IsChecked == true) chosen = r.Id; };
                        files.Children.Add(option);
                    }
                };
                list.Children.Add(e);
            }
            if (items.Count == 0) list.Children.Add(Text("Nothing matches this search.", "muted"));
        }
        search.TextChanged += (_, _) => Show(); Show();
        var ok = await Dialogs.Form(this, "Choose a file", Col(10, search, new ScrollViewer { Height = 340, Content = list }), "Choose", () => { if (chosen is null) throw new DeviceRepoException("Open a device and choose one of its files."); }, width: 720);
        return ok ? chosen : null;
    }
}
