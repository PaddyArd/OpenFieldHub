using Avalonia;
using Avalonia.Platform.Storage;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.GsdLink;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Desktop.Services;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

internal sealed class AddView : UserControl
{
    private readonly MainWindow _main;
    private readonly List<InputFile> _files;
    private readonly StackPanel _list = new(), _result = new();
    private readonly TextBox _notes = Input(hint: "For example where the files came from", lines: 2), _vendor = Input();
    private readonly CheckBox _ours = new() { Content = "These files were changed by us, not released by the vendor" };
    private readonly Button _add;

    public AddView(MainWindow main, List<InputFile>? files = null)
    {
        _main = main;
        _files = files ?? [];
        _add = Ui.Button("Add to library", Import, null, "primary"); _add.HorizontalAlignment = HorizontalAlignment.Right;
        var drop = AcceptFiles(new Border { Classes = { "drop" }, Child = Centre(Icon("upload"), Text("Drop device files, folders, pictures, manuals or zip files here", "h2", true), Text("Vendor, model and ident number are read from the files. Languages and newer releases join the device they belong to. A manual joins the device it is added with.", "muted", true),
            Row(8, Ui.Button("Choose files", async () => Take(await OpenFiles(this, "Device files", true))), Ui.Button("Choose a folder", async () => Take(await OpenFolder(this, "Folder with device files"))))) }, f => { Take(f); return Task.CompletedTask; });
        var types = new Expander { Header = "File types", Content = Text(string.Join(", ", FormatCodes.All.Where(f => f.Code != FormatCodes.Other).Select(f => f.Description)) + ". Any other device file can be stored too, with details entered by hand.", "muted", true) };
        var page = Page(Text("Add files", "h1"), drop, _list, Panel(null, Col(12, Field("Revision notes", _notes), Field("Vendor, if the file does not say", _vendor), _ours, _add), 14), _result, types);
        ((Control)page.Content!).MaxWidth = 1000;
        Content = page;
        Draw();
    }

    private static StackPanel Centre(params Control[] children) { var c = Col(9, children); foreach (var x in children) { x.HorizontalAlignment = HorizontalAlignment.Center; if (x is TextBlock t) t.TextAlignment = TextAlignment.Center; } return c; }
    private void Take(List<InputFile> files) { _files.AddRange(files.Where(f => !_files.Any(x => x.Name == f.Name && x.Data.AsSpan().SequenceEqual(f.Data)))); Draw(); }

    private void Draw()
    {
        _list.Children.Clear();
        // A whole library folder can hold thousands of files, so only name the first ones.
        foreach (var f in _files.Take(60)) _list.Children.Add(Head(Row(10, Text(f.Name, "mono"), Text(Size(f.Data.Length), "muted small")), Ui.Button(null, () => { _files.Remove(f); Draw(); }, "close", "plain", "Leave out " + f.Name)));
        if (_files.Count > 60) _list.Children.Add(Text($"and {_files.Count - 60:N0} more files", "muted"));
        _add.IsEnabled = _files.Count > 0;
    }

    private async Task Import()
    {
        var (repo, files) = (_main.State.Repository, _files.ToList());
        var options = new ImportOptions { Author = _main.State.Author, Notes = _notes.Text, Vendor = _vendor.Text, Modified = _ours.IsChecked == true };
        var results = await Task.Run(() => repo.Import(files, options));
        _files.Clear(); Draw();
        var rows = new StackPanel { Margin = new Thickness(14, 6) };
        foreach (var r in results.OrderBy(r => r.Status is ImportStatus.Failed or ImportStatus.Skipped ? 0 : 1).Take(300))
        {
            var (text, kind) = r.Status switch { ImportStatus.Added => ("New device", "ok"), ImportStatus.NewRevision => ("New revision", "ok"), ImportStatus.NewVariant => ("New version", "ok"), ImportStatus.Picture => ("Picture", "ok"), ImportStatus.Document => ("Document", "ok"), ImportStatus.Duplicate => ("Already there", ""), ImportStatus.Skipped => ("Skipped", "warn"), _ => ("Failed", "bad") };
            var tag = new Border { Width = 104, Child = Tag(text, kind) };
            Control name = r.DeviceId is { } id ? Ui.Button(r.FileName, () => _main.ShowDevice(id), null, "link") : Text(r.FileName, "mono");
            var line = Wrap(tag, name, r.Message is null ? null : Text(r.Message, "muted small", true)); line.Margin = new Thickness(0, 3);
            rows.Children.Add(line);
        }
        _result.Children.Clear();
        _result.Children.Add(Panel(Text($"{Plural(results.Count, "file")} read, {results.Count(r => r.Status is ImportStatus.Added)} new devices", "h2"), rows));
    }
}

