using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using DeviceRepo.Core.PlcProjects;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

internal sealed class ProjectsView : UserControl, IRefreshable
{
    private readonly MainWindow _main;
    private readonly TextBox _search = Input(hint: "Search projects");
    public ProjectsView(MainWindow main) { _main = main; _search.Width = 220; _search.TextChanged += (_, _) => Draw(); Refresh(); }

    private readonly WrapPanel _cards = new() { ItemSpacing = 12, LineSpacing = 12 };
    private List<ProjectSummary> _all = [];

    public void Refresh()
    {
        _all = _main.State.Repository.ListProjects(_main.State.Viewer);
        (_search.Parent as Panel)?.Children.Remove(_search);
        Content = Page([Head(Text("Projects", "h1"), _search, Ui.Button("Import package", Import, "upload"), Ui.Button("From PLC file", FromPlc, "project", tip: "Finds the devices in a Logix, TIA Portal, SIMATIC Manager, Mitsubishi or Omron file, and their device files in the library"), Ui.Button("New project", async () => { if (await Dialogs.NewProject(_main) is { } p) _main.ShowProject(p.Id); }, "add", "primary")),
            .. DeletionRequests.Notes(_main), _all.Count > 0 ? Detach(_cards) : Panel(null, Empty("A project keeps the exact device files used on a job, so you can open or export the same set later. Create one here, or select devices in the Library and add them to a project."))]);
        Draw();
    }

    private static T Detach<T>(T control) where T : Control { (control.Parent as Panel)?.Children.Remove(control); return control; }

    private void Draw()
    {
        _cards.Children.Clear();
        foreach (var s in _all.Where(s => Join(" ", s.Project.Name, s.Project.Number, s.Project.Customer, s.Project.Site, s.Project.Area, s.Project.Plc, s.Project.Description, s.Project.Owner).Contains(_search.Text ?? "", StringComparison.OrdinalIgnoreCase)))
        {
            var p = s.Project;
            var card = new Button
            {
                Classes = { "card" }, Width = 316,
                Content = Col(7, Head(Text(p.Name, "h2"), Access(p)), Text(Join("  ·  ", p.Number, p.Customer, p.Site, p.Area) is { Length: > 0 } t ? t : " ", "muted small", true),
                    Wrap(Text(Plural(s.FileCount, "file"), "small"), s.Version is null ? null : Tag("Version " + s.Version), s.NewerCount > 0 ? Tag(Plural(s.NewerCount, "newer revision"), "warn") : null, s.ChoiceCount > 0 ? Tag(Plural(s.ChoiceCount, "file") + " to choose", "bad") : null, s.Unsynced && _main.State.Settings.Server is not null ? Tag("Not sent") : null),
                    Text($"{p.Owner ?? "On this computer"}, changed {Date(p.UpdatedAt)}", "muted small")),
            };
            card.Click += (_, _) => _main.ShowProject(p.Id);
            _cards.Children.Add(card);
        }
    }

    public static Border Access(Project p) => p.Access switch { Core.Storage.Access.View => Tag("Shared, view only", "ok"), Core.Storage.Access.Edit => Tag("Shared", "ok"), _ => Tag("Private") };

    private async Task Import()
    {
        if (await OpenFiles(this, "Project package", false, "*.zip") is not [var file]) return;
        var (repo, viewer) = (_main.State.Repository, _main.State.Viewer);
        var project = await Task.Run(() => repo.ImportProject(file.Data, viewer));
        _main.Toast($"{project.Name} was imported.");
        _main.ShowProject(project.Id);
    }

    private async Task FromPlc()
    {
        if (await OpenFiles(this, "PLC project", false, PlcProjectReader.Patterns) is not [var file]) return;
        var repo = _main.State.Repository;
        if (await Dialogs.FromPlc(_main, file.Name, await Task.Run(() => repo.ReadPlcProject(file))) is { } project) _main.ShowProject(project.Id);
    }
}

