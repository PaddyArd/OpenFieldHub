using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

internal static class Dialogs
{
    /// <summary>Shows a form. If <paramref name="submit"/> fails, the form stays open and says why.</summary>
    public static async Task<bool> Form(Visual from, string title, Control body, string action, Func<Task> submit, bool danger = false, double width = 520, Func<Window, Task<bool>>? leave = null)
    {
        var owner = (Window)TopLevel.GetTopLevel(from)!;
        var error = Note("error", ""); error.IsVisible = false;
        var window = new Window
        {
            Title = title, Width = Math.Min(width, Math.Max(360, owner.Bounds.Width - 40)), SizeToContent = SizeToContent.Height, MaxHeight = Math.Max(320, owner.Bounds.Height - 40), CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = owner.Icon,
        };
        window[!Window.BackgroundProperty] = Resource("Surface");
        var ok = new Button { Content = action, Classes = { danger ? "danger" : "primary" }, IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => window.Close(false);
        ok.Click += async (_, _) =>
        {
            ok.IsEnabled = false; error.IsVisible = false;
            try { await submit(); leave = null; window.Close(true); }
            catch (Exception ex) when (ex is DeviceRepoException or IOException or UnauthorizedAccessException) { ((TextBlock)error.Child!).Text = ex.Message; error.IsVisible = true; ok.IsEnabled = true; }
        };
        window.Closing += async (_, e) =>
        {
            if (leave is not { } ask || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) return;
            e.Cancel = true;
            // Asked once, even if the window is closed again meanwhile.
            leave = _ => Task.FromResult(false);
            if (await ask(window)) { leave = null; window.Close(false); } else leave = ask;
        };
        var buttons = Row(8, cancel, ok); buttons.HorizontalAlignment = HorizontalAlignment.Right; buttons.Margin = new Thickness(20, 0, 20, 18);
        DockPanel.SetDock(buttons, Dock.Bottom);
        window.Content = new DockPanel { Children = { buttons, new ScrollViewer { Content = new Border { Padding = new Thickness(20, 18), Child = Col(12, Text(title, "h2", true), body, error) } } } };
        window.Opened += (_, _) => Dispatcher.UIThread.Post(() => { if (body is TextBox t) t.Focus(); else FindInput(body)?.Focus(); });
        return await window.ShowDialog<bool>(owner);
    }

    private static InputElement? FindInput(Control root) => root switch
    {
        TextBox t => t, Panel p => p.Children.Select(FindInput).FirstOrDefault(i => i is not null), Decorator d => d.Child is null ? null : FindInput(d.Child), _ => null,
    };

    public static Task<bool> Form(Visual from, string title, Control body, string action, Action submit, bool danger = false, double width = 520) =>
        Form(from, title, body, action, () => { submit(); return Task.CompletedTask; }, danger, width);

    public static Task<bool> Confirm(Visual from, string title, string text, string action) => Form(from, title, Text(text, wrap: true), action, () => { }, danger: true);

    /// <summary>Writes the notes of a device in Markdown, with a look at the result.</summary>
    public static Task<bool> EditNotes(Visual from, string? notes, Action<string> save)
    {
        var height = Math.Clamp(((Window)TopLevel.GetTopLevel(from)!).Bounds.Height - 330, 130, 460);
        var text = Input(notes, "What others should know about this device", 5);
        (text.Height, text.MaxHeight) = (height, height);
        text[!TextBox.FontFamilyProperty] = Resource("Mono");
        Avalonia.Automation.AutomationProperties.SetName(text, "Notes about this device");
        var preview = new ScrollViewer { Height = height, IsVisible = false, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var size = Text("", "small muted");
        var refused = Note("error", ""); refused.IsVisible = false;
        void Count() { var n = DeviceNotes.Size(text.Text?.ReplaceLineEndings("\n")); size.Text = $"{Size(n)} of {DeviceNotes.MaxBytes / 1024} KB"; size[!TextBlock.ForegroundProperty] = Resource(n > DeviceNotes.MaxBytes ? "Bad" : "Muted"); }
        text.TextChanged += (_, _) => Count();
        Count();
        Button look = null!;
        look = Ui.Button("Preview", () =>
        {
            var show = !preview.IsVisible;
            if (show) { preview.Content = MarkdownView.Build(DeviceNotes.Read(text.Text), 4); }
            (preview.IsVisible, text.IsVisible) = (show, !show);
            look.Content = Text(show ? "Write" : "Preview");
            if (!show) text.Focus();
        });
        var open = Ui.Button("Open a file", async () =>
        {
            if (await OpenFiles(text, "Markdown", false, "*.md", "*.markdown", "*.txt") is not [var file]) return;
            var problem = file.Data.Length > DeviceNotes.MaxBytes ? $"{file.Name} is larger than {DeviceNotes.MaxBytes / 1024} KB. Add it as a document instead."
                : TextCodec.LooksBinary(file.Data) ? $"{file.Name} is not a text file." : null;
            ((TextBlock)refused.Child!).Text = problem;
            refused.IsVisible = problem is not null;
            if (problem is not null) return;
            var added = TextCodec.Decode(file.Data).Text;
            text.Text = string.IsNullOrWhiteSpace(text.Text) ? added : text.Text.TrimEnd() + "\n\n" + added;
            if (preview.IsVisible) preview.Content = MarkdownView.Build(DeviceNotes.Read(text.Text), 4);
        }, tip: "Add the text of a Markdown file");
        var first = text.Text ?? "";
        return Form(from, "Notes", Col(10, Head(Wrap(look, open), size), new Panel { Children = { text, preview } }, refused, Text("# Heading   **bold**   - list   1. steps   [link](https://…)   | table |", "mono small muted", true)), "Save",
            () => { save(text.Text ?? ""); return Task.CompletedTask; }, width: 760,
            leave: async window => (text.Text ?? "") == first || await Confirm(window, "Leave without saving?", "Your changes to these notes will be lost.", "Leave"));
    }

    /// <summary>Asks whether a certificate is the server's own. A changed one needs a tick as well, so that nobody confirms it by habit.</summary>
    public static Task<bool> TrustCertificate(Visual from, UntrustedCertificateException problem)
    {
        var changed = problem.Confirmed is not null;
        var tick = new CheckBox { Content = Text("The administrator has told me that the certificate was replaced", wrap: true) };
        return Form(from, changed ? "The server's certificate has changed" : "Is this your server?", Col(12,
            changed ? Note("error", "Someone may be posing as the server to read your password and files. Do not go on unless you know why it changed.") : null,
            Text(problem.Reason, wrap: true),
            Text("Compare this fingerprint with the one that the administrator sees on the server's web page under Connection. If they are the same, the connection is safe.", wrap: true),
            Field("SHA-256 fingerprint", Text(problem.Fingerprint, "mono", true)),
            changed ? Field("Confirmed before", Text(problem.Confirmed!, "mono", true)) : null,
            changed ? tick : Text("The app remembers this certificate and does not ask again unless it changes.", "muted small", true)),
            "Trust this certificate", () => { if (changed && tick.IsChecked != true) throw new DeviceRepoException("Ask the administrator first, then tick the box."); }, danger: changed);
    }

    public static readonly (string, string)[] AccessChoices =
        [(Access.Private, "Only you and administrators"), (Access.View, "Everyone with access to the server can open, copy and export it"), (Access.Edit, "Everyone with access to the server can change it")];

    public static async Task<Project?> NewProject(MainWindow main)
    {
        var (body, read) = ProjectFields(null);
        var access = Choice(AccessChoices, Access.Private);
        ((StackPanel)body).Children.Add(Field("Who can use it after a sync", access));
        Project? made = null;
        await Form(main, "New project", body, "Create", () => made = main.State.Repository.CreateProject(read() with { Access = (string)Chosen(access)! }, main.State.Viewer));
        return made;
    }

    /// <summary>Shows the devices in a PLC project, and makes a project from the files that are ticked or chosen.</summary>
    public static async Task<Project?> FromPlc(MainWindow main, string fileName, PlcPreview plc)
    {
        var picks = new List<Func<PlcChoice?>>();
        var rows = Col(0);
        foreach (var match in plc.Matches)
        {
            Control? pick = null;
            if (match.Options is [var only])
            {
                var tick = new CheckBox { IsChecked = match.Suggested == 0, Content = Text(only.Label, wrap: true) };
                picks.Add(() => tick.IsChecked == true ? Pick(match, 0) : null);
                pick = tick;
            }
            else if (match.Options.Count > 1)
            {
                var choice = Choice([((int?)null, match.Suggested is null ? "Choose a file…" : "None"), .. match.Options.Select((o, i) => ((int?)i, o.Label))], match.Suggested);
                Avalonia.Automation.AutomationProperties.SetName(choice, "File for " + match.Title);
                picks.Add(() => Chosen(choice) is int i ? Pick(match, i) : null);
                pick = choice;
            }
            var uses = Text(string.Join(", ", match.Uses.Take(4)) + (match.Uses.Count > 4 ? $" and {match.Uses.Count - 4} more" : ""), "small", true);
            if (match.Uses.Count > 4) ToolTip.SetTip(uses, string.Join("\n", match.Uses));
            var row = new Border { Padding = new Thickness(14, 8), Child = Col(3, Text(match.Title, "h2", true), match.Details.Length > 0 ? Text(match.Details, "muted small", true) : null, match.Uses.Count > 0 ? uses : null, pick, match.Problem is null ? null : Text(match.Problem, "muted small", true)) };
            if (rows.Children.Count % 2 == 0) row[!Border.BackgroundProperty] = Resource("Window");
            rows.Children.Add(row);
        }
        var (fields, read) = ProjectFields(new Project { Name = plc.Name, Plc = plc.Plc, Description = plc.Description });
        var summary = $"{plc.Kind}: {Plural(plc.Matches.Sum(m => m.Uses.Count), "device")} of {Plural(plc.Matches.Count, "type")}. The PLC file itself is not kept.";
        var access = Choice(AccessChoices, Access.Private);
        Project? made = null;
        // In a control of their own, the fields do not take the focus, which would scroll the list of devices out of sight.
        await Form(main, "New project from " + fileName, Col(12, [Text(summary, "muted small", true), .. plc.Notes.Select(n => Text(n, "muted small", true)), Panel(null, rows), new ContentControl { Content = fields }, Field("Who can use it after a sync", access)]), "Create project", () =>
            made = main.State.Repository.CreatePlcProject(read() with { Access = (string)Chosen(access)! }, picks.Select(p => p()).OfType<PlcChoice>(), main.State.Viewer), width: 760);
        return made;

        static PlcChoice Pick(PlcMatch match, int i) => new(match.Options[i].RevisionId, match.Options[i].File, string.Join(", ", match.Uses));
    }

    public static (Control Body, Func<ProjectChanges> Read) ProjectFields(Project? p)
    {
        TextBox name = Input(p?.Name), number = Input(p?.Number), customer = Input(p?.Customer), site = Input(p?.Site), area = Input(p?.Area), plc = Input(p?.Plc), description = Input(p?.Description, lines: 3);
        return (Col(12, Field("Name", name), Pair(Field("Project number", number), Field("Customer", customer)), Pair(Field("Site", site), Field("Process / plant area", area)), Field("PLC name / ID", plc), Field("Description", description)),
            () => new ProjectChanges { Name = name.Text ?? "", Number = number.Text ?? "", Customer = customer.Text ?? "", Site = site.Text ?? "", Area = area.Text ?? "", Plc = plc.Text ?? "", Description = description.Text ?? "" });

        static Grid Pair(Control left, Control right)
        {
            Grid.SetColumn(right, 2);
            return new Grid { ColumnDefinitions = new("*,12,*"), Children = { left, right } };
        }
    }

    /// <summary>Adds devices or exact revisions to a project that the user picks.</summary>
    public static async Task AddToProject(MainWindow main, IReadOnlyCollection<string> devices, IReadOnlyCollection<string> revisions)
    {
        var repo = main.State.Repository;
        var device = devices.Count == 1 ? repo.GetDevice(devices.First()) : null;
        var (versions, read) = device is null ? default : VersionTree(device.Lines, [.. Repository.ForProject(device).Select(l => l.CurrentId)]);
        var id = await PickProject(main, "Add to project", "Add", devices.Count == 0 ? null : versions is not null ? "The files stay the same until you update them in the project."
            : "The latest vendor version of each device is added, and stays the same until you update it in the project. To choose another version, open the device.", versions, () => { if (versions is not null) (devices, revisions) = ([], read()); });
        if (id is null) return;
        var added = repo.AddDevicesToProject(id, devices, main.State.Viewer) + repo.AddRevisionsToProject(id, revisions, main.State.Viewer);
        main.Toast(added > 0 ? $"{Plural(added, "file")} added to the project." : "These files are already in the project.");
    }

    public static async Task<string?> PickProject(MainWindow main, string title, string action, string? note = null, Control? more = null, Action? check = null)
    {
        var list = main.State.Repository.ListProjects(main.State.Viewer).Where(p => p.CanEdit).ToList();
        if (list.Count == 0 && more is null) return (await NewProject(main))?.Id;
        var choice = Choice([.. list.Select(p => ((string?)p.Project.Id, Join(", ", p.Project.Name, p.Project.Number))), (null, "New project…")], list.FirstOrDefault()?.Project.Id);
        if (!await Form(main, title, Col(10, Field("Project", choice), more, note is null ? null : Text(note, "muted small", true)), action, check ?? (() => { }))) return null;
        return Chosen(choice) as string ?? (await NewProject(main))?.Id;
    }

    /// <summary>
    /// Ticks for the versions of a device: the vendor's versions, with the community variants below each. Ticking a version ticks all
    /// below it. There is no body if there is only one file, because then there is nothing to choose.
    /// </summary>
    private static (Control? Body, Func<List<string>> Read) VersionTree(List<RevisionLine> lines, List<string> ticked)
    {
        var count = lines.Sum(l => l.Revisions.Count);
        var leaves = new List<(CheckBox Box, string Id)>();
        var branches = new List<(CheckBox Box, List<CheckBox> Below)>();
        if (count < 2) return (null, () => []);
        var tree = Branch("All versions", () => lines.Count == 1 ? Versions(lines[0]) : [.. lines.Select(l => Branch(Join(", ", l.Variant, Language(l.Language)), () => Versions(l), true))], true);
        Show();
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(5), Child = new ScrollViewer { MaxHeight = 260, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = tree } };
        frame[!Border.BorderBrushProperty] = Resource("Line2"); frame[!Border.BackgroundProperty] = Resource("Window");
        return (Field("Versions", frame), () => leaves.Where(l => l.Box.IsChecked == true).Select(l => l.Id).ToList() is { Count: > 0 } all ? all : throw new DeviceRepoException("Tick at least one version."));

        List<Control> Versions(RevisionLine l) => [.. l.Revisions.GroupBy(r => r.SourceVersion).Select(version =>
        {
            var all = version.ToList();
            if (all.Count == 1 && all[0].Origin != Origins.Modified) return Leaf(l, all[0], VendorVersion(version.Key));
            string Name(Revision r) => r.Origin != Origins.Modified ? "Vendor file" : r.CommunityVersion is { } own ? "Community v" + own : "Edited";
            return Branch(VendorVersion(version.Key), () => [.. all.Select(r => Leaf(l, r, Name(r) + (all.Count(x => Name(x) == Name(r)) > 1 ? $", added {Date(r.CreatedAt)}" : "")))], count <= 12 || all.Any(r => ticked.Contains(r.Id)));
        })];

        Control Leaf(RevisionLine l, Revision r, string label)
        {
            var note = r.Notes is null ? null : Text(r.Notes.Split('\n')[0].Trim(), "muted small", true);
            var box = new CheckBox { IsChecked = ticked.Contains(r.Id), Margin = new Thickness(26, 0, 0, 0), Content = Wrap(Text(label), r.Id == l.CurrentId ? Tag("Current", "current") : null, note) };
            box.Click += (_, _) => Show();
            leaves.Add((box, r.Id));
            return box;
        }

        Control Branch(string label, Func<List<Control>> make, bool open)
        {
            var from = leaves.Count;
            var below = new StackPanel { Margin = new Thickness(26, 0, 0, 0), IsVisible = open };
            below.Children.AddRange(make());
            var mine = leaves.Skip(from).Select(x => x.Box).ToList();
            var box = new CheckBox { Content = Text(label) };
            // A filled box stands for some of them, and ticking it takes them all.
            box.Click += (_, _) => { var on = !mine.All(x => x.IsChecked == true); foreach (var x in mine) x.IsChecked = on; Show(); };
            branches.Add((box, mine));
            Button fold = null!;
            fold = Ui.Button(null, () => { below.IsVisible = !below.IsVisible; Turn(); }, "open", "plain", "Show or hide what is below " + label);
            (fold.Padding, fold.MinHeight, fold.MinWidth, fold.Width, fold.Height) = (new Thickness(3), 0, 0, 24, 24);
            Turn();
            return Col(0, Row(2, fold, box), below);
            void Turn() => ((Control)fold.Content!).RenderTransform = new Avalonia.Media.RotateTransform(below.IsVisible ? 90 : 0);
        }

        void Show() { foreach (var (box, below) in branches) box.IsChecked = below.All(x => x.IsChecked == true) ? true : below.Any(x => x.IsChecked == true) ? null : false; }
    }

    public static async Task<List<string>?> ChooseVersions(MainWindow main, DeviceDetail device, List<string> ticked)
    {
        var (tree, read) = VersionTree(device.Lines, ticked);
        List<string>? ids = null;
        return await Form(main, "Choose versions", Col(10, Text(Name(device.Device), wrap: true), tree), "Save", () => { ids = read(); }) ? ids : null;
    }

    /// <param name="basket">What was chosen for each device. Without it, a single device asks for the versions here.</param>
    public static async Task Export(MainWindow main, List<string> ids, Dictionary<string, List<string>?>? basket = null)
    {
        var lines = ids.Count == 1 && basket is null ? main.State.Repository.GetDevice(ids[0]).Lines : [];
        var (versions, ticked) = VersionTree(lines, [.. lines.Select(l => l.CurrentId)]);
        var flat = Choice([(false, "One folder per vendor and device"), (true, "All files in one folder, for import into an engineering tool")], false);
        var all = new CheckBox { Content = "Also older vendor versions and community variants", IsVisible = ids.Count != 1 && basket is null };
        var (extras, read) = Supporting(main.State.Repository.GetSupporting(ids), new(true, true));
        var missing = 0;
        ExportOptions options = new();
        if (!await Form(main, $"Export {(basket is null ? "" : "the basket, ")}{Plural(ids.Count, "device")}", Col(12, Field("Folders", flat), versions, all, extras), "Export", async () =>
        {
            options = new ExportOptions { Flat = (bool)Chosen(flat)!, AllRevisions = all.IsChecked == true, Chosen = basket is not null ? [.. basket.Values.OfType<List<string>>().SelectMany(x => x)] : versions is null ? [] : ticked(), Pictures = read().Pictures, Documents = read().Documents };
            missing = await Fetch(main, main.State.Repository.NeededForExport(ids, options));
        })) return;
        if (await SaveAs(main, $"device-files-{DateTime.Now:yyyy-MM-dd}.zip", s => main.State.Repository.Export(ids, s, options))) Saved(main, "The export was saved.", missing);
    }

    /// <summary>Gets everything for an export. Returns how many pictures and documents could not be had.</summary>
    public static async Task<int> Fetch(MainWindow main, NeededContents needed)
    {
        await main.State.FetchAsync(needed.Files);
        return await main.State.TryFetchAsync(needed.Supporting);
    }

    public static void Saved(MainWindow main, string text, int missing) =>
        main.Toast(missing == 0 ? text : $"{text} {Plural(missing, "picture or document", "pictures and documents")} could not be fetched and {(missing == 1 ? "is" : "are")} not in it.", missing > 0);

    /// <summary>Ticks for the pictures and documents of a selection, where there are any.</summary>
    public static (Control? Body, Func<OfflineChoice> Read) Supporting(Supporting s, OfflineChoice first)
    {
        var pictures = new CheckBox { Content = $"Pictures ({s.Pictures:N0}, {Size(s.PictureBytes)})", IsChecked = first.Pictures, IsVisible = s.Pictures > 0 };
        var documents = new CheckBox { Content = $"Manuals and documents ({s.Documents:N0}, {Size(s.DocumentBytes)})", IsChecked = first.Documents, IsVisible = s.Documents > 0 };
        return (s.Pictures + s.Documents == 0 ? null : Col(2, pictures, documents), () => new(pictures.IsChecked == true, documents.IsChecked == true));
    }

    /// <summary>Chooses whether devices or projects are kept on this computer, and with what.</summary>
    public static async Task KeepOffline(MainWindow main, IReadOnlyCollection<string> ids, string what)
    {
        var repo = main.State.Repository;
        var now = ids.Select(repo.GetOffline).ToList();
        var kept = now.All(o => o is not null);
        var choice = Choice([(true, "Keep on this computer, and up to date"), (false, "Leave on the server, and fetch when opened")], true);
        var (extras, read) = Supporting(repo.GetSupporting(ids), now is [{ } one] ? one : new(true, true));
        choice.SelectionChanged += (_, _) => { if (extras is not null) extras.IsVisible = (bool)Chosen(choice)!; };
        var body = Col(12, Field($"Files of {what}", choice), extras, Text(kept ? "Files that were not sent to the server yet always stay here." : "The details of every device are here in any case. This is about the files themselves.", "muted small", true));
        if (!await Form(main, "Keep offline", body, "Save", () => { })) return;
        if ((bool)Chosen(choice)!)
        {
            repo.KeepOffline(ids, read());
            var report = await main.State.SyncAsync();
            main.Toast(report is null ? "Chosen. The files are fetched as soon as the server can be reached." : $"Kept on this computer. {Plural(report.FilesReceived, "file")} fetched.");
        }
        else
        {
            var freed = await Task.Run(() => repo.ReleaseOffline(ids));
            main.Toast(freed > 0 ? $"Left on the server. {Size(freed)} freed on this computer." : "Left on the server. Nothing had to be removed from this computer.");
        }
        main.RefreshView();
    }

    /// <summary>Saves a device file, and offers the pictures and documents that go with it.</summary>
    public static async Task SaveRevision(MainWindow main, Revision r)
    {
        var repo = main.State.Repository;
        var detail = repo.GetDevice(r.DeviceId);
        var extras = detail.Documents.Concat(detail.Pictures.Where(p => p.Sha256 is not null))
            .Select(a => (Id: a.Id, Box: new CheckBox { Content = Wrap(Text(a.Caption ?? a.FileName, wrap: true), Text(a.Sha256 is null ? "web link" : Size(a.Size), "muted small")) })).ToList();
        if (extras.Count > 0 && !await Form(main, "Save as", Col(6, [Text(r.FileName, "mono", true), Text("Also save, together in one zip", "muted small"), .. extras.Select(e => e.Box)]), "Save", () => { })) return;
        var chosen = extras.Where(e => e.Box.IsChecked == true).Select(e => e.Id).ToHashSet();
        if (chosen.Count == 0) { await main.State.FetchAsync([r.Sha256]); await SaveAs(main, r.FileName, s => s.Write(repo.GetContent(r))); return; }
        var missing = await Fetch(main, new([r.Sha256], [.. detail.Documents.Concat(detail.Pictures).Where(a => chosen.Contains(a.Id)).Select(a => a.Sha256).OfType<string>()]));
        if (await SaveAs(main, System.IO.Path.GetFileNameWithoutExtension(r.FileName) + ".zip", s => repo.ExportFile(r.Id, chosen, s))) Saved(main, "The files were saved.", missing);
    }

    public static async Task SaveAttachment(MainWindow main, Attachment a)
    {
        await main.State.FetchAsync([a.Sha256!]);
        await SaveAs(main, a.FileName, s => s.Write(main.State.Repository.Blobs.Read(a.Sha256!)));
    }
}