internal sealed class LinkView : UserControl
{
    private readonly MainWindow _main;
    private readonly Dictionary<string, (Device Device, Revision Revision)> _chosen = [];
    private readonly StackPanel _picked = new() { Margin = new Thickness(14, 6) }, _found = new() { Margin = new Thickness(14, 6) }, _result = new() { Spacing = 10 };
    private readonly TextBox _search = Input(hint: "Search PROFIBUS devices");
    private readonly Button _build;
    private readonly TextBlock _extendName = Text("A new file is made", "mono");
    private InputFile? _existing;
    private LinkKind _kind = LinkKind.Im153Pa;
    private Repository Repo => _main.State.Repository;

    public LinkView(MainWindow main)
    {
        _main = main;
        var c1 = new CheckBox { Content = Text("Recognise the current C1_Read_Write_supp keyword, which the Siemens tool ignores", wrap: true) };
        ToolTip.SetTip(c1, "The Siemens tool only knows an older keyword, so it leaves out the alarm marker for most newer devices.");
        _build = Ui.Button("Build GSD file", () => Build(c1.IsChecked == true), null, "primary");
        _search.TextChanged += (_, _) => Find();
        Refresh(c1);
    }

    private void Refresh(CheckBox c1)
    {
        var available = Repo.AvailableLinks();
        var ready = LinkBuilder.Variants.Where(v => available.Contains(v.Kind)).ToList();
        var templates = Ui.Button(ready.Count > 0 ? "Replace templates" : "Add templates", async () =>
        {
            var files = await OpenFiles(this, "Siemens GSD tool", true, "*.zip", "*.jar", "*.dat");
            if (files.Count == 0) return;
            _main.Toast($"{Plural(Repo.AddLinkTemplates(files, _main.State.Author), "template")} added.");
            _main.Open("link");
        }, "upload");
        var intro = Text("Behind a Siemens DP/PA-Link or Y-Link, a PROFIBUS master from another vendor sees all devices as one. This puts their GSD files into the one that the master needs, as the Siemens GSD tool does.", "muted", true);
        if (ready.Count == 0) { Content = Page(Head(Text("PROFIBUS link", "h1"), templates), intro, Note("warning", "The Siemens templates are not in the library yet. Add your gsd-tool.zip once, and after a sync every user and computer has them.")); return; }

        _kind = ready[0].Kind;
        var kind = Choice(ready.Select(v => (v.Kind, $"{v.Label}: {v.OrderNumbers}")), _kind, k => { _kind = k; Find(); });
        var clear = Ui.Button(null, () => { _existing = null; _extendName.Text = "A new file is made"; }, "close", "plain", "Make a new file instead");
        var page = Page(Head(Text("PROFIBUS link", "h1"), templates), intro,
            Panel(null, Col(12, Field("Link module", kind), Wrap(Text("Extend an existing file:", "muted"), _extendName, Ui.Button("Choose", async () => { if (await OpenFiles(this, "Combined GSD file", false, "*.gsd", "*.GSD") is [var f]) { _existing = f; _extendName.Text = f.Name; } }), clear), c1), 14),
            Panel(Head(Text("Devices behind the link", "h2"), _build), _picked), _result, Panel(_search, _found));
        ((Control)page.Content!).MaxWidth = 1000;
        Content = page;
        DrawPicked(); Find();
    }

    private void DrawPicked()
    {
        _picked.Children.Clear();
        foreach (var (id, (d, r)) in _chosen) _picked.Children.Add(Head(Wrap(Text(Join(" ", d.Vendor, Name(d))), Text(r.FileName, "mono muted")), Ui.Button(null, () => { _chosen.Remove(id); DrawPicked(); }, "close", "plain", "Remove")));
        if (_chosen.Count == 0) _picked.Children.Add(Text("No devices yet. Add them from the list below.", "muted"));
        _build.IsEnabled = _chosen.Count > 0;
    }

    private void Find()
    {
        _found.Children.Clear();
        var network = LinkBuilder.Variant(_kind).IsPa ? "PROFIBUS PA" : "PROFIBUS DP";
        var items = Repo.Search(new DeviceQuery { Text = _search.Text, Formats = [FormatCodes.Gsd], Networks = [network], Limit = 60 }).Items;
        foreach (var d in items) _found.Children.Add(Head(Wrap(Text(Join(" ", d.Vendor, Name(d))), Text(d.Ident, "mono muted")), Ui.Button("Add", () => Pick(d.Id), "add", "plain")));
        if (items.Count == 0) _found.Children.Add(Text($"No {network} devices match.", "muted"));
    }

