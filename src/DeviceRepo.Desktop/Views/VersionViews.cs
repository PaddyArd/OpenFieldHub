using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DeviceRepo.Core.Storage;
using DeviceRepo.Desktop.Services;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>What can be done with the versions of a project.</summary>
internal static class Versions
{
    /// <summary>Keeps the project as it is now, with a comment.</summary>
    public static async Task Save(MainWindow main, string projectId)
    {
        var (repo, viewer) = (main.State.Repository, main.State.Viewer);
        var detail = repo.GetProject(projectId, viewer);
        var comment = Input(hint: "For example what was changed, or what this version is for", lines: 3);
        var number = Choice([(false, "Minor update"), (true, "Major update")], detail.IsSaved);
        ProjectVersion? saved = null;
        if (!await Dialogs.Form(main, "Save a version", Col(12, detail.Version is null ? Text("This is the first version, so it gets the number 1.0.", wrap: true) : Field("Number", number), Field("Comment", comment),
            detail.Version is null ? null : Text($"The latest version is {detail.Version}. A minor update raises the number after the point, a major update the one before it.{(detail.IsSaved ? " Nothing has changed since then, so only a major update can be saved." : "")}", "muted small", true)),
            "Save version", () => saved = repo.SaveVersion(projectId, (bool)Chosen(number)!, comment.Text, viewer))) return;
        main.Toast($"Version {saved!.Number} was saved.");
        main.RefreshView();
    }

    /// <summary>Returns whether the project was put back.</summary>
    public static async Task<bool> Restore(MainWindow main, string projectId, string versionId, string number)
    {
        var (repo, viewer) = (main.State.Repository, main.State.Viewer);
        var first = new CheckBox { Content = Text("Save the project as it is now as a version first", wrap: true), IsChecked = true, IsVisible = !repo.GetProject(projectId, viewer).IsSaved };
        if (!await Dialogs.Form(main, $"Restore version {number}?", Col(12, Text($"The details and files of the project become those of version {number}. Who can use it stays the same, and no version is lost.", wrap: true), first), "Restore",
            () => repo.RestoreVersion(projectId, versionId, first is { IsVisible: true, IsChecked: true }, viewer))) return false;
        main.Toast($"Version {number} was restored.");
        return true;
    }

    /// <summary>Exports a project as it is now, or as it was in a version.</summary>
    public static async Task Export(MainWindow main, string projectId, string name, (string Id, string Number)? version = null)
    {
        var (repo, viewer) = (main.State.Repository, main.State.Viewer);
        var flat = Choice([(false, "One folder per vendor and device"), (true, "All files in one folder, for import into an engineering tool")], false);
        var (extras, read) = Dialogs.Supporting(repo.GetSupporting([projectId]), new(true, true));
        var missing = 0;
        if (!await Dialogs.Form(main, version is { } v ? $"Export version {v.Number}" : "Export this project", Col(12, Field("Folders", flat), extras, Text("The zip can be opened by anyone, and another OpenFieldHub can import it as a project.", "muted small", true)), "Export",
            async () => missing = await Dialogs.Fetch(main, repo.NeededForProject(projectId, read().Pictures, read().Documents, viewer, version?.Id)))) return;
        var (oneFolder, with) = ((bool)Chosen(flat)!, read());
        var file = Repository.Safe(name + (version is null ? "" : $" {version.Value.Number}")) + ".zip";
        if (await SaveAs(main, file, s => repo.ExportProject(projectId, s, oneFolder, with.Pictures, with.Documents, viewer, version?.Id))) Dialogs.Saved(main, "The project package was saved.", missing);
    }

    public static async Task Delete(MainWindow main, string projectId, string versionId, string number)
    {
        var where = main.State.HasServer ? "It goes to the recycle bin of the server, and is removed for good after the time that is set there." : "It cannot be brought back.";
        if (!await Dialogs.Confirm(main, $"Delete version {number}?", $"{where} The project itself stays as it is.", "Delete")) return;
        main.State.Repository.DeleteVersion(projectId, versionId, main.State.Viewer);
        main.RefreshView();
    }