internal sealed class ProjectView : UserControl, IRefreshable
{
    private readonly MainWindow _main;
    private readonly string _id;
    private readonly HashSet<string> _picked = [];
    private Repository Repo => _main.State.Repository;
    private Viewer Viewer => _main.State.Viewer;

    public ProjectView(MainWindow main, string id) { (_main, _id) = (main, id); Refresh(); }

    public void Refresh()
    {
        var detail = Repo.GetProject(_id, Viewer);
        var (p, files, canEdit, isOwner) = detail;
        var asked = _main.State.Requests.Any(r => r.ProjectId == _id && r.State == RequestStates.Open);
        _picked.IntersectWith(files.Select(f => f.Item.Id));
        var head = Head(Lead(Ui.Button(null, _main.GoBack, "back", "plain", "Back"), Text(p.Name, "h1", true), ProjectsView.Access(p), detail.Version is null ? null : Tag($"Version {detail.Version}{(detail.IsSaved ? "" : ", changed since")}", detail.IsSaved ? "ok" : "warn")),
            _main.State.ChoosesOffline ? Ui.Button(Repo.GetOffline(_id) is null ? "Keep offline" : "Kept offline", () => Dialogs.KeepOffline(_main, [_id], "this project"), "offline") : null, isOwner ? Ui.Button("Share", () => Share(p), "share") : null, canEdit ? Ui.Button("Edit", () => Edit(p), "edit") : null, canEdit ? Ui.Button("Save version", () => Versions.Save(_main, _id), "document") : null, Ui.Button("Copy", () => Copy(p), "copy"),
            Ui.Button("Export", () => Versions.Export(_main, _id, p.Name), "export", "primary"), detail.MayDelete ? Ui.Button(null, () => Delete(p), "trash", "plain", "Delete this project") : _main.State.HasServer && !asked ? Ui.Button("Ask to delete", () => DeletionRequests.Ask(_main, p), "trash", "plain") : null);
        var block = Block(3, [("Project number", p.Number, "mono"), ("Customer", p.Customer, ""), ("Site", p.Site, ""), ("Process / plant area", p.Area, ""), ("PLC name / ID", p.Plc, ""), ("Owner", p.Owner ?? "On this computer", ""), ("Changed", Join(", ", Date(p.UpdatedAt), p.UpdatedBy), "wide"), .. p.Description is null ? Array.Empty<(string, string?, string)>() : [("Description", p.Description, "wide")]]);
        var notes = new List<Control?>();
        foreach (var group in files.Where(f => f.ChoiceGroup is not null).GroupBy(f => f.ChoiceGroup).Select(g => g.ToList()))
        {
            var column = Col(8, Text($"{(group[0].Device is { } d ? Name(d) : group[0].Item.FileName)}: two people moved this file to different revisions. Which one belongs in the project?", wrap: true));
            foreach (var f in group)
                column.Children.Add(Head(Col(0, Text(f.Item.FileName, "mono"), Text(Join("  ·  ", f.Revision?.Notes, f.Revision is null ? null : Date(f.Revision.CreatedAt), "chosen by " + (f.Item.AddedBy ?? "unknown")), "small", true)), canEdit ? Ui.Button("Keep this one", () => { Repo.ChooseProjectFile(_id, f.Item.Id, false, Viewer); Refresh(); }) : null));
            column.Children.Add(Wrap(Ui.Button("Compare them", () => _main.ShowCompare(group[0].Item.RevisionId!, group[1].Item.RevisionId!)), canEdit ? Ui.Button("Keep both", () => { Repo.ChooseProjectFile(_id, group[0].Item.Id, true, Viewer); Refresh(); }) : null));
            notes.Add(Note("error", column));
        }
        var doubtful = files.Select(f => f.Trust?.State).OfType<string>().Where(TrustStates.NeedsCheck).GroupBy(s => s).OrderBy(g => TrustStates.Rank(g.Key)).ToList();
        if (doubtful.Count > 0) notes.Add(Note(doubtful[0].Key == TrustStates.Broken ? "error" : "warning", $"Check these files before you use them on a machine: {string.Join(", ", doubtful.Select(g => $"{g.Count()} {TrustStates.Label(g.Key)}"))}."));
        var misfits = files.Count(f => f.Firmware?.State == FirmwareStates.Out);
        if (misfits > 0) notes.Add(Note("error", $"The installed firmware of {Plural(misfits, "device")} is outside the range that the file is for. Use another revision of the file, or check the firmware."));
        var newer = files.Count(f => f.Newer is not null);
        var edited = files.Count(f => f.Newer is not null && f.Revision?.Origin == Origins.Modified);
        if (newer > 0) notes.Add(Note("warning", Head(Text($"The library has newer revisions of {Plural(newer, "file")}. The project keeps its own until you update.{(edited > 0 && canEdit ? $" Update all leaves out {Plural(edited, "community variant")}. Look at What changed and update those one by one." : "")}", wrap: true), canEdit && newer > edited ? Ui.Button("Update all", () => { Repo.UpdateProjectFiles(_id, null, Viewer); Refresh(); }, "sync") : null)));

        var remove = Ui.Button("Remove", () => { Repo.RemoveFromProject(_id, _picked.ToList(), Viewer); Refresh(); }, "trash", "danger"); remove.IsVisible = _picked.Count > 0;
        var table = Panel(Head(Text(Plural(files.Count, "file"), "h2"), canEdit ? remove : null, canEdit ? Ui.Button("Add a project file", AddFile, "upload", tip: "A file only this project needs, such as a combined link GSD. It does not go into the library.") : null, canEdit ? Ui.Button("Add from library", () => _main.Open("browse"), "add") : null),
            files.Count == 0 ? Empty("Select devices in the Library, then choose Add to project.") : new ItemsControl { ItemsSource = files.Select((f, i) => FileRow(f, i, canEdit, remove)).ToList() });
        Content = Page([head, .. DeletionRequests.Notes(_main, _id), block, .. notes, table, Versions.Panel(_main, _id, p.Name, canEdit)]);
    }