    private async Task Pick(string id)
    {
        var detail = Repo.GetDevice(id);
        // One language per variant: the Siemens tool prefers English, then the neutral file.
        var files = detail.Lines.GroupBy(l => l.Variant, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(l => l.Language switch { "en" => 0, "default" => 1, _ => 2 }).First()).Select(l => l.Revisions.First(r => r.Id == l.CurrentId)).ToList();
        var file = files[0];
        if (files.Count > 1)
        {
            var choice = Choice(files.Select(f => (f, f.FileName)), files[0]);
            if (!await Dialogs.Form(this, "Which file of this device?", choice, "Add", () => { })) return;
            file = (Revision)Chosen(choice)!;
        }
        _chosen[file.Id] = (detail.Device, file);
        DrawPicked();
    }

    private async Task Build(bool currentC1)
    {
        await _main.State.FetchAsync(_chosen.Values.Select(c => c.Revision.Sha256));
        var result = Repo.BuildLink(_kind, _chosen.Keys, new LinkOptions { RecogniseCurrentC1Keyword = currentC1 }, _existing);
        _result.Children.Clear();
        var used = string.Join(", ", _chosen.Values.Select(c => c.Revision.FileName));
        var body = Col(8, [.. result.Messages.Select(m => (Control)Note(m.Level switch { MessageLevel.Error => "error", MessageLevel.Warning => "warning", _ => "info" }, Join(": ", m.FileName, m.Text)))]);
        _result.Children.Add(Panel(Head(Text(result.Success ? result.FileName : "No file was made", "h2"),
            !result.Success ? null : Ui.Button("Save as", () => SaveAs(this, result.FileName, s => s.Write(result.Content!)), "export", "primary"),
            !result.Success ? null : Ui.Button("Save in a project", async () =>
            {
                if (await Dialogs.PickProject(_main, "Save in a project", "Save") is not { } project) return;
                Repo.AddFileToProject(project, result.FileName, result.Content!, $"Made with the PROFIBUS link builder from {used}", _main.State.Viewer);
                _main.ShowProject(project);
            }, "project")), body, 12));
        _result.BringIntoView();
    }
}

internal sealed class SettingsView : UserControl
{
    private static readonly (OfflineMode, string)[] OfflineChoices =
        [(OfflineMode.Chosen, "Only what I choose"), (OfflineMode.DeviceFiles, "All device files, without pictures and manuals"), (OfflineMode.Everything, "Everything, with pictures and manuals")];