    /// <summary>The list on the page of a project.</summary>
    public static Control Panel(MainWindow main, string projectId, string name, bool canEdit)
    {
        var (repo, viewer) = (main.State.Repository, main.State.Viewer);
        var list = repo.GetVersions(projectId, viewer);
        var mayDelete = repo.MayDeleteVersions(viewer);
        return Ui.Panel(Head(Text("Versions", "h2"), canEdit ? Ui.Button("Save version", () => Save(main, projectId), "add") : null), list.Count == 0
            ? Empty("No version has been saved yet. A version keeps the project as it is at that moment, so that you can go back to it or export it later.")
            : Col(0, [.. list.Select((v, i) => (Control)Line(v, i))]));

        Border Line(ProjectVersionSummary v, int index)
        {
            var changes = v.Changes.Count == 0 ? null : string.Join("\n", v.Changes.Take(3)) + (v.Changes.Count > 3 ? $"\nand {v.Changes.Count - 3} more" : "");
            var about = Col(2, v.Comment is null ? null : Text(v.Comment, wrap: true), changes is null ? null : Text(changes, "small", true), Text(Join("  ·  ", Date(v.CreatedAt), v.CreatedBy, Plural(v.FileCount, "file")), "muted small", true));
            var label = Text(v.Number, "mono"); label.MinWidth = 40; label.VerticalAlignment = VerticalAlignment.Top;
            var lead = Lead(label, about); label.VerticalAlignment = VerticalAlignment.Top;
            var row = new Border { Padding = new Thickness(14, 8, 8, 8), Child = Head(lead,
                Ui.Button("View", () => main.Show("projects", () => new VersionView(main, projectId, v)), null, "plain", $"See what is in version {v.Number}"),
                canEdit ? Ui.Button("Restore", async () => { if (await Restore(main, projectId, v.Id, v.Number)) main.RefreshView(); }, null, "plain", $"Put the project back to version {v.Number}") : null,
                v.FileCount == 0 ? null : Ui.Button(null, () => Export(main, projectId, name, (v.Id, v.Number)), "export", "plain", $"Export version {v.Number}"),
                mayDelete ? Ui.Button(null, () => Delete(main, projectId, v.Id, v.Number), "trash", "plain", $"Delete version {v.Number}") : null) };
            if (index % 2 == 0) row[!Border.BackgroundProperty] = Resource("Window");
            return row;
        }
    }
}

/// <summary>A project as it was when a version was saved.</summary>
internal sealed class VersionView : UserControl
{
    public VersionView(MainWindow main, string projectId, ProjectVersionSummary version)
    {
        var (repo, viewer) = (main.State.Repository, main.State.Viewer);
        var name = repo.GetProject(projectId, viewer).Project.Name;
        var canEdit = repo.GetProject(projectId, viewer).CanEdit;
        var (p, files, _, _) = repo.GetVersion(projectId, version.Id, viewer);
        var block = Block(3, [("Name", p.Name, ""), ("Project number", p.Number, "mono"), ("Customer", p.Customer, ""), ("Site", p.Site, ""), ("Process / plant area", p.Area, ""), ("PLC name / ID", p.Plc, ""),
            ("Saved", Join(", ", Date(version.CreatedAt), version.CreatedBy), "wide"), .. version.Comment is null ? Array.Empty<(string, string?, string)>() : [("Comment", version.Comment, "wide")], .. p.Description is null ? Array.Empty<(string, string?, string)>() : [("Description", p.Description, "wide")]]);
        Content = Page(Head(Lead(Ui.Button(null, main.GoBack, "back", "plain", "Back"), Text(name, "h1", true), Tag("Version " + version.Number)),
                canEdit ? Ui.Button("Restore", async () => { if (await Versions.Restore(main, projectId, version.Id, version.Number)) main.GoBack(); }, "sync") : null,
                files.Count == 0 ? null : Ui.Button("Export", () => Versions.Export(main, projectId, name, (version.Id, version.Number)), "export", "primary")),
            block, version.Changes.Count == 0 ? null : Note("info", Col(4, Text("Changed since the version before"), Text(string.Join("\n", version.Changes), "small", true))),
            Ui.Panel(Text(Plural(files.Count, "file"), "h2"), files.Count == 0 ? Empty("This version has no files.") : new ItemsControl { ItemsSource = files.Select(Line).ToList() }));
    }

    private static Control Line(ProjectFile f, int index)
    {
        var row = new Border { Padding = new Thickness(14, 7), Child = Col(2, Text(f.Device is null ? "Made for this project" : Join(" ", f.Device.Vendor, Name(f.Device)), f.Device is null ? "muted" : "", true),
            Wrap(Text(f.Item.FileName, "mono"), f.Device is null ? null : Pill(f.Device.Format), Text(f.Revision is null ? Size(f.Item.Size) : Join(", ", f.Revision.VendorRevision, Community(f.Revision), Date(f.Revision.CreatedAt)), "muted small"), FirmwareTag(f)),
            f.Item.Note is null ? null : Text(f.Item.Note, "small", true)) };
        if (index % 2 == 0) row[!Border.BackgroundProperty] = Resource("Window");
        return row;
    }
}

