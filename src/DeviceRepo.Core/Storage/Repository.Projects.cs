using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

public sealed partial class Repository
{
    private const string ManifestName = "project.json";

    // ---------------------------------------------------------------- reading

    public List<ProjectSummary> ListProjects(Viewer viewer)
    {
        using var db = Open();
        var projects = Query(db, null, "SELECT * FROM projects WHERE deleted = 0 ORDER BY updated_at DESC, id", r => (Project: ReadProject(r), Dirty: Number(r, "dirty") > 0));
        var all = Query(db, null, "SELECT * FROM project_items", r => (Item: ReadItem(r), Dirty: Number(r, "dirty") > 0)).ToLookup(i => i.Item.ProjectId);
        var items = all.SelectMany(g => g).Where(i => !i.Item.Deleted).ToLookup(i => i.Item.ProjectId);
        var versions = Query(db, null, "SELECT * FROM project_versions WHERE deleted = 0 ORDER BY major, minor", r => (Version: ReadVersion(r), Dirty: Number(r, "dirty") > 0)).ToLookup(v => v.Version.ProjectId);
        return projects.Where(p => viewer.CanSee(p.Project)).Select(p => new ProjectSummary(p.Project, items[p.Project.Id].Count(),
            items[p.Project.Id].Count(i => Newer(db, null, i.Item) is not null), Choices([.. all[p.Project.Id].Select(i => i.Item)]).Values.Distinct().Count(),
            viewer.CanEdit(p.Project), viewer.Owns(p.Project), p.Dirty || all[p.Project.Id].Any(i => i.Dirty) || versions[p.Project.Id].Any(v => v.Dirty)) { Version = versions[p.Project.Id].LastOrDefault().Version?.Number }).ToList();
    }

    public ProjectDetail GetProject(string id, Viewer viewer)
    {
        using var db = Open();
        var project = VisibleProject(db, null, id, viewer);
        var everything = Query(db, null, "SELECT * FROM project_items WHERE project_id = $id", ReadItem, ("$id", id));
        var choices = Choices(everything);
        var files = everything.Where(i => !i.Deleted).Select(i => new ProjectFile(i, i.DeviceId is null ? null : FindDevice(db, null, i.DeviceId),
            i.RevisionId is null ? null : FindRevision(db, null, i.RevisionId), Newer(db, null, i), choices.GetValueOrDefault(i.Id))).Select(f => WithTrust(db, f));
        return new ProjectDetail(project, Sorted(files), viewer.CanEdit(project), viewer.Owns(project))
        {
            Version = Newest(db, null, id)?.Number, IsSaved = IsSaved(db, null, project), MayDelete = MayDelete(db, null, project, viewer), Request = _isServer ? OpenRequest(db, null, id) : null,
        };
    }

    /// <summary>By the checksum in the project, so it is about the file that the project really holds.</summary>
    private static ProjectFile WithTrust(SqliteConnection db, ProjectFile f)
    {
        if (f.Device is null) return f;
        var trust = TrustOf(f.Device.Format, (f.Revision ?? new Revision()) with { Sha256 = f.Item.Sha256 }, MarksOf(db, null, f.Device.Id));
        return f with { Trust = trust, Firmware = FirmwareCheck.Check(trust.Firmware, f.Item.Installed) };
    }

    private static List<ProjectFile> Sorted(IEnumerable<ProjectFile> files) => [.. files.OrderBy(f => f.Device is null).ThenBy(f => f.Device?.Vendor, StringComparer.OrdinalIgnoreCase)
        .ThenBy(f => f.Device?.Model, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Item.FileName, StringComparer.OrdinalIgnoreCase)];

    public (ProjectItem Item, byte[] Content) GetProjectFile(string projectId, string itemId, Viewer viewer)
    {
        using var db = Open();
        VisibleProject(db, null, projectId, viewer);
        var item = Items(db, null, projectId).FirstOrDefault(i => i.Id == itemId) ?? throw new NotFoundException("That file is not in the project.");
        return (item, Blobs.Read(item.Sha256));
    }