    public SettingsView(MainWindow main)
    {
        var state = main.State;
        var settings = state.Settings;
        Control server;
        if (state.State is SyncState.NotConnected or SyncState.SignInNeeded)
        {
            TextBox address = Input(settings.Server, "https://server:18443"), user = Input(settings.UserName), password = Password();
            var keep = Choice(OfflineChoices, state.Repository.OfflineMode);
            var connect = Ui.Button("Connect and sync", async () =>
            {
                var url = SyncClient.NormaliseUrl(address.Text ?? "");
                if (!SyncClient.IsProtected(url) && !await Dialogs.Confirm(main, "Connect without encryption?", "This address starts with http, so others on the network could read your password and your files. Use the https address of the server if it has one. It usually ends in :18443.", "Connect anyway")) return;
                state.Repository.OfflineMode = (OfflineMode)Chosen(keep)!;
                try { await state.SignInAsync(address.Text ?? "", user.Text ?? "", password.Text ?? ""); }
                catch (UntrustedCertificateException ex)
                {
                    if (!await Dialogs.TrustCertificate(main, ex)) return;
                    await state.SignInAsync(address.Text ?? "", user.Text ?? "", password.Text ?? "", ex.Fingerprint);
                }
                var report = await state.SyncAsync();
                main.Toast(report is null ? state.StateText ?? "The sync did not finish." : $"Connected. Sent {Plural(report.Sent, "change")} and received {report.Received}.", report is null);
                main.Open("settings");
            }, null, "primary");
            connect.HorizontalAlignment = HorizontalAlignment.Left; connect.IsDefault = true;
            server = Col(12, Text("The app works on its own. Connect it to share the library and projects with others: changes go both ways, and work done offline is sent the next time the server can be reached.", "muted", true), Field("Server address", address), Field("User name", user), Field("Password", password), Field("Files on this computer", keep), Text("The details of all devices and projects always come along. Files that are not kept here are fetched when you open them, and your own files are always kept. You can change this later.", "muted small", true), connect);
        }
        else
        {
            var auto = new CheckBox { Content = "Sync by itself after changes and every 5 minutes", IsChecked = settings.AutoSync };
            auto.IsCheckedChanged += (_, _) => state.Save(state.Settings with { AutoSync = auto.IsChecked == true });
            server = Col(12, Block(2, ("Server", settings.Server, "mono"), ("Signed in as", settings.UserName + (settings.IsAdmin ? " (administrator)" : ""), ""), ("Last sync", state.LastSync is { } t ? Date(t) : null, ""), ("Not sent yet", Plural(state.Unsent, "change"), "")), auto,
                SyncClient.IsProtected(settings.Server!) ? null : Note("warning", "This connection is not encrypted, so others on the network could read your password and your files. Ask for the https address of the server, choose Disconnect, then connect again with it. Your work stays on this computer."),
                state.Warnings.Count == 0 ? null : Note("warning", string.Join("\n", state.Warnings)),
                Ui.Button("Disconnect", async () => { if (await Dialogs.Confirm(main, "Disconnect from the server?", "The library stays on this computer and keeps working. Changes are no longer sent or received.", "Disconnect")) { state.Disconnect(); main.Open("settings"); } }));
            ((StackPanel)server).Children[^1].HorizontalAlignment = HorizontalAlignment.Left;
        }
        if (state is { State: SyncState.CertificateProblem, CertificateProblem: { } problem })
        {
            var again = Ui.Button("Try again", async () => { await state.SyncAsync(); main.Open("settings"); });
            var check = Ui.Button("Check the certificate", async () =>
            {
                if (!await Dialogs.TrustCertificate(main, problem)) return;
                state.TrustCertificate(problem.Fingerprint);
                await state.SyncAsync();
                main.Open("settings");
            }, null, "primary");
            ((StackPanel)server).Children.Insert(0, Col(8, Note("error", $"{problem.Message} Ask the administrator whether the certificate was replaced. Your work is safe on this computer."), Row(8, check, again)));
        }
        Control? files = null;
        if (state.State is not (SyncState.NotConnected or SyncState.SignInNeeded))
        {
            var mode = Choice(OfflineChoices, state.Repository.OfflineMode, m => { state.Repository.OfflineMode = m; main.Open("settings"); _ = state.SyncAsync(); });
            var (count, bytes) = state.Repository.CountUnneeded();
            var free = Ui.Button("Remove them", async () => { var freed = await Task.Run(() => state.Repository.RemoveUnneeded()); main.Toast($"{Size(freed)} freed. The files are still on the server."); main.Open("settings"); });
            files = Panel(Text("Files on this computer", "h2"), Col(12, Field("Keep offline", mode), state.ChoosesOffline ? Text("Use Keep offline on a device, a project, a selection or a search result to choose.", "muted small", true) : null,
                Head(Text($"The library uses {Size(state.Repository.Blobs.TotalSize())} here." + (count > 0 ? $" {Plural(count, "file")} ({Size(bytes)}) {(count == 1 ? "was" : "were")} only fetched to look at." : ""), wrap: true), count > 0 ? free : null)), 14);
        }
        var readers = PdfDocument.IsInstalled ? Choice([(false, "The built-in reader, for PDF, Markdown and text"), (true, "The programs that the system uses")], settings.SystemReaders, s => state.Save(state.Settings with { SystemReaders = s })) : null;
        var kept = Input(state.Repository.GetPrivateVersions(null).ToString()); kept.Width = 90; kept.HorizontalAlignment = HorizontalAlignment.Left;
        var keepThem = Ui.Button("Save", () =>
        {
            if (!int.TryParse(kept.Text, out var count)) throw new DeviceRepoException("Enter a number.");
            state.SetPrivateVersions(count);
            main.Toast($"The latest {Plural(count, "version")} of each private project {(count == 1 ? "is" : "are")} kept.");
        });
        var versions = Col(8, Field($"Versions to keep of each private project, from 1 to {state.Repository.MostPrivateVersions:N0}", Row(8, kept, keepThem)),
            Text(state.HasServer ? "Older ones go to the recycle bin. The choice counts for you on every computer. The administrator sets the highest number, and how many versions of shared projects are kept." : "Older ones are removed when you save a new version.", "muted small", true));
        var theme = Choice([("dark", "Dark"), ("light", "Light"), ("system", "Same as the system")], settings.Theme, t => { state.Save(state.Settings with { Theme = t }); App.ApplyTheme(t); });
        var folder = Ui.Button("Open folder", async () => await TopLevel.GetTopLevel(this)!.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(state.Repository.Folder)));
        var version = typeof(SettingsView).Assembly.GetName().Version!;
        var page = Page(Text("Settings", "h1"), Panel(Text("Server", "h2"), server, 14), files, Panel(Text("Versions of private projects", "h2"), versions, 14), Panel(Text("Mirror to folders", "h2"), new MirrorSettings(main), 14), Panel(Text("Manuals and documents", "h2"), readers is null ? Text("The built-in readers are not installed, so documents open in the programs that the system uses. To add them, run the setup again, or install the readers package on Linux.", "muted", true) : Field("Open with", readers), 14),
            Panel(Text("Appearance", "h2"), Field("Colours", theme), 14),
            Panel(Text("This computer", "h2"), Head(Col(2, Text("The library is kept in", "muted small"), Text(state.Repository.Folder, "mono", true)), folder), 14), Text($"OpenFieldHub {version.ToString(3)}", "muted small"));
        ((Control)page.Content!).MaxWidth = 760;
        Content = page;
    }
}

