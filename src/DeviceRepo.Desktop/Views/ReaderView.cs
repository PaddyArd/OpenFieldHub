using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Search;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Reading;
using DeviceRepo.Core.Storage;
using DeviceRepo.Desktop.Services;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>Shows a PDF, Markdown or text document that belongs with a device.</summary>
internal sealed class ReaderView : UserControl
{
    public ReaderView(MainWindow main, string attachmentId)
    {
        var repo = main.State.Repository;
        var a = repo.GetAttachment(attachmentId);
        var data = repo.Blobs.Read(a.Sha256!);
        var tools = new List<Control?>();
        Control body;
        switch (Reader.For(a.FileName, data))
        {
            case ReaderKind.Pdf:
                var pdf = new PdfView(new PdfDocument(data));
                tools.AddRange(pdf.Tools);
                body = pdf;
                break;
            case ReaderKind.Markdown:
                body = new ScrollViewer { Content = MarkdownView.Build(MarkdownDocument.Read(TextCodec.Decode(data).Text)), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
                break;
            default:
                var editor = new TextEditor { Document = new TextDocument(TextCodec.Decode(data).Text), IsReadOnly = true, ShowLineNumbers = true, FontSize = 13, Padding = new Thickness(6), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
                editor[!FontFamilyProperty] = Resource("Mono"); editor[!BackgroundProperty] = Resource("Input"); editor[!ForegroundProperty] = Resource("Text"); editor[!TextEditor.LineNumbersForegroundProperty] = Resource("Muted");
                editor.Options.EnableHyperlinks = editor.Options.EnableEmailHyperlinks = false;
                Avalonia.Automation.AutomationProperties.SetName(editor, "File contents");
                var search = SearchPanel.Install(editor);
                tools.Add(Ui.Button("Find", () => { search.Open(); search.Focus(); }, "search", tip: "Ctrl+F"));
                body = editor;
                break;
        }
        var title = Lead(Ui.Button(null, main.GoBack, "back", "plain", "Back"), Col(0, Text(a.Caption ?? a.FileName, "h2"), Text(Join(", ", Name(repo.GetDevice(a.DeviceId).Device), a.Caption is null ? null : a.FileName, Size(a.Size)), "muted small")));
        var top = Head(title, [.. tools, Ui.Button("Save as", () => Dialogs.SaveAttachment(main, a), "export"), Ui.Button("Open outside", () => main.OpenWithSystem(a), tip: "Open with the program that the system uses")]);
        top.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Margin = new Thickness(20, 14, 20, 16), Children = { top, new Border { Classes = { "panel" }, Child = body, ClipToBounds = true } } };
    }
}

/// <summary>The pages of a PDF below each other. Only the ones in sight are drawn.</summary>
internal sealed class PdfView : UserControl
{
    private const double Gap = 12;
    private readonly PdfDocument _pdf;
    private readonly Canvas _canvas = new();
    private readonly ScrollViewer _scroll;
    /// <summary>White sheets, each with the picture of its page once that is drawn. A sheet without a Tag still needs one.</summary>
    private readonly Dictionary<int, Border> _shown = [];
    private readonly TextBlock _count = Text("", "small muted"), _zoomText = Text("", "small");
    private readonly TextBox _number = Input(), _find = Input(hint: "Find in this PDF");
    private readonly TextBlock _found = Text("", "small muted");
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) }, _redraw = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private List<PdfMatch> _matches = [];
    private double[] _tops = [];
    private double _zoom = 1;
    private bool _fit = true;
    private bool _drawing;
    private int _match = -1, _search;

    public IEnumerable<Control> Tools { get; }

    public PdfView(PdfDocument pdf)
    {
        _pdf = pdf;
        _canvas.HorizontalAlignment = HorizontalAlignment.Center;
        _scroll = new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Focusable = true };
        _scroll[!BackgroundProperty] = Resource("Window");
        Avalonia.Automation.AutomationProperties.SetName(_scroll, "Pages");
        Content = _scroll;
        (_number.Width, _find.Width) = (52, 170);
        Avalonia.Automation.AutomationProperties.SetName(_number, "Page"); Avalonia.Automation.AutomationProperties.SetName(_find, "Find in this PDF");
        _count.Text = $"of {pdf.Pages.Count:N0}";
        Tools =
        [
            Row(4, _find, Ui.Button(null, () => Step(1), "down", "plain", "Next place"), _found),
            Row(6, _number, _count),
            Row(0, Ui.Button(null, () => Zoom(_zoom / 1.2), "minus", "plain", "Smaller"), Ui.Button(null, () => Zoom(_zoom * 1.2), "add", "plain", "Larger"), Ui.Button("Fit", () => { _fit = true; Lay(); }, null, "plain", "Fit the width"), _zoomText),
        ];
        _number.KeyDown += (_, e) => { if (e.Key == Key.Enter && int.TryParse(_number.Text, out var n)) GoTo(n - 1); };
        _find.TextChanged += (_, _) => { _typing.Stop(); _typing.Start(); };
        _find.KeyDown += (_, e) => { if (e.Key == Key.Enter) { if (_typing.IsEnabled) { _typing.Stop(); Search(); } else Step(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1); } };
        _typing.Tick += (_, _) => { _typing.Stop(); Search(); };
        // While the size changes, the old picture of a page is stretched. The sharp one follows when it stops.
        _redraw.Tick += (_, _) => { _redraw.Stop(); foreach (var sheet in _shown.Values) sheet.Tag = null; Draw(); };
        _scroll.ScrollChanged += (_, _) => Draw();
        SizeChanged += (_, _) => { if (_fit || _tops.Length == 0) Lay(); else Draw(); };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control) return;
            if (e.Key == Key.F) { _find.Focus(); _find.SelectAll(); }
            else if (e.Key is Key.Add or Key.OemPlus) Zoom(_zoom * 1.2);
            else if (e.Key is Key.Subtract or Key.OemMinus) Zoom(_zoom / 1.2);
            else return;
            e.Handled = true;
        });
        AddHandler(PointerWheelChangedEvent, (_, e) => { if (e.KeyModifiers == KeyModifiers.Control) { Zoom(_zoom * (e.Delta.Y > 0 ? 1.1 : 1 / 1.1)); e.Handled = true; } }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => _scroll.Focus();
        DetachedFromVisualTree += (_, _) => { _typing.Stop(); _redraw.Stop(); _search++; _shown.Clear(); _canvas.Children.Clear(); Task.Run(_pdf.Dispose); };
    }

    /// <summary>The page in the middle of the window.</summary>
    private int Current { get { var middle = _scroll.Offset.Y + _scroll.Viewport.Height / 2; var at = Array.FindLastIndex(_tops, t => t <= middle); return Math.Max(0, at); } }

    private void Zoom(double zoom) { _fit = false; _zoom = Math.Clamp(zoom, 0.1, 6); Lay(); }
    private void GoTo(int page) { if (_tops.Length > 0) _scroll.Offset = new Vector(_scroll.Offset.X, _tops[Math.Clamp(page, 0, _tops.Length - 1)] - Gap); }

    /// <summary>Works out where each page goes, and stays at the same place in the document.</summary>
    private void Lay()
    {
        if (Bounds.Width < 50 || _pdf.Pages.Count == 0) return;
        var page = _tops.Length == 0 ? 0 : Current;
        var inside = _tops.Length == 0 ? 0 : (_scroll.Offset.Y - _tops[page]) / Math.Max(1, _pdf.Pages[page].Height * _zoom);
        var widest = _pdf.Pages.Max(p => p.Width);
        // Points are 1/72 inch and the screen counts in 1/96. A page never needs more width than is easy to read.
        if (_fit) _zoom = Math.Clamp((Bounds.Width - 40) / widest, 0.1, 1.8);
        var first = _tops.Length == 0;
        _tops = new double[_pdf.Pages.Count];
        var y = Gap;
        for (var i = 0; i < _tops.Length; i++) { _tops[i] = y; y += Math.Round(_pdf.Pages[i].Height * _zoom) + Gap; }
        (_canvas.Width, _canvas.Height) = (Math.Round(widest * _zoom), y);
        _zoomText.Text = $"{_zoom / 96 * 72:P0}";
        foreach (var (i, sheet) in _shown) Place(i, sheet);
        Mark();
        _scroll.UpdateLayout();
        if (!first) _scroll.Offset = new Vector(Math.Max(0, (_canvas.Width - _scroll.Viewport.Width) / 2), _tops[page] + inside * _pdf.Pages[page].Height * _zoom);
        _redraw.Stop(); _redraw.Start();
        Draw();
    }

    private void Place(int page, Border sheet)
    {
        var size = _pdf.Pages[page];
        (sheet.Width, sheet.Height) = (Math.Round(size.Width * _zoom), Math.Round(size.Height * _zoom));
        Canvas.SetLeft(sheet, Math.Round((_canvas.Width - sheet.Width) / 2)); Canvas.SetTop(sheet, _tops[page]);
    }

    private void Draw()
    {
        if (_tops.Length == 0) return;
        if (!_number.IsFocused) _number.Text = (Current + 1).ToString();
        var (from, to) = (_scroll.Offset.Y - 300, _scroll.Offset.Y + _scroll.Viewport.Height + 300);
        for (var i = Math.Max(0, Array.FindLastIndex(_tops, t => t <= from)); i < _tops.Length && _tops[i] < to; i++)
        {
            if (_shown.ContainsKey(i)) continue;
            var sheet = _shown[i] = new Border { Background = Brushes.White, Child = new Image { Stretch = Stretch.Fill } };
            Place(i, sheet);
            // Below the marks of a search.
            _canvas.Children.Insert(0, sheet);
        }
        foreach (var (i, sheet) in _shown.Where(s => _tops[s.Key] > to + 1500 || _tops[s.Key] + s.Value.Height < from - 1500).ToList())
        {
            _canvas.Children.Remove(sheet); (((Image)sheet.Child!).Source as Bitmap)?.Dispose(); _shown.Remove(i);
        }
        _ = Paint();
    }

    /// <summary>Draws one page after the other, nearest first, until all in sight are sharp.</summary>
    private async Task Paint()
    {
        if (_drawing) return;
        _drawing = true;
        try
        {
            while (TopLevel.GetTopLevel(this) is { } top)
            {
                var next = _shown.Where(s => s.Value.Tag is null).OrderBy(s => Math.Abs(s.Key - Current)).Select(s => (int?)s.Key).FirstOrDefault();
                if (next is not { } page) return;
                var sheet = _shown[page];
                sheet.Tag = true;
                var (w, h) = (sheet.Width * top.RenderScaling, sheet.Height * top.RenderScaling);
                var limit = Math.Min(1, Math.Sqrt(24_000_000 / Math.Max(1, w * h)));
                var bitmap = new WriteableBitmap(new PixelSize(Math.Max(1, (int)(w * limit)), Math.Max(1, (int)(h * limit))), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                await Task.Run(() => { using var pixels = bitmap.Lock(); _pdf.Render(page, pixels.Address, pixels.Size.Width, pixels.Size.Height, pixels.RowBytes); });
                if (_shown.GetValueOrDefault(page) != sheet) { bitmap.Dispose(); continue; }
                var image = (Image)sheet.Child!;
                var old = image.Source as Bitmap;
                image.Source = bitmap;
                old?.Dispose();
            }
        }
        finally { _drawing = false; }
    }

    private async void Search()
    {
        var mine = ++_search;
        var text = _find.Text?.Trim() ?? "";
        (_matches, _match) = ([], -1);
        Mark();
        if (text.Length < 2) { _found.Text = ""; return; }
        // From the page in sight onward, so that the first hit is a near one.
        var (start, count) = (Current, _pdf.Pages.Count);
        for (var i = 0; i < count && _matches.Count < 2000; i++)
        {
            var page = (start + i) % count;
            var found = await Task.Run(() => _pdf.Find(page, text));
            if (mine != _search) return;
            if (found.Count == 0) continue;
            _matches.AddRange(found);
            if (_match < 0) Step(1); else ShowCount();
        }
        ShowCount();
    }

    private void ShowCount() => _found.Text = _matches.Count == 0 ? "Not found" : $"{_match + 1} of {_matches.Count:N0}";

    private void Step(int by)
    {
        if (_matches.Count == 0) return;
        _match = (_match + by + _matches.Count) % _matches.Count;
        ShowCount(); Mark();
        var at = _matches[_match];
        if (at.Box.Count > 0) _scroll.Offset = new Vector(_scroll.Offset.X, Math.Max(0, _tops[at.Page] + at.Box[0].Y * _zoom - _scroll.Viewport.Height / 3));
    }

    private void Mark()
    {
        foreach (var old in _canvas.Children.OfType<Rectangle>().ToList()) _canvas.Children.Remove(old);
        if (_match < 0) return;
        foreach (var box in _matches[_match].Box)
        {
            var mark = new Rectangle { Fill = new SolidColorBrush(Color.Parse("#702cc0df")), Stroke = new SolidColorBrush(Color.Parse("#00657c")), StrokeThickness = 1, Width = box.Width * _zoom + 4, Height = box.Height * _zoom + 4 };
            Canvas.SetLeft(mark, (_canvas.Width - _pdf.Pages[_matches[_match].Page].Width * _zoom) / 2 + box.X * _zoom - 2); Canvas.SetTop(mark, _tops[_matches[_match].Page] + box.Y * _zoom - 2);
            _canvas.Children.Add(mark);
        }
    }
}