    // ---------------------------------------------------------------- changing

    public Project CreateProject(ProjectChanges changes, Viewer viewer) => CreateProject(changes, viewer, new AddedBatch());

    private Project CreateProject(ProjectChanges changes, Viewer viewer, AddedBatch batch)
    {
        var now = DateTimeOffset.UtcNow;
        var project = Apply(new Project { Id = Identity.New(), Owner = viewer.Name, CreatedAt = now, UpdatedAt = now, UpdatedBy = viewer.Name }, changes);
        Write((db, tx) =>
        {
            SaveProject(db, tx, project);
            KeepOwn(db, tx, project.Id);
            if (IsShared(project) || batch.Entry is not null) LogProject(db, tx, batch, viewer.Name, "created", project);
        });
        return project;
    }

    public Project ChangeProject(string id, ProjectChanges changes, Viewer viewer)
    {
        Project? result = null;
        Write((db, tx) =>
        {
            var project = EditableProject(db, tx, id, viewer);
            if (changes.Access is not null && changes.Access != project.Access && !viewer.Owns(project)) throw new DeviceRepoException("Only the owner can change who may use this project.");
            result = Apply(project, changes) with { UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = viewer.Name };
            SaveProject(db, tx, result);
            if (IsShared(result) && !IsShared(project)) LogProject(db, tx, new AddedBatch(), viewer.Name, "made public", result);
            if (result.Access == project.Access) return;
            TouchItems(db, tx, id);
            TrimVersions(db, tx, result);
        });
        return result!;
    }

    public void DeleteProject(string id, Viewer viewer) => Write((db, tx) =>
    {
        var project = VisibleProject(db, tx, id, viewer);
        if (!MayDelete(db, tx, project, viewer)) throw new DeviceRepoException(OnlyAdministrators(project));
        DeleteProject(db, tx, project, viewer);
    });

    private void DeleteProject(SqliteConnection db, SqliteTransaction tx, Project project, Viewer viewer)
    {
        SaveProject(db, tx, project with { Deleted = true, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = viewer.Name });
        Track(db, tx, RecycleKinds.Project, project.Id, project.Name, false, true, viewer.Name);
    }

    public Project CopyProject(string id, string? name, Viewer viewer)
    {
        Project? copy = null;
        Write((db, tx) =>
        {
            var source = VisibleProject(db, tx, id, viewer);
            var now = DateTimeOffset.UtcNow;
            copy = Apply(source with { Id = Identity.New(), Owner = viewer.Name, Access = Access.Private, CreatedAt = now, UpdatedAt = now, UpdatedBy = viewer.Name, Seq = 0 },
                new ProjectChanges { Name = Blank(name) ?? source.Name + " (copy)" });
            SaveProject(db, tx, copy);
            KeepOwn(db, tx, copy.Id);
            foreach (var item in Items(db, tx, id)) SaveItem(db, tx, item with { Id = ItemId(copy.Id, item), ProjectId = copy.Id, Replaces = null, AddedAt = now, AddedBy = viewer.Name });
        });
        return copy!;
    }

    /// <summary>Adds exact revisions. Returns how many were new to the project.</summary>
    public int AddRevisionsToProject(string id, IEnumerable<string> revisionIds, Viewer viewer)
    {
        var added = 0;
        EditItems(id, viewer, (db, tx, items) =>
        {
            foreach (var revisionId in revisionIds.Distinct())
            {
                var revision = FindRevision(db, tx, revisionId) is { Deleted: false } r ? r : throw new NotFoundException("That revision does not exist.");
                if (items.Any(i => i.RevisionId == revisionId)) continue;
                SaveItem(db, tx, FromRevision(id, revision, viewer));
                added++;
            }
        });
        return added;
    }