/// <summary>Where copies of the offline files go, for each type of file.</summary>
internal sealed class MirrorSettings : UserControl
{
    private readonly MainWindow _main;
    private AppState State => _main.State;
    private MirrorOptions Options => State.Settings.Mirror;

    public MirrorSettings(MainWindow main)
    {
        _main = main;
        Action<List<string>> redraw = _ => Avalonia.Threading.Dispatcher.UIThread.Post(Draw);
        AttachedToVisualTree += (_, _) => State.MirrorUpdated += redraw;
        DetachedFromVisualTree += (_, _) => State.MirrorUpdated -= redraw;
        Draw();
    }

    private void Draw()
    {
        var on = new CheckBox { Content = "Copy the files that are kept offline to folders of my choice", IsChecked = Options.Enabled };
        on.IsCheckedChanged += (_, _) => { _ = State.SetMirrorAsync(Options with { Enabled = on.IsChecked == true }); Draw(); };
        var intro = Text("The copies have their real names, so engineering tools can use them. The library itself stays as it is.", "muted small", true);
        if (!Options.Enabled) { Content = Col(12, on, intro); return; }

        var rows = Col(8, [.. Mirror.Types.Select(t => (Control)Destination(t.Type, t.Description))]);
        var layout = Choice([(true, "All in one folder, which suits engineering tools"), (false, "A folder for each vendor and device")], Options.Flat, flat => { _ = State.SetMirrorAsync(Options with { Flat = flat }); });
        var update = Ui.Button("Update now", async () => { if (await State.UpdateMirrorAsync() is { } r) _main.Toast(r.Written + r.Removed == 0 ? "The mirror is up to date." : $"{Plural(r.Written, "file")} written and {r.Removed:N0} removed."); });
        var report = State.MirrorReport;
        var state = Options.Folders.Count == 0 ? "Choose a folder for each type that you want copied." : report is null ? "Not updated yet." : $"{Plural(report.Files, "file")} in the mirror.";
        Content = Col(12, on, intro, rows, Field("Device files and pictures", layout),
            Text("Manuals and documents always get a folder for each device. The app replaces and removes only its own copies, and never one that you changed. Changes that you make in these folders do not reach the library.", "muted small", true),
            report is null || report.Problems.Count == 0 ? null : Note("warning", string.Join("\n", report.Problems.Take(8)) + (report.Problems.Count > 8 ? $"\nand {report.Problems.Count - 8:N0} more" : "")),
            Head(Text(state, wrap: true), Options.Folders.Count == 0 ? null : update));
    }

    private Control Destination(string type, string description)
    {
        var folder = Options.Folders.GetValueOrDefault(type);
        var choose = Ui.Button(folder is null ? "Choose" : "Change", async () => { if (await PickFolder(this, "Folder for " + description) is { } path) await Set(type, path); }, null, "", "Choose the folder for " + description);
        var stop = folder is null ? null : Ui.Button(null, () => Set(type, null), "close", "plain", $"Stop copying {description}. The copies stay in the folder.");
        return Head(Col(1, Text(description), Text(folder ?? "Not copied", folder is null ? "muted small" : "mono small", true)), choose, stop);
    }

    private async Task Set(string type, string? folder)
    {
        var folders = new Dictionary<string, string>(Options.Folders);
        if (folder is null) folders.Remove(type); else folders[type] = folder;
        var update = State.SetMirrorAsync(Options with { Folders = folders });
        Draw();
        await update;
    }
}