internal static class MarkdownView
{
    public static Control Build(List<MarkdownBlock> blocks, double? margin = null)
    {
        var column = Blocks(blocks, 12);
        column.Margin = margin is { } m ? new Thickness(m) : new Thickness(26, 20); column.MaxWidth = 860; column.HorizontalAlignment = HorizontalAlignment.Left;
        return column;
    }

    private static StackPanel Blocks(List<MarkdownBlock> blocks, double gap) => Col(gap, [.. blocks.Select(Block)]);

    private static Control Block(MarkdownBlock b)
    {
        switch (b.Kind)
        {
            case "heading": var title = Words(b.Text); title.FontWeight = FontWeight.SemiBold; title.FontSize = b.Level switch { 1 => 22, 2 => 18, 3 => 16, _ => 14 }; title.Margin = new Thickness(0, b.Level < 3 ? 8 : 4, 0, 0); return title;
            case "quote": var quote = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2), Child = Blocks(b.Blocks, 8) }; quote[!Border.BorderBrushProperty] = Resource("Line2"); return quote;
            case "bullets" or "numbers":
                var list = Col(5);
                foreach (var (item, i) in b.Blocks.Select((x, i) => (x, i)))
                {
                    var mark = Text(b.Kind == "bullets" ? "•" : $"{b.Level + i}.", "muted"); mark.VerticalAlignment = VerticalAlignment.Top; mark.HorizontalAlignment = HorizontalAlignment.Right;
                    var line = new Grid { ColumnDefinitions = new("26,8,*"), Children = { mark, Blocks(item.Blocks, 5) } };
                    Grid.SetColumn(line.Children[1], 2); list.Children.Add(line);
                }
                return list;
            case "code":
                var code = new SelectableTextBlock { Classes = { "mono" }, Text = string.Concat(b.Text.Select(t => t.Text)) };
                var frame = new Border { Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = code, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
                frame[!Border.BackgroundProperty] = Resource("Input"); frame[!Border.BorderBrushProperty] = Resource("Line"); return frame;
            case "rule": var rule = new Border { Height = 1 }; rule[!Border.BackgroundProperty] = Resource("Line"); return rule;
            case "table":
                var columns = Math.Min(b.Blocks.Max(r => (int?)r.Blocks.Count) ?? 0, 60);
                var grid = new Grid();
                for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new(GridLength.Auto));
                foreach (var (row, r) in b.Blocks.Select((x, i) => (x, i)))
                {
                    grid.RowDefinitions.Add(new(GridLength.Auto));
                    foreach (var (c, i) in row.Blocks.Take(columns).Select((x, i) => (x, i)))
                    {
                        var words = Words(c.Text); words.MaxWidth = 360; if (row.Kind == "header") words.FontWeight = FontWeight.SemiBold;
                        var cell = new Border { Padding = new Thickness(10, 5), BorderThickness = new Thickness(0, 0, 0, 1), Child = words };
                        cell[!Border.BorderBrushProperty] = Resource("Line"); Grid.SetRow(cell, r); Grid.SetColumn(cell, i); grid.Children.Add(cell);
                    }
                }
                return new ScrollViewer { Content = grid, HorizontalAlignment = HorizontalAlignment.Left, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            default: return Words(b.Text);
        }
    }

    private static SelectableTextBlock Words(List<MarkdownText> text)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = double.NaN };
        foreach (var t in text)
        {
            if (t.Url is { } url)
            {
                var link = Text(t.Text); link[!TextBlock.ForegroundProperty] = Resource("Accent"); link.Cursor = new Cursor(StandardCursorType.Hand); ToolTip.SetTip(link, url);
                link.PointerPressed += async (_, e) => { e.Handled = true; await MainWindow.OpenLink(link, url); };
                block.Inlines!.Add(new InlineUIContainer(link) { BaselineAlignment = BaselineAlignment.TextBottom });
                continue;
            }
            foreach (var (part, i) in t.Text.Split('\n').Select((x, i) => (x, i)))
            {
                if (i > 0) block.Inlines!.Add(new LineBreak());
                var run = new Run(part);
                if (t.Bold) run.FontWeight = FontWeight.SemiBold;
                if (t.Italic) run.FontStyle = FontStyle.Italic;
                if (t.Struck) run.TextDecorations = TextDecorations.Strikethrough;
                if (t.Code) { run[!TextElement.FontFamilyProperty] = Resource("Mono"); run[!TextElement.BackgroundProperty] = Resource("Input"); }
                block.Inlines!.Add(run);
            }
        }
        return block;
    }
}