/// <summary>Requests to delete a shared project, which administrators decide on.</summary>
internal static class DeletionRequests
{
    public static async Task Ask(MainWindow main, Project p)
    {
        var reason = Input(lines: 3);
        if (!await Dialogs.Form(main, "Ask to delete this project", Col(12, Text($"{p.Name} {(p.Access == Access.Private ? "was" : "is")} shared with others, so an administrator decides. You will see the answer under Projects.", wrap: true), Field("Reason", reason)), "Send request",
            () => main.State.RequestDeletionAsync(p.Id, reason.Text))) return;
        main.Toast("The administrators were asked.");
        main.RefreshView();
    }

    private static async Task Decide(MainWindow main, DeletionRequest r, bool delete)
    {
        var answer = Input(lines: 2);
        if (!await Dialogs.Form(main, delete ? "Delete this project?" : "Keep this project?", Col(12, Text(delete ? $"{r.Project} will be gone for everyone. It can be restored from the recycle bin." : $"{r.Project} stays, and {r.User} is told.", wrap: true), Field($"Answer to {r.User}", answer)),
            delete ? "Delete project" : "Refuse request", () => main.State.DecideDeletionAsync(r.Id, delete, answer.Text), danger: delete)) return;
        main.Toast(delete ? $"{r.Project} was deleted." : "The request was refused.");
        if (delete) main.Open("projects"); else main.RefreshView();
    }

    /// <summary>What waits for a decision, and what became of this person's own requests.</summary>
    public static IEnumerable<Control> Notes(MainWindow main, string? projectId = null) => main.State.Requests.Where(r => projectId is null || r.ProjectId == projectId).Select(r =>
    {
        var mine = string.Equals(r.User, main.State.Settings.UserName, StringComparison.OrdinalIgnoreCase);
        var open = r.State == RequestStates.Open;
        var text = open ? mine ? $"You asked to delete {r.Project}. An administrator has not decided yet." : $"{r.User} asked to delete {r.Project}."
            : r.State == RequestStates.Deleted ? $"{r.Project} was deleted, as you asked." : $"{r.Project} stays. Your request was refused{(r.DecidedBy is null ? "" : " by " + r.DecidedBy)}.";
        var said = open ? r.Reason : r.Answer;
        return Note(open ? "warning" : "info", Head(Col(2, Text(text, wrap: true), said is null ? null : Text(said, "small", true), Text(Date(open ? r.At : r.DecidedAt ?? r.At), "muted small")),
            open && projectId is null ? Ui.Button("Open project", () => main.ShowProject(r.ProjectId), null, "plain") : null,
            open && main.State.Settings.IsAdmin ? Ui.Button("Refuse", () => Decide(main, r, false)) : null, open && main.State.Settings.IsAdmin ? Ui.Button("Delete project", () => Decide(main, r, true), "trash", "danger") : null,
            mine ? Ui.Button(open ? "Take back" : "OK", async () => { await main.State.DismissRequestAsync(r.Id); main.RefreshView(); }) : null));
    });
}

/// <summary>Tells an administrator above every page that someone waits for a decision.</summary>
internal sealed class RequestNotice : UserControl
{
    private readonly MainWindow _main;
    private string _shown = "";

    public RequestNotice(MainWindow main) { _main = main; IsVisible = false; }

    public void Show()
    {
        var open = _main.State.Settings.IsAdmin ? _main.State.Requests.Where(r => r.State == RequestStates.Open).ToList() : [];
        var text = open.Count switch { 0 => "", 1 => $"{open[0].User} asked to delete the project {open[0].Project}.", _ => $"{open.Count} requests to delete a project wait for your decision." };
        // The state changes often during a sync, so only draw again if this did.
        if (text == _shown) return;
        _shown = text;
        IsVisible = text.Length > 0;
        Content = IsVisible ? Note("warning", Head(Text(text, wrap: true), Ui.Button("Review", () => _main.Open("projects"), null, "primary"))) : null;
        if (Content is Control note) note.Margin = new Thickness(12, 10, 12, 2);
    }
}
