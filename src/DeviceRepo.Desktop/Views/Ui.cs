using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Desktop.Views;

/// <summary>Short ways to build the views, which all share one look.</summary>
internal static class Ui
{
    /// <summary>The same drawings as on the web page, on a grid of 20. The networks are shapes of their wiring, not the protected logos.</summary>
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["browse"] = "M3 3.5H17V16.5H3ZM3 7.5H17M8 7.5V16.5",
        ["basket"] = "M2 8H18L16 17H4ZM6 8L9 3M14 8L11 3M8 11V14M12 11V14",
        ["project"] = "M2.5 5H8L10 7H17.5V16H2.5ZM6 11.5H14",
        ["add"] = "M10 4V16M4 10H16",
        ["compare"] = "M3 4H8.5V16H3ZM11.5 4H17V16H11.5ZM5 8H6.5M5 11H6.5M13.5 8H15M13.5 11H15",
        ["link"] = "M7 7H13V13H7ZM10 2V7M10 13V18M2 10H7M13 10H18",
        ["sync"] = "M4 8A6.5 6.5 0 0 1 16 7M16 3.5V7H12.5M16 12A6.5 6.5 0 0 1 4 13M4 16.5V13H7.5",
        ["search"] = "M3.500000000000001 8.8A5.3 5.3 0 1 1 14.100000000000001 8.8A5.3 5.3 0 1 1 3.500000000000001 8.8ZM12.8 12.8L17 17",
        ["filter"] = "M3 4H17L12 10.5V16.5L8 14.5V10.5Z",
        ["export"] = "M10 3V13M6 9L10 13L14 9M4 17H16",
        ["upload"] = "M10 13V3M6 7L10 3L14 7M4 17H16",
        ["edit"] = "M3 17L4 12.8L13 3.8L16.2 7L7.2 16ZM11.2 5.6L14.4 8.8",
        ["catalogue"] = "M3 5C3 3.8 6 3 10 3S17 3.8 17 5S14 7 10 7S3 6.2 3 5ZM3 5V15C3 16.2 6 17 10 17S17 16.2 17 15V5M3 10C3 11.2 6 12 10 12S17 11.2 17 10",
        ["trash"] = "M4 5.5H16M8 5.5V3.5H12V5.5M5.5 5.5L6.3 17H13.7L14.5 5.5M8.7 8.5V14M11.3 8.5V14",
        ["image"] = "M3 4H17V16H3ZM3 13.5L7 9.5L10 12.5L13 9.5L17 13.5M7 7V7.1",
        ["menu"] = "M3 5H17M3 10H17M3 15H17",
        ["close"] = "M5 5L15 15M15 5L5 15",
        ["open"] = "M7.5 4L13.5 10L7.5 16",
        ["back"] = "M12.5 4L6.5 10L12.5 16",
        ["document"] = "M5 2.5H12L15.5 6V17.5H5ZM8 10H12.5M8 13.5H12.5",
        ["copy"] = "M7 7H16.5V16.5H7ZM4 13H3.5V3.5H13V4",
        ["share"] = "M13 4.5A2 2 0 1 1 17 4.5A2 2 0 1 1 13 4.5ZM3 10A2 2 0 1 1 7 10A2 2 0 1 1 3 10ZM13 15.5A2 2 0 1 1 17 15.5A2 2 0 1 1 13 15.5ZM6.8 9L13.2 5.5M6.8 11L13.2 14.5",
        ["swap"] = "M4 7H16L13 4M16 13H4L7 16",
        ["verified"] = "M10 2L16.5 4.5V9.5C16.5 13.5 13.8 16.6 10 18C6.2 16.6 3.5 13.5 3.5 9.5V4.5ZM7 9.8L9.2 12L13.2 7.6",
        ["signed"] = "M4.7 7.8A5.3 5.3 0 1 1 15.3 7.8A5.3 5.3 0 1 1 4.7 7.8ZM7 12.5L6 18L10 16L14 18L13 12.5M7.8 7.9L9.4 9.5L12.4 6.3",
        ["vendor"] = "M2.5 17V8L7.5 11V8L12.5 11V3.5H17.5V17ZM6 14H7M10 14H11M14 14H15",
        ["draft"] = "M3 17L4 12.8L13 3.8L16.2 7L7.2 16ZM11.2 5.6L14.4 8.8",
        ["unverified"] = "M2.5 10A7.5 7.5 0 1 1 17.5 10A7.5 7.5 0 1 1 2.5 10ZM7.8 7.9A2.3 2.3 0 1 1 10 10.4V11.4M10 14V14.1",
        ["broken"] = "M10 2.8L18 16.8H2ZM10 8V11.8M10 14.2V14.3",
        ["fits"] = "M6 4H3V16H6M14 4H17V16H14M6.8 10H13.2",
        ["fitsIn"] = "M6 4H3V16H6M14 4H17V16H14M7 10.2L9.2 12.3L13 7.8",
        ["fitsOut"] = "M6 4H3V16H6M14 4H17V16H14M10 6V10.8M10 13.8V13.9",
        ["fitsUnknown"] = "M6 4H3V16H6M14 4H17V16H14",
        ["profibus"] = "M2 10H18M2 7V13M18 7V13M6 10V4.5M10 10V15.5M14 10V4.5",
        ["profinet"] = "M7.5 2H12.5V6.5H7.5ZM2 13.5H6.5V18H2ZM13.5 13.5H18V18H13.5ZM10 6.5V10M4.2 13.5V10H15.8V13.5",
        ["ethernetip"] = "M8.6 5.2L5.2 8.6M11.4 5.2L14.8 8.6M5.2 11.4L8.6 14.8M14.8 11.4L11.4 14.8M8 3.8A2 2 0 1 1 12 3.8A2 2 0 1 1 8 3.8ZM1.7999999999999998 10A2 2 0 1 1 5.8 10A2 2 0 1 1 1.7999999999999998 10ZM14.2 10A2 2 0 1 1 18.2 10A2 2 0 1 1 14.2 10ZM8 16.2A2 2 0 1 1 12 16.2A2 2 0 1 1 8 16.2Z",
        ["iolink"] = "M1.7999999999999998 10A2.7 2.7 0 1 1 7.2 10A2.7 2.7 0 1 1 1.7999999999999998 10ZM7.2 10H12M12 6H18V14H12Z",
        ["ethercat"] = "M2.5 4.5H7.5V9.5H2.5ZM12.5 4.5H17.5V9.5H12.5ZM7.5 7H12.5M15 9.5V14.5H5M7.2 12.3L5 14.5L7.2 16.7",
        ["canopen"] = "M2 6.5C7 6.5 7 13.5 10 13.5S13 6.5 18 6.5M2 13.5C7 13.5 7 6.5 10 6.5S13 13.5 18 13.5",
        ["settings"] = "M2.5 6H10M14.5 6H17.5M2.5 14H5.5M10 14H17.5M10.0 6A2.2 2.2 0 1 1 14.399999999999999 6A2.2 2.2 0 1 1 10.0 6ZM5.6 14A2.2 2.2 0 1 1 10.0 14A2.2 2.2 0 1 1 5.6 14Z",
        ["offline"] = "M2.5 3.5H17.5V13.5H2.5ZM7 17H13M10 13.5V17M10 5.8V10.8M7.8 8.8L10 11L12.2 8.8",
        ["down"] = "M4 7.5L10 13.5L16 7.5",
        ["minus"] = "M4 10H16",
    };

    public static Control Icon(string name, double size = 16)
    {
        var shape = Geometry.Parse(Paths[name]);
        shape.Transform = new ScaleTransform(size / 20, size / 20);
        var path = new Avalonia.Controls.Shapes.Path { Data = shape, Classes = { "icon" }, Width = size, Height = size, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center };
        // Below a style, so that the menu and the tags can give the icon a colour of its own.
        path.Bind(Shape.StrokeProperty, path.GetObservable(TextElement.ForegroundProperty), Avalonia.Data.BindingPriority.Template);
        return path;
    }

    private static (string Colour, string Icon) FormatLook(string code) => code switch
    {
        FormatCodes.Gsd => ("Gsd", "profibus"), FormatCodes.Gsdml => ("Gsdml", "profinet"), FormatCodes.Eds => ("Eds", "ethernetip"), FormatCodes.Iodd => ("Iodd", "iolink"),
        FormatCodes.Esi => ("Esi", "ethercat"), FormatCodes.CanopenEds or FormatCodes.Xdd => ("Can", "canopen"), _ => ("Plain", "document"),
    };
    public static Control FormatIcon(string code) => Icon(FormatLook(code).Icon, 15);

    /// <summary>The file format with the shape of its network, so that it can be told apart without colour.</summary>
    public static Border Pill(string code)
    {
        var (colour, icon) = FormatLook(code);
        var pill = new Border { Classes = { "pill" }, Child = Row(5, Icon(icon, 15), new TextBlock { Text = code }) };
        pill[!Border.BackgroundProperty] = Resource(colour + "Pill"); pill[!Border.BorderBrushProperty] = Resource(colour + "Edge"); pill[!TextElement.ForegroundProperty] = Resource(colour);
        if (FormatCodes.All.FirstOrDefault(f => f.Code == code).Description is { } text) ToolTip.SetTip(pill, text);
        return pill;
    }

    public static TextBlock Text(string? text, string classes = "", bool wrap = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(c);
        return block;
    }

    public static Button Button(string? label, Action action, string? icon = null, string classes = "", string? tip = null) => Button(label, () => { action(); return Task.CompletedTask; }, icon, classes, tip);

    /// <summary>A button that shows errors in a message and cannot be pressed again while it works.</summary>
    public static Button Button(string? label, Func<Task> action, string? icon = null, string classes = "", string? tip = null)
    {
        Control content = icon is null ? Text(label) : label is null ? Icon(icon) : Row(7, Icon(icon), Text(label));
        var button = new Button { Content = content };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) button.Classes.Add(c);
        if (label is null) button.Classes.Add("square");
        if (tip is not null) { ToolTip.SetTip(button, tip); if (label is null) AutomationProperties.SetName(button, tip); }
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (DeviceRepoException ex) { MainWindow.Of(button)?.Toast(ex.Message, true); }
            catch (IOException ex) { MainWindow.Of(button)?.Toast(ex.Message, true); }
            catch (UnauthorizedAccessException ex) { MainWindow.Of(button)?.Toast(ex.Message, true); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    public static StackPanel Row(double gap, params Control?[] children) => Stack(Orientation.Horizontal, gap, children);
    public static StackPanel Col(double gap, params Control?[] children) => Stack(Orientation.Vertical, gap, children);
    private static StackPanel Stack(Orientation orientation, double gap, Control?[] children)
    {
        var panel = new StackPanel { Orientation = orientation, Spacing = gap };
        panel.Children.AddRange(children.OfType<Control>());
        if (orientation == Orientation.Horizontal) foreach (var c in panel.Children) c.VerticalAlignment = VerticalAlignment.Center;
        return panel;
    }

    /// <summary>A line of controls that wraps in a narrow window.</summary>
    public static DockPanel Lead(Control lead, params Control?[] rest)
    {
        lead.Margin = new Thickness(0, 0, 8, 0); lead.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(lead, Dock.Left);
        var body = rest.Length == 1 ? rest[0]! : Wrap(rest);
        body.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Children = { lead, body } };
    }
    public static WrapPanel Wrap(params Control?[] children)
    {
        var panel = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var c in children.OfType<Control>()) { c.VerticalAlignment = VerticalAlignment.Center; panel.Children.Add(c); }
        return panel;
    }

    /// <summary>One control that takes the room and others at its right. In a narrow window the others go below.</summary>
    public static Control Head(Control main, params Control?[] actions)
    {
        var right = Wrap(actions);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var grid = new HeadPanel { Children = { main, right } };
        return grid;
    }

    private sealed class HeadPanel : Panel
    {
        private bool _below;
        protected override Size MeasureOverride(Size available)
        {
            var (main, right) = (Children[0], Children[1]);
            right.Measure(available);
            main.Measure(new Size(double.PositiveInfinity, available.Height));
            var need = Math.Min(main.DesiredSize.Width, 320);
            _below = right.DesiredSize.Width > 0 && double.IsFinite(available.Width) && need + right.DesiredSize.Width + 12 > available.Width;
            main.Measure(new Size(_below ? available.Width : Math.Max(0, available.Width - right.DesiredSize.Width - 12), available.Height));
            return _below ? new Size(Math.Min(available.Width, Math.Max(main.DesiredSize.Width, right.DesiredSize.Width)), main.DesiredSize.Height + 8 + right.DesiredSize.Height)
                : new Size(main.DesiredSize.Width + 12 + right.DesiredSize.Width, Math.Max(main.DesiredSize.Height, right.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var (main, right) = (Children[0], Children[1]);
            if (_below)
            {
                main.Arrange(new Rect(0, 0, final.Width, main.DesiredSize.Height));
                right.Arrange(new Rect(0, main.DesiredSize.Height + 8, Math.Min(final.Width, right.DesiredSize.Width), right.DesiredSize.Height));
            }
            else
            {
                var w = Math.Min(right.DesiredSize.Width, final.Width);
                // Short rows are centred on each other. Beside a tall text the buttons stay at the top.
                var (a, b) = (main.DesiredSize.Height, right.DesiredSize.Height);
                main.Arrange(new Rect(0, Math.Max(0, (final.Height - a) / 2), Math.Max(0, final.Width - w - 12), Math.Min(a, final.Height)));
                right.Arrange(new Rect(final.Width - w, a - b < 20 ? Math.Max(0, (final.Height - b) / 2) : 0, w, Math.Min(b, final.Height)));
            }
            return final;
        }
    }

    public static Border Tag(string text, string kind = "")
    {
        var tag = new Border { Classes = { "tag" }, Child = new TextBlock { Text = text } };
        if (kind.Length > 0) tag.Classes.Add(kind);
        return tag;
    }

    private static readonly Dictionary<string, string> Trust = new()
    {
        [TrustStates.Verified] = "An administrator checked this exact file and released it for use", [TrustStates.Signed] = "The package is signed, unchanged, and its signer is one that an administrator trusts",
        [TrustStates.Vendor] = "Someone says that it came from the vendor. Nothing proves it", [TrustStates.Draft] = "Changed or written by someone other than the vendor, and not checked",
        [TrustStates.Unverified] = "Nobody has said where it comes from", [TrustStates.Broken] = "The package was changed after it was signed. Get it from the vendor again",
    };
    public static string TrustTip(string state) => Trust.TryGetValue(state, out var tip) ? tip : "";

    /// <summary>Where a file comes from. Never by colour alone: an icon and the name are always there.</summary>
    public static Border TrustTag(string state)
    {
        var known = Trust.ContainsKey(state);
        var tag = new Border { Classes = { "tag", "trust", "trust-" + state }, Child = Row(5, Icon(known ? state : TrustStates.Unverified, 14), new TextBlock { Text = TrustStates.Label(state), FontSize = 11.5 }) };
        ToolTip.SetTip(tag, TrustTip(state));
        return tag;
    }

    /// <summary>One tag for each source among the current files of a device, below each other.</summary>
    public static StackPanel TrustTags(IReadOnlyCollection<string> states)
    {
        var tags = Col(3, [.. (states.Count == 0 ? [TrustStates.Unverified] : states).Select(TrustTag)]);
        tags.VerticalAlignment = VerticalAlignment.Center;
        return tags;
    }

    /// <summary>What a file fits: from the file itself, typed in, or both.</summary>
    public static Border? FitsTag(string label, Compatibility c)
    {
        if (c.Stated is null && c.Typed is null) return null;
        var tag = new Border { Classes = { "tag", "fits" }, Child = Lead(Icon("fits", 14), Text($"{label} {Join("; ", c.Stated, c.Typed is null ? null : c.Typed + " (typed in)")}", "small", true)) };
        ToolTip.SetTip(tag, Join("\n", c.Stated is null ? null : "Read from the file: " + c.Stated, c.Typed is null ? null : $"Typed in{(c.TypedBy is null ? "" : " by " + c.TypedBy)}: {c.Typed}"));
        return tag;
    }

    /// <summary>The installed firmware of a file in a project, and whether the file is for it.</summary>
    public static Border? FirmwareTag(ProjectFile f)
    {
        if (f.Firmware is not { } fit) return null;
        var (kind, icon) = fit.State switch { FirmwareStates.In => ("in", "fitsIn"), FirmwareStates.Out => ("out", "fitsOut"), _ => ("open", "fitsUnknown") };
        var tag = new Border { Classes = { "tag", "fits", kind }, Child = Lead(Icon(icon, 14), Text($"Firmware {f.Item.Installed} {FirmwareStates.Label(fit.State)}", "small", true)) };
        ToolTip.SetTip(tag, fit.Text);
        return tag;
    }

    public static Border Note(string kind, Control content) { var b = new Border { Classes = { "note" }, Child = content }; if (kind != "info") b.Classes.Add(kind); return b; }
    public static Border Note(string kind, string text) => Note(kind, Text(text, wrap: true));

    public static Border Panel(Control? header, Control body, double padding = 0)
    {
        var dock = new DockPanel();
        if (header is not null)
        {
            var top = new Border { Padding = new Thickness(14, 7), MinHeight = 44, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
            top[!Border.BorderBrushProperty] = Resource("Line");
            header.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
        }
        dock.Children.Add(padding > 0 ? new Border { Padding = new Thickness(padding), Child = body } : body);
        return new Border { Classes = { "panel" }, Child = dock, ClipToBounds = true };
    }

    public static Avalonia.Data.BindingBase Resource(string key) => new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(key);

    /// <summary>The title block of an engineering drawing, as on the web page.</summary>
    public static Border Block(int columns, params (string Name, string? Value, string Kind)[] cells)
    {
        var grid = new Grid();
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        int row = 0, column = 0;
        foreach (var (name, value, kind) in cells)
        {
            var wide = kind.Contains("wide");
            if (wide && column > 0) { row++; column = 0; }
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var text = kind == "format" && value is not null ? (Control)Pill(value) : Text(string.IsNullOrEmpty(value) ? "–" : value, kind.Contains("mono") ? "mono" : "", wrap: true);
            var cell = new Border { Padding = new Thickness(9, 4, 9, 6), BorderThickness = new Thickness(0, 0, 1, 1), Child = Col(1, Text(name, "muted small"), text) };
            cell[!Border.BorderBrushProperty] = Resource("Line2");
            Grid.SetRow(cell, row); Grid.SetColumn(cell, column); if (wide) Grid.SetColumnSpan(cell, columns);
            grid.Children.Add(cell);
            if (wide || ++column == columns) { row++; column = 0; }
        }
        var frame = new Border { BorderThickness = new Thickness(1, 1, 0, 0), Child = grid };
        frame[!Border.BorderBrushProperty] = Resource("Line2");
        frame[!Border.BackgroundProperty] = Resource("Surface");
        return frame;
    }

    public static ScrollViewer Page(params Control?[] children)
    {
        var column = Col(14, children);
        column.Margin = new Thickness(20, 16, 20, 32);
        return new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    public static Control Field(string label, Control input) { AutomationProperties.SetName(input, label); return Col(3, Text(label, "muted small"), input); }
    public static TextBox Input(string? value = null, string? hint = null, int lines = 1) => new()
    {
        Text = value, PlaceholderText = hint, AcceptsReturn = lines > 1, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = lines > 1 ? 21 * lines + 10 : 31, MaxHeight = lines > 1 ? 260 : 31,
        VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center,
    };
    public static TextBox Password() => new() { PasswordChar = '•', MinHeight = 31 };

    public static string VendorVersion(string? source) => source is null ? "Unknown vendor version" : source.StartsWith("file of ", StringComparison.Ordinal) ? "Vendor " + source : "Vendor version " + source;

    /// <summary>The number of an edited file, with the vendor's version that it was made from.</summary>
    public static string? Community(Revision r) => r.CommunityVersion is { } number ? $"Community v{number} from {r.CommunityBase}" : null;

    /// <summary>
    /// Asks whether an edit is a minor or a major change. The first edit of a version of the vendor's file is always 1.0, so there is nothing
    /// to ask. For a file from outside, <paramref name="source"/> is null, and only saving it shows which version it belongs to.
    /// </summary>
    public static (Control? Field, Func<bool> IsMajor) CommunityChoice(RevisionLine line, string? source)
    {
        var numbered = line.Revisions.Where(r => r.CommunityMajor > 0 && (source is null || r.CommunityBase == source)).ToList();
        if (numbered.Count == 0) return (null, () => false);
        var last = numbered.MaxBy(r => (r.CommunityMajor, r.CommunityMinor))!;
        var choice = Choice([(false, source is null ? "Minor change" : $"Minor change, v{last.CommunityMajor}.{last.CommunityMinor + 1}"), (true, source is null ? "Major change" : $"Major change, v{last.CommunityMajor + 1}.0")], false);
        return (Field(source is null ? "Community version" : $"Community version, from {source}", choice), () => (bool)Chosen(choice)!);
    }

    public static ComboBox Choice<T>(IEnumerable<(T Value, string Label)> options, T? selected, Action<T>? changed = null)
    {
        var list = options.ToList();
        var box = new ComboBox { ItemsSource = list.Select(o => o.Label).ToList(), SelectedIndex = Math.Max(0, list.FindIndex(o => Equals(o.Value, selected))), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = list.Select(o => (object?)o.Value).ToList() };
        if (changed is not null) box.SelectionChanged += (_, _) => changed((T)Chosen(box)!);
        return box;
    }
    public static object? Chosen(ComboBox box) => box.SelectedIndex < 0 ? null : ((List<object?>)box.Tag!)[box.SelectedIndex];

    public static Control Empty(string text, params Control?[] actions)
    {
        var column = Col(10, [Text(text, "muted", wrap: true), .. actions]);
        foreach (var c in column.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
        column.Margin = new Thickness(20, 40);
        return column;
    }

    public static Control Picture(AppPictures pictures, string? sha, double size)
    {
        var frame = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        frame[!Border.BorderBrushProperty] = Resource("Line");
        if (sha is null) return frame;
        if (pictures.Get(sha) is { } image) Show(image);
        // Fetched only once it is in sight, as a long list makes its rows while scrolling.
        else frame.AttachedToVisualTree += async (_, _) => { if (frame.Child is null && await pictures.Fetch(sha) is { } fetched) Show(fetched); };
        return frame;

        void Show(Bitmap source) { frame.Background = new SolidColorBrush(Color.Parse("#d6dee5")); frame.Child = new Image { Source = source, Stretch = Stretch.Uniform, StretchDirection = size > 40 ? StretchDirection.DownOnly : StretchDirection.Both }; }
    }

    // ---------------------------------------------------------------- files

    private static IStorageProvider Storage(Visual from) => TopLevel.GetTopLevel(from)!.StorageProvider;

    public static async Task<List<InputFile>> OpenFiles(Visual from, string title, bool many, params string[] patterns)
    {
        var files = await Storage(from).OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = many, FileTypeFilter = patterns.Length == 0 ? null : [new FilePickerFileType(title) { Patterns = patterns }],
        });
        return await ReadAll(files);
    }

    public static async Task<List<InputFile>> OpenFolder(Visual from, string title)
    {
        var folders = await Storage(from).OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count == 0 ? [] : await ReadAll(folders);
    }

    /// <summary>Asks for a folder on this computer or the network. Returns null if the user cancels.</summary>
    public static async Task<string?> PickFolder(Visual from, string title) =>
        (await Storage(from).OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })) is [var folder, ..]
            ? folder.TryGetLocalPath() ?? throw new DeviceRepoException("Choose a folder that this computer can reach by a path.") : null;

    /// <summary>Reads dropped or chosen items. From folders only device files, pictures and documents are taken.</summary>
    public static Task<List<InputFile>> ReadAll(IEnumerable<IStorageItem> items)
    {
        var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
        return Task.Run(() =>
        {
            var result = new List<InputFile>();
            foreach (var path in paths)
                if (Directory.Exists(path))
                    result.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                        .Where(f => Core.Formats.DeviceFileParser.IsKnownDeviceFile(f) || Core.Formats.DeviceFileParser.IsImage(f) || Core.Formats.DeviceFileParser.IsDocument(f) || f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        .Select(f => new InputFile(System.IO.Path.GetFileName(f), File.ReadAllBytes(f))));
                else result.Add(new InputFile(System.IO.Path.GetFileName(path), File.ReadAllBytes(path)));
            return result;
        });
    }

    /// <summary>Asks where to save. Returns false if the user cancels.</summary>
    public static async Task<bool> SaveAs(Visual from, string name, Action<Stream> write)
    {
        var file = await Storage(from).SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = name, DefaultExtension = System.IO.Path.GetExtension(name).TrimStart('.') });
        if (file is null) return false;
        await using var stream = await file.OpenWriteAsync();
        await Task.Run(() => { var buffer = new MemoryStream(); write(buffer); buffer.Position = 0; buffer.CopyTo(stream); });
        return true;
    }

    public static T AcceptFiles<T>(T target, Func<List<InputFile>, Task> take) where T : Control
    {
        DragDrop.SetAllowDrop(target, true);
        target.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None; target.Classes.Set("over", e.DragEffects != DragDropEffects.None); });
        target.AddHandler(DragDrop.DragLeaveEvent, (_, _) => target.Classes.Set("over", false));
        target.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            target.Classes.Set("over", false);
            if (e.DataTransfer.TryGetFiles() is not { } files) return;
            try { await take(await ReadAll(files)); }
            catch (Exception ex) when (ex is DeviceRepoException or IOException or UnauthorizedAccessException) { MainWindow.Of(target)?.Toast(ex.Message, true); }
        });
        return target;
    }

    // ---------------------------------------------------------------- words

    public static string Language(string code) => code switch { "default" => "Neutral", "en" => "English", "de" => "German", "fr" => "French", "it" => "Italian", "es" => "Spanish", "pt" => "Portuguese", _ => code.ToUpperInvariant() };
    public static string Date(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public static string Size(long n) => n < 1024 ? $"{n} B" : n < 1048576 ? $"{n / 1024.0:0.0} KB" : $"{n / 1048576.0:0.0} MB";
    public static string Plural(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";
    public static string Name(Device d) => d.Model ?? d.Ident ?? "Unnamed device";
    public static string Name(DeviceSummary d) => d.Model ?? d.Ident ?? "Unnamed device";
    public static string Join(string separator, params string?[] parts) => string.Join(separator, parts.Where(p => !string.IsNullOrEmpty(p)));
}

/// <summary>Decoded pictures, kept while the app runs.</summary>
internal sealed class AppPictures(Services.AppState state)
{
    private readonly SemaphoreSlim _few = new(4);
    private Repository Repository => state.Repository;
    private readonly Dictionary<string, Bitmap?> _cache = [];

    public Bitmap? Get(string? sha)
    {
        if (sha is null || !Repository.Blobs.Exists(sha)) return null;
        if (_cache.TryGetValue(sha, out var known)) return known;
        Bitmap? image = null;
        try { image = Bitmap.DecodeToWidth(new MemoryStream(Repository.Blobs.Read(sha)), 320); }
        catch (Exception) { /* A damaged picture is shown as none. The decoder has no common exception type. */ }
        if (_cache.Count > 500) _cache.Clear();
        return _cache[sha] = image;
    }

    /// <summary>Gets a picture from the server, unless that is known to be out of reach.</summary>
    public async Task<Bitmap?> Fetch(string sha)
    {
        await _few.WaitAsync();
        try { return state.State is Services.SyncState.Idle or Services.SyncState.Running && await state.TryFetchAsync([sha]) == 0 ? Get(sha) : null; }
        finally { _few.Release(); }
    }
}