    private Control FileRow(ProjectFile f, int index, bool canEdit, Button remove)
    {
        var tick = new CheckBox { IsChecked = _picked.Contains(f.Item.Id), IsVisible = canEdit, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(tick, "Select " + f.Item.FileName);
        tick.IsCheckedChanged += (_, _) => { if (tick.IsChecked == true) _picked.Add(f.Item.Id); else _picked.Remove(f.Item.Id); remove.IsVisible = _picked.Count > 0; };
        var name = f.Device is null ? Text("Made for this project", "muted") : (Control)Ui.Button(Join(" ", f.Device.Vendor, Name(f.Device)), () => _main.ShowDevice(f.Device.Id), null, "link");
        name.HorizontalAlignment = HorizontalAlignment.Left;
        if (name is Button { Content: TextBlock label }) label.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var facts = Wrap(Text(f.Item.FileName, "mono"), f.Device is null ? null : Pill(f.Device.Format), f.Revision?.Origin == Origins.Modified ? Tag("Edited") : null, f.Trust is null ? null : TrustTag(f.Trust.State),
            Text(f.Revision is null ? Size(f.Item.Size) : Join(", ", f.Revision.VendorRevision, Community(f.Revision), Date(f.Revision.CreatedAt)), "muted small"), FirmwareTag(f));
        var main = Head(Lead(tick, Col(2, name, facts, f.Item.Note is null ? null : Text(f.Item.Note, "small", true))),
            f.Newer is null ? null : Ui.Button("What changed", () => _main.ShowCompare(f.Item.RevisionId!, f.Newer.Id), "compare"), f.Newer is null || !canEdit ? null : Ui.Button("Update", () => { Repo.UpdateProjectFiles(_id, [f.Item.Id], Viewer); Refresh(); }, "sync"),
            canEdit && f.Device is not null ? Ui.Button("Firmware", () => EditFirmware(f), "fits", "plain", "Enter the firmware that is in the device") : null, canEdit ? Ui.Button("Note", () => EditNote(f), "edit", "plain") : null, Ui.Button(null, async () => { await _main.State.FetchAsync([f.Item.Sha256]); await SaveAs(this, f.Item.FileName, s => s.Write(Repo.GetProjectFile(_id, f.Item.Id, Viewer).Content)); }, "export", "plain", "Save " + f.Item.FileName));
        var row = new Border { Padding = new Thickness(14, 7, 8, 7), Child = main };
        if (index % 2 == 0) row[!Border.BackgroundProperty] = Resource("Window");
        return row;
    }

    private async Task EditNote(ProjectFile f)
    {
        var note = Input(f.Item.Note, lines: 2);
        if (await Dialogs.Form(this, "Note", Field("For example the station or cabinet", note), "Save", () => Repo.SetProjectNote(_id, f.Item.Id, note.Text, Viewer))) Refresh();
    }

    private async Task EditFirmware(ProjectFile f)
    {
        var installed = Input(f.Item.Installed);
        installed.MaxLength = Mark.MostInText;
        var (stated, typed, _) = f.Trust!.Firmware;
        var known = typed is not null ? $"Typed in for this file: {typed}." : stated is not null ? $"The file states {stated}." : "Nothing says yet which firmware this file is for.";
        if (await Dialogs.Form(this, "Installed firmware", Col(12, Text(f.Item.FileName, "mono", true), Field("Firmware in the device, for example V2.1", installed), Text(known + " To enter a range, open the device and choose Fits.", "muted small", true)), "Save",
            () => Repo.SetInstalledFirmware(_id, f.Item.Id, installed.Text, Viewer))) Refresh();
    }

    private async Task AddFile() { foreach (var f in await OpenFiles(this, "Project files", true)) Repo.AddFileToProject(_id, f.Name, f.Data, null, Viewer); Refresh(); }

    private async Task Share(Project p)
    {
        var access = Choice(Dialogs.AccessChoices, p.Access);
        var text = _main.State.Settings.Server is null ? "This computer is not connected to a server yet. The choice takes effect once it is, after a sync." : "The choice takes effect with the next sync. Once a project was shared, only an administrator can delete it. For someone without access to the server, export the project and send them the package.";
        if (!await Dialogs.Form(this, "Share this project", Col(12, Field("Who can use it", access), Text(text, "muted small", true)), "Save", () => Repo.ChangeProject(_id, new ProjectChanges { Access = (string)Chosen(access)! }, Viewer))) return;
        Refresh();
        _ = _main.State.SyncAsync();
    }

    private async Task Edit(Project p)
    {
        var (body, read) = Dialogs.ProjectFields(p);
        if (await Dialogs.Form(this, "Edit project", body, "Save", () => Repo.ChangeProject(_id, read(), Viewer))) Refresh();
    }

    private async Task Copy(Project p)
    {
        var name = Input(p.Name + " (copy)"); Project? copy = null;
        if (await Dialogs.Form(this, "Copy this project", Field("Name of the copy", name), "Copy", () => copy = Repo.CopyProject(_id, name.Text, Viewer))) _main.ShowProject(copy!.Id);
    }

    private async Task Delete(Project p)
    {
        if (!await Dialogs.Confirm(this, "Delete this project?", $"{p.Name} will be gone{(p.Access == Core.Storage.Access.Private ? "" : " for everyone it is shared with")}. The device files stay in the library.{(_main.State.HasServer ? " You can restore the project from the recycle bin." : "")}", "Delete")) return;
        Repo.DeleteProject(_id, Viewer); _main.Open("projects");
    }
}