    /// <summary>
    /// Adds the current file of every variant of these devices. Where a file comes in several languages, the neutral one is used,
    /// then English.
    /// </summary>
    public int AddDevicesToProject(string id, IEnumerable<string> deviceIds, Viewer viewer)
    {
        var revisions = deviceIds.Distinct().Select(GetDevice).SelectMany(d => ForProject(d).Select(l => l.CurrentId)).ToList();
        return AddRevisionsToProject(id, revisions, viewer);
    }

    /// <summary>A project takes one file of each variant: the one without a language, or else the English one.</summary>
    public static List<RevisionLine> ForProject(DeviceDetail device) =>
        [.. device.Lines.GroupBy(l => l.Variant, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(l => LanguageOrder(l.Language)).First())];

    private static int LanguageOrder(string language) => language switch { "default" => 0, "en" => 1, _ => 2 };

    /// <summary>Adds a file that was made for this project and does not belong in the library.</summary>
    public ProjectItem AddFileToProject(string id, string fileName, byte[] data, string? note, Viewer viewer)
    {
        if (data.LongLength is 0 or > ZipLimits.MaxEntryBytes) throw new DeviceRepoException("The file is empty or larger than 64 MB.");
        ProjectItem? item = null;
        using var adding = Adding();
        var sha = Blobs.Save(data);
        EditItems(id, viewer, (db, tx, items) =>
        {
            // A rebuilt file takes the place of the earlier one with the same name.
            foreach (var old in items.Where(i => i.RevisionId is null && i.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))) SaveItem(db, tx, old with { Deleted = true });
            item = new ProjectItem { ProjectId = id, FileName = SafeName(fileName), Sha256 = sha, Size = data.Length, Note = Blank(note), AddedAt = DateTimeOffset.UtcNow, AddedBy = viewer.Name };
            item = item with { Id = ItemId(id, item) };
            SaveItem(db, tx, item);
        });
        return item!;
    }

    public void RemoveFromProject(string id, IEnumerable<string> itemIds, Viewer viewer) => EditItems(id, viewer, (db, tx, items) =>
    {
        foreach (var item in items.Where(i => itemIds.Contains(i.Id))) SaveItem(db, tx, item with { Deleted = true });
    });

    public void SetProjectNote(string id, string itemId, string? note, Viewer viewer) => EditItems(id, viewer, (db, tx, items) =>
        SaveItem(db, tx, (items.FirstOrDefault(i => i.Id == itemId) ?? throw new NotFoundException("That file is not in the project.")) with { Note = Blank(note) }));

    /// <summary>Notes the firmware that is in the device, for the check against what the file is for.</summary>
    public void SetInstalledFirmware(string id, string itemId, string? installed, Viewer viewer) => EditItems(id, viewer, (db, tx, items) =>
    {
        if (installed?.Trim().Length > Mark.MostInText) throw new DeviceRepoException($"The firmware is longer than {Mark.MostInText} characters.");
        SaveItem(db, tx, (items.FirstOrDefault(i => i.Id == itemId) ?? throw new NotFoundException("That file is not in the project.")) with { Installed = Blank(installed) ?? "" });
    });

    /// <summary>Moves files to the library's current revision. Nothing in a project changes unless someone asks for it here.</summary>
    /// <param name="itemIds">The files to move, or null for all except community variants. Those could lose their edits, so they have to be named.</param>
    public int UpdateProjectFiles(string id, IReadOnlyCollection<string>? itemIds, Viewer viewer)
    {
        var updated = 0;
        EditItems(id, viewer, (db, tx, items) =>
        {
            foreach (var item in items.Where(i => itemIds is null || itemIds.Contains(i.Id)))
            {
                if (Newer(db, tx, item) is not { } newer) continue;
                if (itemIds is null && FindRevision(db, tx, item.RevisionId!)?.Origin == Origins.Modified) continue;
                SaveItem(db, tx, item with { Deleted = true });
                SaveItem(db, tx, FromRevision(id, newer, viewer) with { Note = item.Note, Installed = item.Installed, Replaces = item.Id });
                updated++;
            }
        });
        return updated;
    }

    /// <summary>Settles a file that two people moved to different revisions. The others are removed, unless both are wanted.</summary>
    public void ChooseProjectFile(string id, string itemId, bool keepAll, Viewer viewer) => EditItems(id, viewer, (db, tx, items) =>
    {
        var choices = Choices(Query(db, tx, "SELECT * FROM project_items WHERE project_id = $id", ReadItem, ("$id", id)));
        if (!choices.TryGetValue(itemId, out var group)) throw new DeviceRepoException("There is nothing to choose for this file any more.");
        foreach (var item in items.Where(i => i.Id != itemId && choices.GetValueOrDefault(i.Id) == group))
            SaveItem(db, tx, keepAll ? item with { Replaces = null } : item with { Deleted = true });
    });

    /// <summary>Finds entries that started as the same file and now stand next to each other, because both sides moved it.</summary>
    private static Dictionary<string, string> Choices(List<ProjectItem> all)
    {
        var byId = all.ToDictionary(i => i.Id);
        string Origin(ProjectItem item)
        {
            var seen = new SortedSet<string>(StringComparer.Ordinal);
            var current = item;
            while (seen.Add(current.Id) && current.Replaces is not null && byId.TryGetValue(current.Replaces, out var earlier)) current = earlier;
            // Moving forward and back again makes a circle. Its lowest number stands for all of it.
            return seen.Contains(current.Id) && current.Replaces is not null && byId.ContainsKey(current.Replaces) ? seen.Min! : current.Id;
        }
        return all.Where(i => !i.Deleted).GroupBy(Origin).Where(g => g.Count() > 1).SelectMany(g => g.Select(i => (i.Id, g.Key))).ToDictionary(p => p.Id, p => p.Key);
    }

    // ---------------------------------------------------------------- packages

    private sealed record Manifest(int Format, string Name, string? Number, string? Customer, string? Description, DateTimeOffset ExportedAt, List<ManifestFile> Files, string? Site = null, string? Area = null, string? Plc = null, string? Version = null);
    private sealed record ManifestFile(string Path, string FileName, string Sha256, bool FromLibrary, string? Vendor, string? Model, string? Ident, string? Type, string? Revision, string? Note, List<ManifestSupporting>? Supporting = null, string? Installed = null);
    private sealed record ManifestSupporting(string Path, string FileName, string Sha256, string Kind, string? Caption);

    /// <summary>Writes the project as one zip, which anyone can open, and which another library can read back as a project.</summary>
    /// <param name="versionId">The version to export, or null for the project as it is now.</param>
    public int ExportProject(string id, Stream output, bool flat, bool pictures, bool documents, Viewer viewer, string? versionId = null)
    {
        var detail = versionId is null ? GetProject(id, viewer) : GetVersion(id, versionId, viewer);
        if (detail.Files.Count == 0) throw new DeviceRepoException(versionId is null ? "This project has no files yet." : "This version has no files.");
        var package = new Package(output);
        var list = new StringBuilder("Path,Type,Vendor,Model,Ident number,Revision,Language,Origin,Note,SHA-256,Source,Signature,Bus revision,Firmware,Installed firmware,Firmware check,Community version,Edited from\r\n");
        var files = new List<ManifestFile>();
        var done = new HashSet<string>();
        foreach (var file in detail.Files)
        {
            var (item, device, revision, _, _) = file;
            var folder = flat ? "" : device is null ? "Project files/" : DeviceFolder(device);
            var path = package.Add(folder, item.FileName, Blobs.Read(item.Sha256), item.AddedAt);
            List<ManifestSupporting>? supporting = device is null || !done.Add(device.Id) ? null
                : [.. AddSupporting(package, folder, Chosen(GetDevice(device.Id), pictures, documents)).Select(s => new ManifestSupporting(s.Path, s.Attachment.FileName, s.Attachment.Sha256!, s.Attachment.Kind, s.Attachment.Caption))];
            files.Add(new ManifestFile(path, item.FileName, item.Sha256, revision is not null, device?.Vendor, device?.Model, device?.Ident, device?.Format, revision?.VendorRevision, item.Note, supporting is { Count: > 0 } ? supporting : null, Blank(item.Installed)));
            list.AppendJoin(',', ((string?[])[path, device?.Format, device?.Vendor, revision?.Model ?? device?.Model, device?.Ident, revision?.VendorRevision, revision?.Language, revision?.Origin, item.Note, item.Sha256, .. TrustCells(file.Trust), Blank(item.Installed), file.Firmware is { } fit ? FirmwareStates.Label(fit.State) : null, revision?.CommunityVersion, revision?.CommunityBase]).Select(Csv)).Append("\r\n");
        }
        var p = detail.Project;
        package.Add("", "contents.csv", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(list.ToString())], DateTimeOffset.UtcNow);
        package.Add("", ManifestName, JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, p.Name, p.Number, p.Customer, p.Description, DateTimeOffset.UtcNow, files, p.Site, p.Area, p.Plc, versionId is not null || detail.IsSaved ? detail.Version : null), ManifestJson), DateTimeOffset.UtcNow);
        package.Dispose();
        return files.Count;
    }

    /// <summary>Reads a package from another library: its files join this library and the project is created again.</summary>
    public Project ImportProject(byte[] data, Viewer viewer)
    {
        Manifest? manifest;
        ZipArchive? zip = null;
        try
        {
            zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            var entry = zip.GetEntry(ManifestName) ?? throw new DeviceRepoException("This zip is not a project package. Use Add files for ordinary zips.");
            manifest = JsonSerializer.Deserialize<Manifest>(ZipLimits.Read(entry), ManifestJson);
            if (manifest?.Files is null || manifest.Files.Count > ZipLimits.MaxEntries) throw new DeviceRepoException("The project package is damaged.");
            // Everything is checked before anything is added. The contents are read again later, so that they are never in memory together.
            long total = 0;
            foreach (var file in manifest.Files)
            {
                if (file.Supporting?.Count > 1000) throw new DeviceRepoException("The project package is damaged.");
                Check(file.Path, file.FileName, file.Sha256);
                foreach (var s in file.Supporting ?? []) Check(s.Path, s.FileName, s.Sha256);
            }
            void Check(string? path, string? name, string? sha)
            {
                var bytes = ZipLimits.Read(zip.GetEntry(path ?? "") ?? throw new DeviceRepoException($"{name} is missing from the package."));
                if ((total += bytes.Length) > ZipLimits.MaxTotalBytes) throw new DeviceRepoException("The package is larger than 1 GB when unpacked.");
                if (SafeName(name ?? "").Length > MostInName) throw new DeviceRepoException($"A file name in the package is longer than {MostInName} characters.");
                if (Identity.Sha256(bytes) != sha) throw new DeviceRepoException($"{name} was changed after the package was made.");
            }
        }
        catch (Exception ex)
        {
            zip?.Dispose();
            if (ex is InvalidDataException or JsonException) throw new DeviceRepoException("The project package is damaged.");
            throw;
        }
        using var opened = zip;
        byte[] Contents(string path) => ZipLimits.Read(opened.GetEntry(path)!);

        var batch = new AddedBatch();
        var project = CreateProject(new ProjectChanges { Name = Blank(manifest.Name) ?? "Imported project", Number = manifest.Number, Customer = manifest.Customer, Site = manifest.Site, Area = manifest.Area, Plc = manifest.Plc, Description = manifest.Description }, viewer);
        foreach (var file in manifest.Files)
        {
            var bytes = Contents(file.Path);
            var name = SafeName(file.FileName ?? "file");
            if (!file.FromLibrary) { AddFileToProject(project.Id, name, bytes, file.Note, viewer); continue; }
            ImportResult result;
            try { result = ImportOne(new InputFile(name, bytes), new ImportOptions { Author = viewer.Name, Vendor = file.Vendor, Model = file.Model, Ident = file.Ident, MayPutBack = MayPutBack(viewer) }, batch); }
            // The library does not take it back, but the project still gets its file.
            catch (DeletedException) { AddFileToProject(project.Id, name, bytes, file.Note, viewer); continue; }
            AddRevisionsToProject(project.Id, [result.RevisionId!], viewer);
            foreach (var s in file.Supporting ?? [])
            {
                var content = Contents(s.Path);
                try
                {
                    if (s.Kind == AttachmentKinds.Document) AddDocument(result.DeviceId!, SafeName(s.FileName ?? "file"), content, s.Caption, viewer.Name, MayPutBack(viewer));
                    else if (IsPictureData(content)) AddPicture(result.DeviceId!, SafeName(s.FileName ?? "file"), content, s.Caption, viewer.Name, MayPutBack(viewer));
                }
                catch (DeletedException) { /* It stays out of the library, and the project does without it. */ }
            }
            if (Blank(file.Note) is null && Blank(file.Installed) is null) continue;
            var item = GetProject(project.Id, viewer).Files.First(f => f.Item.RevisionId == result.RevisionId).Item.Id;
            if (Blank(file.Note) is { } note) SetProjectNote(project.Id, item, note, viewer);
            if (Blank(file.Installed) is { Length: <= Mark.MostInText } installed) SetInstalledFirmware(project.Id, item, installed, viewer);
        }
        if (batch.Entry is not null) Write((db, tx) => LogProject(db, tx, batch, viewer.Name, "created", project));
        return project;
    }

    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // ---------------------------------------------------------------- details

    /// <summary>In an app the server has the last word, at the next sync.</summary>
    private bool MayPutBack(Viewer viewer) => !_isServer || viewer.IsAdmin;

    /// <summary>The projects that carry this name as their owner, deleted ones included. An account of the same name would open them.</summary>
    public int CountProjectsOf(string owner)
    {
        using var db = Open();
        return Convert.ToInt32(Scalar(db, null, "SELECT COUNT(*) FROM projects WHERE owner = $o COLLATE NOCASE", ("$o", owner)));
    }

    /// <summary>Gives the projects of one person to another.</summary>
    public void HandOverProjects(string from, string to) => Write((db, tx) =>
    {
        foreach (var project in Query(db, tx, "SELECT * FROM projects WHERE owner = $o COLLATE NOCASE", ReadProject, ("$o", from)))
        {
            SaveProject(db, tx, project with { Owner = to });
            TouchItems(db, tx, project.Id);
        }
    });

    private void EditItems(string id, Viewer viewer, Action<SqliteConnection, SqliteTransaction, List<ProjectItem>> edit) => Write((db, tx) =>
    {
        var project = EditableProject(db, tx, id, viewer);
        edit(db, tx, Items(db, tx, id));
        SaveProject(db, tx, project with { UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = viewer.Name });
    });

    private static Project Apply(Project p, ProjectChanges c)
    {
        static string? Pick(string? change, string? current) => change is null ? current : Blank(change);
        // Cleared, and not just unknown: see Project.Site.
        static string? PickOrClear(string? change, string? current) => Pick(change, current) ?? (string.IsNullOrEmpty(current) ? current : "");
        if (c.Access is not null && !Access.IsValid(c.Access)) throw new DeviceRepoException("Choose who may use the project.");
        var name = Pick(c.Name, p.Name);
        if (string.IsNullOrEmpty(name)) throw new DeviceRepoException("Give the project a name.");
        if (name.Length > 200) throw new DeviceRepoException("That name is too long.");
        return p with { Name = name, Number = Pick(c.Number, p.Number), Customer = Pick(c.Customer, p.Customer), Site = PickOrClear(c.Site, p.Site), Area = PickOrClear(c.Area, p.Area), Plc = PickOrClear(c.Plc, p.Plc),
            Description = Pick(c.Description, p.Description), Access = c.Access ?? p.Access };
    }

    private static Project VisibleProject(SqliteConnection db, SqliteTransaction? tx, string id, Viewer viewer) =>
        FindProject(db, tx, id) is { Deleted: false } p && viewer.CanSee(p) ? p : throw new NotFoundException("That project does not exist, or it is not shared with you.");

    private static Project EditableProject(SqliteConnection db, SqliteTransaction? tx, string id, Viewer viewer) =>
        VisibleProject(db, tx, id, viewer) is var p && viewer.CanEdit(p) ? p : throw new DeviceRepoException("You can view this project but not change it. Make a copy to work on it yourself.");

    private static Project? FindProject(SqliteConnection db, SqliteTransaction? tx, string id) =>
        Query(db, tx, "SELECT * FROM projects WHERE id = $id", ReadProject, ("$id", id)).FirstOrDefault();

    private static List<ProjectItem> Items(SqliteConnection db, SqliteTransaction? tx, string projectId) =>
        Query(db, tx, "SELECT * FROM project_items WHERE project_id = $id AND deleted = 0", ReadItem, ("$id", projectId));

    private static ProjectItem FromRevision(string projectId, Revision r, Viewer viewer)
    {
        var item = new ProjectItem
        {
            ProjectId = projectId, DeviceId = r.DeviceId, RevisionId = r.Id, FileName = r.FileName, Sha256 = r.Sha256, Size = r.Size,
            AddedAt = DateTimeOffset.UtcNow, AddedBy = viewer.Name,
        };
        return item with { Id = ItemId(projectId, item) };
    }

    /// <summary>The same file added in two places at once gets the same number, so it ends up in the project once.</summary>
    private static string ItemId(string projectId, ProjectItem i) => Identity.Hash($"item|{projectId}|{i.RevisionId ?? i.FileName.ToLowerInvariant() + "|" + i.Sha256}");

    private static Revision? Newer(SqliteConnection db, SqliteTransaction? tx, ProjectItem item)
    {
        if (item.RevisionId is null || item.DeviceId is null) return null;
        var all = Query(db, tx, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", item.DeviceId));
        if (all.FirstOrDefault(r => r.Id == item.RevisionId) is not { } mine) return null;
        var line = BuildLines(all).FirstOrDefault(l => l.Language == mine.Language && l.Variant.Equals(mine.Variant, StringComparison.OrdinalIgnoreCase));
        if (line is null) return null;
        // Who uses an edited file is offered the next edit of the same version. The vendor's file takes its place only when it is of a later version.
        if (mine.Origin == Origins.Modified)
        {
            var next = line.Revisions.FirstOrDefault(r => r.SourceVersion == mine.SourceVersion && line.EndIds.Contains(r.Id));
            if (next is not null && next.Sha256 != item.Sha256) return next;
            var at = line.Revisions.FindIndex(r => r.SourceVersion == mine.SourceVersion);
            if (at >= 0 && line.Revisions.FindIndex(r => r.Id == line.CurrentId) >= at) return null;
        }
        var current = line.Revisions.First(r => r.Id == line.CurrentId);
        return current.Sha256 == item.Sha256 ? null : current;
    }

    private void SaveProject(SqliteConnection db, SqliteTransaction tx, Project p, string? stamp = null)
    {
        stamp ??= Stamp(db, tx);
        Execute(db, tx, """
            INSERT INTO projects (id, name, number, customer, site, area, plc, description, owner, access, created_at, updated_at, updated_by, deleted)
            VALUES ($id, $name, $number, $customer, $site, $area, $plc, $description, $owner, $access, $created, $updated, $by, $deleted)
            ON CONFLICT (id) DO UPDATE SET name = $name, number = $number, customer = $customer, site = $site, area = $area, plc = $plc, description = $description, owner = $owner, access = $access,
                updated_at = $updated, updated_by = $by, deleted = $deleted
            """,
            ("$id", p.Id), ("$name", p.Name), ("$number", p.Number), ("$customer", p.Customer), ("$site", Known(p.Site)), ("$area", Known(p.Area)), ("$plc", Known(p.Plc)), ("$description", p.Description), ("$owner", p.Owner), ("$access", p.Access),
            ("$created", Date(p.CreatedAt)), ("$updated", Date(p.UpdatedAt)), ("$by", p.UpdatedBy), ("$deleted", p.Deleted ? 1 : 0));
        Execute(db, tx, $"UPDATE projects SET {stamp} WHERE id = $id", ("$id", p.Id));
        if (p.WasShared || _isServer && p.Access != Access.Private) Execute(db, tx, "INSERT OR IGNORE INTO shared_once VALUES ($id)", ("$id", p.Id));

        // The server's copy is the one that counts, so there an empty detail is simply not set.
        string? Known(string? value) => _isServer ? Blank(value) : value;
    }

    private void SaveItem(SqliteConnection db, SqliteTransaction tx, ProjectItem i, string? stamp = null)
    {
        stamp ??= Stamp(db, tx);
        Execute(db, tx, """
            INSERT INTO project_items (id, project_id, device_id, revision_id, file_name, sha256, size, note, installed, replaces, added_at, added_by, deleted)
            VALUES ($id, $project, $device, $revision, $file, $sha, $size, $note, $installed, $replaces, $at, $by, $deleted)
            ON CONFLICT (id) DO UPDATE SET note = $note, installed = $installed, replaces = $replaces, deleted = $deleted
            """,
            ("$replaces", i.Replaces), ("$id", i.Id), ("$project", i.ProjectId), ("$device", i.DeviceId), ("$revision", i.RevisionId), ("$file", i.FileName), ("$sha", i.Sha256), ("$size", i.Size),
            ("$note", i.Note), ("$installed", _isServer ? Blank(i.Installed) : i.Installed), ("$at", Date(i.AddedAt)), ("$by", i.AddedBy), ("$deleted", i.Deleted ? 1 : 0));
        Execute(db, tx, $"UPDATE project_items SET {stamp} WHERE id = $id", ("$id", i.Id));
    }

    /// <summary>Someone who can now see the project has never received its files, so send them again.</summary>
    private void TouchItems(SqliteConnection db, SqliteTransaction tx, string projectId)
    {
        if (!_isServer) return;
        foreach (var item in Items(db, tx, projectId)) SaveItem(db, tx, item);
        foreach (var version in Versions(db, tx, projectId)) Execute(db, tx, $"UPDATE project_versions SET {Stamp(db, tx)} WHERE id = $id", ("$id", version.Id));
    }

    private static Project ReadProject(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, Name = Text(r, "name")!, Number = Text(r, "number"), Customer = Text(r, "customer"), Site = Text(r, "site"), Area = Text(r, "area"), Plc = Text(r, "plc"), Description = Text(r, "description"),
        Owner = Text(r, "owner"), Access = Text(r, "access")!, CreatedAt = Date(r, "created_at"), UpdatedAt = Date(r, "updated_at"), UpdatedBy = Text(r, "updated_by"),
        Deleted = Number(r, "deleted") != 0, Seq = Number(r, "seq"),
    };

    private static ProjectItem ReadItem(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, ProjectId = Text(r, "project_id")!, DeviceId = Text(r, "device_id"), RevisionId = Text(r, "revision_id"), FileName = Text(r, "file_name")!,
        Sha256 = Text(r, "sha256")!, Size = Number(r, "size"), Note = Text(r, "note"), Installed = Text(r, "installed"), Replaces = Text(r, "replaces"), AddedAt = Date(r, "added_at"), AddedBy = Text(r, "added_by"),
        Deleted = Number(r, "deleted") != 0, Seq = Number(r, "seq"),
    };
}
