using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Sync;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

public sealed partial class Repository
{
    // ---------------------------------------------------------------- server side

    /// <summary>
    /// Notes that the server has started, and returns a number for this run. A server that was put back from a backup no longer
    /// knows the later runs, which is how an app notices that its place in the change list means nothing any more.
    /// </summary>
    public string StartRun()
    {
        var run = Identity.New();
        SetSetting("run:" + run, DateTimeOffset.UtcNow.ToString("O"));
        return run;
    }

    /// <summary>Changes after <paramref name="cursor"/>, in the order they were made.</summary>
    public PullResponse GetChanges(long cursor, Viewer viewer, int limit = 500)
    {
        using var db = Open();
        // One read transaction, so that all three tables are seen at the same moment.
        using var tx = db.BeginTransaction(deferred: true);
        var numbers = Query(db, tx, """
            SELECT seq FROM (SELECT seq FROM devices WHERE seq > $c UNION ALL SELECT seq FROM revisions WHERE seq > $c
                UNION ALL SELECT seq FROM pictures WHERE seq > $c
                UNION ALL SELECT seq FROM projects WHERE seq > $c UNION ALL SELECT seq FROM project_items WHERE seq > $c
                UNION ALL SELECT seq FROM project_versions WHERE seq > $c UNION ALL SELECT seq FROM marks WHERE seq > $c) ORDER BY seq LIMIT $n
            """, r => r.GetInt64(0), ("$c", cursor), ("$n", limit + 1));
        var more = numbers.Count > limit;
        var last = numbers.Count == 0 ? cursor : numbers[Math.Min(limit, numbers.Count) - 1];
        List<T> Read<T>(string table, Func<SqliteDataReader, T> map) =>
            Query(db, tx, $"SELECT * FROM {table} WHERE seq > $c AND seq <= $l ORDER BY seq", map, ("$c", cursor), ("$l", last));
        var batch = new SyncBatch { Devices = Read("devices", ReadDevice), Revisions = Read("revisions", ReadRevision), Pictures = Read("pictures", ReadAttachment), Marks = Read("marks", ReadMark) };

        // Projects that are not shared with this person are sent as deleted and without any details, in case they were shared before.
        var projects = Read("projects", ReadProject).ToDictionary(p => p.Id);
        foreach (var item in Read("project_items", ReadItem))
        {
            if (!projects.TryGetValue(item.ProjectId, out var project)) projects[item.ProjectId] = project = FindProject(db, tx, item.ProjectId)!;
            if (viewer.CanSee(project)) batch.ProjectItems.Add(item);
        }
        foreach (var version in Read("project_versions", ReadVersion))
        {
            if (!projects.TryGetValue(version.ProjectId, out var project)) projects[version.ProjectId] = project = FindProject(db, tx, version.ProjectId)!;
            if (viewer.CanSee(project)) batch.ProjectVersions.Add(WithFiles(db, tx, version));
        }
        batch.Projects.AddRange(projects.Values.Select(p => viewer.CanSee(p) ? p with { WasShared = WasShared(db, tx, p) } : new Project { Id = p.Id, CreatedAt = p.CreatedAt, UpdatedAt = p.UpdatedAt, Deleted = true, Seq = p.Seq }));

        // A device that changed again later sits further on, but its revisions need it now.
        var present = batch.Devices.Select(d => d.Id).ToHashSet();
        foreach (var id in batch.Revisions.Select(r => r.DeviceId).Concat(batch.Pictures.Select(p => p.DeviceId)).Distinct().Where(i => !present.Contains(i)))
            if (FindDevice(db, tx, id) is { } device) batch.Devices.Add(device);
        return new PullResponse(LibraryId, batch, last, more);
    }

    /// <summary>
    /// Accepts changes from an app. New revisions are always kept, so concurrent edits end up side by side. Device details
    /// changed in both places take the newer value, except notes, where both texts are kept.
    /// </summary>
    public PushResponse ApplyPush(SyncBatch batch, string userName, bool isAdmin)
    {
        var rejected = new List<PushRejection>();
        var restore = new SyncBatch();
        // One sync is one batch in the audit trail. An app sends it in parts.
        var batchName = Batch ?? "sync";
        var log = FindBatch(userName, batchName).Copy();
        var added = new List<AddedFile>();
        var broughtFiles = new HashSet<string>();
        using var adding = Adding();
        Write((db, tx) =>
        {
            var viewer = new Viewer(userName, isAdmin);
            Each(batch.Devices, d => d.Id, d => d.Format, incoming =>
            {
                var current = FindDevice(db, tx, incoming.Id);
                var device = incoming with { UpdatedBy = userName, CreatedBy = current?.CreatedBy ?? userName, CreatedAt = current?.CreatedAt ?? NotInFuture(incoming.CreatedAt), UpdatedAt = NotInFuture(incoming.UpdatedAt) };
                string? tooLong = null;
                if (current is not null)
                {
                    // The type comes from the device's files. Another one could take the device out of every list.
                    device = device with { Format = current.Format };
                    if (incoming.Deleted && !current.Deleted && incoming.Seq == 0)
                    {
                        // Deleted in a library that did not know this one, so it says nothing about the server's device.
                        restore.Devices.Add(current);
                        return;
                    }
                    if (!incoming.Deleted && current.Deleted)
                    {
                        // An app that has not heard of the deletion does not mean to undo it.
                        var knew = incoming.Seq == current.Seq || incoming.Seq == 0 && IsPurged(db, tx, current.Id);
                        var may = MayAddAgain(db, tx, current.Id, userName, isAdmin);
                        if (!knew || !may)
                        {
                            Reject(incoming.Id, may ? $"'{Describe(current)}' was deleted on the server. Restore it from the recycle bin to use it again." : DeletedBySomeone(Describe(current)));
                            device = device with { Deleted = true };
                        }
                    }
                    if (incoming.Seq != current.Seq) device = Merge(current, device);
                }
                if (device.Notes != current?.Notes && DeviceNotes.IsTooLong(device.Notes)) (tooLong, device) = (incoming.Notes, device with { Notes = current?.Notes });
                if (current is null || !Same(current, device))
                {
                    SaveDevice(db, tx, device);
                    Track(db, tx, RecycleKinds.Device, device.Id, Describe(device), current?.Deleted ?? false, device.Deleted, userName);
                }
                if (string.IsNullOrEmpty(tooLong)) return;
                // Nothing that someone wrote may get lost, so it becomes a document.
                var data = System.Text.Encoding.UTF8.GetBytes(tooLong);
                var sha = Blobs.Save(data);
                var document = new Attachment
                {
                    Id = Identity.NotesId(device.Id, sha), DeviceId = device.Id, Kind = AttachmentKinds.Document, FileName = SafeName($"notes-{userName}.md"), Sha256 = sha, Size = data.Length,
                    Caption = $"Notes by {userName}, {device.UpdatedAt:yyyy-MM-dd}", CreatedAt = DateTimeOffset.UtcNow, CreatedBy = userName,
                };
                var before = FindAttachment(db, tx, document.Id);
                UpsertAttachment(db, tx, document);
                Track(db, tx, document.Kind, document.Id, NameOf(document), before?.Deleted ?? false, false, userName);
                Refresh(db, tx, device.Id);
                Reject(device.Id, $"The notes of '{Describe(device)}' would be larger than {DeviceNotes.MaxBytes / 1024} KB, so yours are now a document of the device.");
            });
            Each(batch.Revisions, r => r.Id, r => r is { FileName: not null, Variant: not null, Language: not null, Origin: not null, MergedIds: not null, Properties: not null, ImageNames: not null }
                && r.MergedIds.All(IsValidId) && !r.Properties.ContainsValue(null!) && !r.ImageNames.Contains(null!) ? r.FileName : null, incoming =>
            {
                var current = FindRevision(db, tx, incoming.Id);
                if (current is not null)
                {
                    if (current.Deleted == incoming.Deleted) return;
                    if (incoming.Deleted && incoming.Seq == 0) { restore.Revisions.Add(current); return; }
                    if (!incoming.Deleted && !MayAddAgain(db, tx, current.Id, userName, isAdmin))
                    {
                        Reject(incoming.Id, DeletedBySomeone(current.FileName));
                        restore.Revisions.Add(current);
                        return;
                    }
                    if (!incoming.Deleted && !Blobs.Exists(current.Sha256)) { Reject(incoming.Id, $"The contents of '{current.FileName}' did not arrive."); return; }
                    InsertRevision(db, tx, current with { Deleted = incoming.Deleted });
                    Refresh(db, tx, current.DeviceId);
                    if (!incoming.Deleted && IsPurged(db, tx, current.Id)) added.Add(Added(current, FindDevice(db, tx, current.DeviceId)!));
                    Track(db, tx, RecycleKinds.Revision, current.Id, current.FileName, current.Deleted, incoming.Deleted, userName);
                    return;
                }
                if (FindDevice(db, tx, incoming.DeviceId) is not { } owner) { Reject(incoming.Id, $"'{incoming.FileName}' belongs to an unknown device."); return; }
                if (!Arrived(db, tx, incoming.Sha256, viewer)) { Reject(incoming.Id, $"The contents of '{incoming.FileName}' did not arrive."); return; }
                // Going back to an earlier revision or settling a conflict makes a revision too, but brings no new file.
                var isNew = !incoming.Deleted && owner.Format != FormatCodes.LinkTemplate && Scalar(db, tx, "SELECT 1 FROM revisions WHERE device_id = $d AND sha256 = $s LIMIT 1", ("$d", incoming.DeviceId), ("$s", incoming.Sha256)) is null;
                var arrived = WithFreeNumber(db, tx, incoming with { FileName = SafeName(incoming.FileName), Author = userName, CreatedAt = NotInFuture(incoming.CreatedAt) });
                InsertRevision(db, tx, arrived);
                // The server looks for itself and does not ask the app.
                CheckSignature(db, tx, arrived);
                Refresh(db, tx, incoming.DeviceId);
                Track(db, tx, RecycleKinds.Revision, incoming.Id, SafeName(incoming.FileName), false, incoming.Deleted, userName);
                if (isNew) added.Add(Added(incoming with { FileName = SafeName(incoming.FileName) }, owner));
            });
            Each(batch.Pictures, p => p.Id, p => p.FileName, incoming =>
            {
                if (incoming.Kind is not (AttachmentKinds.Picture or AttachmentKinds.Document) || FindDevice(db, tx, incoming.DeviceId) is null) { Reject(incoming.Id, "A picture or document belongs to an unknown device."); return; }
                var current = FindAttachment(db, tx, incoming.Id);
                if (current is not null && (current.DeviceId != incoming.DeviceId || current.Kind != incoming.Kind)) { Reject(incoming.Id, "A picture or document is not valid."); return; }
                if (current is { Deleted: false } && incoming.Deleted && incoming.Seq == 0) { restore.Pictures.Add(current); return; }
                if (current is { Deleted: true } && !incoming.Deleted && !MayAddAgain(db, tx, current.Id, userName, isAdmin))
                {
                    Reject(incoming.Id, DeletedBySomeone(NameOf(current)));
                    restore.Pictures.Add(current);
                    return;
                }
                var stored = incoming.Sha256 is not null;
                // Removing something needs no contents.
                if (stored ? !(incoming.Deleted && BlobStore.IsValidName(incoming.Sha256)) && !Arrived(db, tx, incoming.Sha256, viewer) : !IsWebLink(incoming.Url))
                {
                    Reject(incoming.Id, $"'{incoming.FileName}' did not arrive.");
                    return;
                }
                UpsertAttachment(db, tx, incoming with
                {
                    FileName = SafeName(incoming.FileName), Url = stored ? null : new Uri(incoming.Url!.Trim()).AbsoluteUri, Size = stored ? Blobs.Length(incoming.Sha256!) : 0,
                    CreatedBy = userName, CreatedAt = NotInFuture(incoming.CreatedAt),
                });
                Refresh(db, tx, incoming.DeviceId);
                Track(db, tx, incoming.Kind, incoming.Id, NameOf(current ?? incoming), current?.Deleted ?? false, incoming.Deleted, userName);
            });
            Each(batch.Projects, p => p.Id, p => string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 200 || !Access.IsValid(p.Access) ? null : p.Name, incoming =>
            {
                var current = FindProject(db, tx, incoming.Id);
                var project = incoming with { Owner = current?.Owner ?? userName, UpdatedBy = userName, UpdatedAt = NotInFuture(incoming.UpdatedAt), CreatedAt = current?.CreatedAt ?? NotInFuture(incoming.CreatedAt) };
                if (current is not null)
                {
                    project = project.WithUnsaidFrom(current);
                    if (!viewer.CanEdit(current) || !viewer.Owns(current) && (incoming.Deleted != current.Deleted || incoming.Access != current.Access))
                    {
                        Reject(incoming.Id, viewer.CanSee(current) ? $"You may not change the project '{current.Name}' in this way." : "A project is no longer shared with you, so your changes to it were not sent.");
                        restore.Projects.Add(viewer.CanSee(current) ? current : new Project { Id = current.Id, CreatedAt = current.CreatedAt, UpdatedAt = current.UpdatedAt, Deleted = true, Seq = current.Seq });
                        return;
                    }
                    if (incoming.Deleted && !current.Deleted && incoming.Seq == 0) { restore.Projects.Add(current); return; }
                    if (incoming.Deleted && !current.Deleted && !MayDelete(db, tx, current, viewer))
                    {
                        Reject(incoming.Id, OnlyAdministrators(current));
                        restore.Projects.Add(current with { WasShared = true });
                        return;
                    }
                    if (!incoming.Deleted && current.Deleted && (incoming.Seq != current.Seq || !MayRestore(db, tx, current.Id, userName, isAdmin) || IsPurged(db, tx, current.Id)))
                    {
                        Reject(incoming.Id, $"The project '{current.Name}' was deleted on the server.");
                        restore.Projects.Add(current);
                        return;
                    }
                    // Changed in both places: the later change stands.
                    if (incoming.Seq != current.Seq && project.UpdatedAt < current.UpdatedAt) project = current;
                }
                SaveProject(db, tx, project);
                Track(db, tx, RecycleKinds.Project, project.Id, project.Name, current?.Deleted ?? false, project.Deleted, userName);
                if (current is null) log.NewProjects.Add(project.Id);
                if (!project.Deleted && IsShared(project) && (current is null || !IsShared(current))) LogProject(db, tx, log, userName, current is null ? "created" : "made public", project);
                if (current is null || current.Access == project.Access) return;
                TouchItems(db, tx, project.Id);
                TrimVersions(db, tx, project);
            });
            Each(batch.ProjectItems, i => i.Id, i => i.ProjectId is null || i.Sha256 is null ? null : i.FileName, incoming =>
            {
                if (FindProject(db, tx, incoming.ProjectId) is not { } project || !viewer.CanEdit(project))
                {
                    Reject(incoming.Id, "You may not change the files of a project that is shared for viewing only.");
                    // Put back what the server has. A file that only this app knew is taken out.
                    var own = Query(db, tx, "SELECT * FROM project_items WHERE id = $id AND project_id = $p", ReadItem, ("$id", incoming.Id), ("$p", incoming.ProjectId)).FirstOrDefault();
                    restore.ProjectItems.Add(own ?? incoming with { Deleted = true });
                    return;
                }
                var taken = Query(db, tx, "SELECT * FROM project_items WHERE id = $id", ReadItem, ("$id", incoming.Id)).FirstOrDefault();
                if (taken is not null && taken.ProjectId != incoming.ProjectId) { Reject(incoming.Id, "A project record is not valid."); return; }
                // The contents of a file never change, so one that the server has needs no check unless it comes back.
                if (!(incoming.Deleted && BlobStore.IsValidName(incoming.Sha256)) && !(taken is { Deleted: false } && Blobs.Exists(taken.Sha256)) && !Arrived(db, tx, taken?.Sha256 ?? incoming.Sha256, viewer))
                {
                    Reject(incoming.Id, $"The contents of '{incoming.FileName}' did not arrive.");
                    return;
                }
                if (incoming.Installed?.Length > Mark.MostInText) { Reject(incoming.Id, "A project record is not valid."); return; }
                // An app that says nothing about the firmware does not know of it, and does not mean to clear it.
                SaveItem(db, tx, incoming with { Installed = incoming.Installed ?? (taken is { Deleted: false } ? taken.Installed : null), FileName = SafeName(incoming.FileName), AddedBy = userName, AddedAt = NotInFuture(incoming.AddedAt) });
                // A project that brought new files into the library has an entry of its own beside the one for the files.
                if (!incoming.Deleted && incoming.RevisionId is { } revision && (log.Revisions.Contains(revision) || added.Any(a => a.RevisionId == revision)))
                    broughtFiles.Add(project.Id);
            });
            log.Entry = LogAdded(db, tx, log, userName, added);
            Each(batch.Marks, m => m.Id, m => IsValid(m) ? m.Kind : null, incoming => { if (ReceiveMark(db, tx, incoming, viewer, restore.Marks) is { } refused) Reject(incoming.Id, refused); });

            Each(batch.ProjectVersions, v => v.Id, v => IsValid(v) ? v.Details.Name : null, incoming =>
            {
                var known = FindVersion(db, tx, incoming.Id) is not null;
                if (ReceiveVersion(db, tx, incoming, viewer, restore.ProjectVersions) is { } refused) Reject(incoming.Id, refused);
                // Its entry stands for the change of the project too.
                else if (!known && !incoming.Deleted && FindProject(db, tx, incoming.ProjectId) is { } project && IsShared(project) && !log.NewProjects.Contains(project.Id)) log.LoggedProjects.Add(project.Id);
            });
            foreach (var id in broughtFiles) LogProject(db, tx, log, userName, log.NewProjects.Contains(id) ? "created" : "changed", FindProject(db, tx, id)!);

            // One damaged record must not stop the others, so each is checked and saved by itself.
            void Each<T>(List<T>? records, Func<T, string?> id, Func<T, string?> required, Action<T> apply) where T : class
            {
                foreach (var record in records ?? [])
                {
                    if (record is null || !IsValidId(id(record)) || string.IsNullOrWhiteSpace(required(record))) { Reject(record is null ? null : id(record), "A record is not valid."); continue; }
                    tx.Save("record");
                    try { apply(record); tx.Release("record"); }
                    catch (Exception ex) when (ex is SqliteException { SqliteErrorCode: 19 } or ArgumentException or UriFormatException)
                    {
                        tx.Rollback("record");
                        Reject(id(record), "A record is not valid.");
                    }
                }
            }

            void Reject(string? id, string reason)
            {
                rejected.Add(new PushRejection(id ?? "", reason));
                if (id is not null && FindDevice(db, tx, id) is { } device) restore.Devices.Add(device);
            }
        });
        log.Revisions.UnionWith(added.Select(a => a.RevisionId));
        KeepBatch(userName, batchName, log);
        return new PushResponse(LibraryId, rejected, restore);
    }

    private static string DeletedBySomeone(string name) => $"'{name}' was deleted on the server. Only an administrator, or the person who deleted it, can put it back.";

    private static Device Merge(Device server, Device app)
    {
        var newer = app.UpdatedAt >= server.UpdatedAt ? app : server;
        // If nobody else touched the notes, the app's are simply the newer ones, even if they are shorter or empty.
        var notes = app.NotesBase is not null && app.NotesBase == DeviceNotes.Fingerprint(server.Notes) ? app.Notes
            : server.Notes == app.Notes || string.IsNullOrEmpty(app.Notes) ? server.Notes
            : string.IsNullOrEmpty(server.Notes) || app.Notes.Contains(server.Notes, StringComparison.Ordinal) ? app.Notes
            : server.Notes.Contains(app.Notes, StringComparison.Ordinal) ? server.Notes
            : $"{server.Notes}\n\n---\n\nAlso written by {app.UpdatedBy} while offline:\n\n{app.Notes}";
        return newer with
        {
            Vendor = newer.Vendor ?? server.Vendor, Model = newer.Model ?? server.Model, Ident = newer.Ident ?? server.Ident,
            Notes = notes, Deleted = newer.Deleted, CreatedAt = server.CreatedAt, CreatedBy = server.CreatedBy,
        };
    }

    private static bool Same(Device a, Device b) => a with { Seq = 0, UpdatedAt = default, UpdatedBy = null, NotesBase = null } == b with { Seq = 0, UpdatedAt = default, UpdatedBy = null, NotesBase = null };
    private static string Describe(Device d) => string.Join(' ', new[] { d.Vendor, d.Model }.Where(v => v is not null)) is { Length: > 0 } text ? text : d.Ident ?? d.Format;
    private const int MostInName = 255;

    /// <summary>The name without a folder, and cut short if it is longer than any system allows.</summary>
    private static string SafeName(string name)
    {
        var safe = Path.GetFileName(name.Replace('\\', '/'));
        if (safe.Length > MostInName) safe = safe[..(MostInName - 20)] + (Path.GetExtension(safe) is { Length: <= 20 } ending ? ending : "");
        return safe.Length > 0 ? safe : "file";
    }

    private static bool IsValidId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigitLower);
    /// <summary>A computer with a wrong clock must not be able to win every later comparison.</summary>
    private static DateTimeOffset NotInFuture(DateTimeOffset value) => value > DateTimeOffset.UtcNow ? DateTimeOffset.UtcNow : value;

    // ---------------------------------------------------------------- app side

    /// <summary>Unsent changes, with the change count of each record so that edits made during a sync are not lost.</summary>
    internal (SyncBatch Batch, Dictionary<string, long> Marks) GetUnsent(int limit)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        var marks = new Dictionary<string, long>();
        List<T> Read<T>(string table, Func<SqliteDataReader, T> map, int room) => room <= 0 ? [] :
            Query(db, tx, $"SELECT * FROM {table} WHERE dirty > 0 ORDER BY {table switch { "project_items" => "added_at", "marks" => "set_at", "project_versions" => "major, minor", _ => "created_at" }}, id LIMIT {room}", r =>
            {
                marks[table + Text(r, "id")] = Number(r, "dirty");
                return map(r);
            });
        // Devices go first and completely, because revisions and pictures refer to them.
        var bases = Query(db, tx, "SELECT key, value FROM meta WHERE key LIKE 'notes_base:%'", r => (Key: r.GetString(0), Value: r.GetString(1))).ToDictionary(b => b.Key, b => b.Value);
        var devices = Read("devices", r => ReadDevice(r) is var d && bases.TryGetValue(NotesBase + d.Id, out var from) ? d with { NotesBase = from } : d, limit);
        var revisions = Read("revisions", ReadRevision, limit - devices.Count);
        var pictures = Read("pictures", ReadAttachment, limit - devices.Count - revisions.Count);
        var projects = Read("projects", ReadProject, limit - devices.Count - revisions.Count - pictures.Count);
        var items = Read("project_items", ReadItem, limit - devices.Count - revisions.Count - pictures.Count - projects.Count);
        // Last, because the server compares the contents with what came before.
        var versions = Read("project_versions", ReadVersion, limit - devices.Count - revisions.Count - pictures.Count - projects.Count - items.Count).Select(v => WithFiles(db, tx, v)).ToList();
        var said = Read("marks", ReadMark, limit - devices.Count - revisions.Count - pictures.Count - projects.Count - items.Count - versions.Count);
        return (new SyncBatch { Devices = devices, Revisions = revisions, Pictures = pictures, Projects = projects, ProjectItems = items, ProjectVersions = versions, Marks = said }, marks);
    }

    public int CountUnsent()
    {
        using var db = Open();
        return Convert.ToInt32(Scalar(db, null, """
            SELECT (SELECT COUNT(*) FROM devices WHERE dirty > 0) + (SELECT COUNT(*) FROM revisions WHERE dirty > 0) + (SELECT COUNT(*) FROM pictures WHERE dirty > 0)
                + (SELECT COUNT(*) FROM projects WHERE dirty > 0) + (SELECT COUNT(*) FROM project_items WHERE dirty > 0)
                + (SELECT COUNT(*) FROM project_versions WHERE dirty > 0) + (SELECT COUNT(*) FROM marks WHERE dirty > 0)
            """));
    }

    internal void MarkSent(Dictionary<string, long> marks, HashSet<string> keep) => Write((db, tx) =>
    {
        foreach (var (key, mark) in marks)
        {
            var id = key[^32..];
            if (keep.Contains(id)) continue;
            Execute(db, tx, $"UPDATE {key[..^32]} SET dirty = 0 WHERE id = $id AND dirty = $mark", ("$id", id), ("$mark", mark));
            // Also if the notes changed again meanwhile: the server has other ones now, so both texts are kept in case of doubt.
            if (key.StartsWith("devices", StringComparison.Ordinal)) Execute(db, tx, "DELETE FROM meta WHERE key = $k", ("$k", NotesBase + id));
        }
    });

    /// <summary>Stores what the server sent. Records with newer unsent changes are left for the next sync.</summary>
    internal void ApplyPull(SyncBatch batch, long? cursor, bool force = false) => Write((db, tx) =>
    {
        bool Unsent(string table, string id) => !force && Convert.ToInt64(Scalar(db, tx, $"SELECT dirty FROM {table} WHERE id = $id", ("$id", id)) ?? 0L) > 0;
        foreach (var device in batch.Devices.Where(d => !Unsent("devices", d.Id))) SaveDevice(db, tx, device, $"seq = {device.Seq}, dirty = 0");
        foreach (var revision in batch.Revisions.Where(r => !Unsent("revisions", r.Id))) InsertRevision(db, tx, revision, $"seq = {revision.Seq}, dirty = 0");
        foreach (var picture in batch.Pictures.Where(p => !Unsent("pictures", p.Id))) UpsertAttachment(db, tx, picture, $"seq = {picture.Seq}, dirty = 0");
        foreach (var project in batch.Projects.Where(p => !Unsent("projects", p.Id))) SaveProject(db, tx, project, $"seq = {project.Seq}, dirty = 0");
        foreach (var item in batch.ProjectItems.Where(i => !Unsent("project_items", i.Id) && FindProject(db, tx, i.ProjectId) is not null))
            SaveItem(db, tx, item, $"seq = {item.Seq}, dirty = 0");
        foreach (var version in batch.ProjectVersions.Where(v => !Unsent("project_versions", v.Id) && FindProject(db, tx, v.ProjectId) is not null))
            InsertVersion(db, tx, version, $"seq = {version.Seq}, dirty = 0");
        foreach (var mark in batch.Marks.Where(m => !Unsent("marks", m.Id))) SaveMark(db, tx, mark, $"seq = {mark.Seq}, dirty = 0");
        // The server's author and time are the ones to keep for revisions it accepted under the signed-in name.
        foreach (var r in batch.Revisions) Execute(db, tx, "UPDATE revisions SET author = $a, created_at = $c WHERE id = $id", ("$a", r.Author), ("$c", Date(r.CreatedAt)), ("$id", r.Id));
        // So is its community number. A server from before these numbers sends none, and then the one from here stays.
        foreach (var r in batch.Revisions.Where(r => r.CommunityMajor > 0)) Execute(db, tx, "UPDATE revisions SET community_major = $a, community_minor = $b, community_base = $v WHERE id = $id", ("$a", r.CommunityMajor), ("$b", r.CommunityMinor), ("$v", r.CommunityBase), ("$id", r.Id));
        foreach (var id in batch.Revisions.Select(r => r.DeviceId).Concat(batch.Pictures.Select(p => p.DeviceId)).Concat(batch.Marks.Select(m => m.DeviceId)).Distinct()) Refresh(db, tx, id);
        if (cursor is not null)
            Execute(db, tx, "INSERT INTO meta VALUES ('sync_cursor', $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$v", cursor.Value.ToString()));
    });

    /// <summary>Starts over against a different server: everything here counts as unsent.</summary>
    internal void ResetSync(string serverLibraryId) => Write((db, tx) =>
    {
        ForgetServerMarks(db, tx);
        foreach (var table in new[] { "devices", "revisions", "pictures", "projects", "project_items", "project_versions", "marks" }) Execute(db, tx, $"UPDATE {table} SET seq = 0, dirty = dirty + 1");
        Execute(db, tx, "DELETE FROM shared_once");
        Execute(db, tx, "INSERT INTO meta VALUES ('sync_library', $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$v", serverLibraryId));
        Execute(db, tx, "DELETE FROM meta WHERE key = 'sync_cursor'");
    });

    /// <summary>
    /// The server was put back from a backup. Everything here is offered again, so that work done after the backup returns.
    /// Projects of others are left to their owners' apps, as the server takes whoever sends a new project for its owner.
    /// </summary>
    internal void ResyncAfterRestore(string userName) => Write((db, tx) =>
    {
        foreach (var table in new[] { "devices", "revisions", "pictures" }) Execute(db, tx, $"UPDATE {table} SET seq = 0, dirty = dirty + 1");
        // Each person offers only what they said themselves. The rest comes back from the server or from the others.
        Execute(db, tx, "DELETE FROM marks WHERE kind = 'signature' OR set_by IS NULL OR set_by <> $u COLLATE NOCASE", ("$u", userName));
        Execute(db, tx, "UPDATE marks SET seq = 0, dirty = dirty + 1");
        const string mine = "owner IS NULL OR owner = $u COLLATE NOCASE";
        Execute(db, tx, $"UPDATE project_items SET seq = 0, dirty = dirty + 1 WHERE project_id IN (SELECT id FROM projects WHERE {mine})", ("$u", userName));
        Execute(db, tx, $"UPDATE project_versions SET seq = 0, dirty = dirty + 1 WHERE project_id IN (SELECT id FROM projects WHERE {mine})", ("$u", userName));
        Execute(db, tx, $"UPDATE projects SET seq = 0, dirty = dirty + 1 WHERE {mine}", ("$u", userName));
        Execute(db, tx, "DELETE FROM meta WHERE key = 'sync_cursor'");
    });

    /// <summary>Someone else signed in on this computer. Drop projects they may not see and fetch everything they may.</summary>
    internal void ForgetOthersProjects(string userName) => Write((db, tx) =>
    {
        const string others = "SELECT id FROM projects WHERE dirty = 0 AND owner IS NOT NULL AND owner <> $u COLLATE NOCASE";
        Execute(db, tx, $"DELETE FROM project_items WHERE dirty = 0 AND project_id IN ({others})", ("$u", userName));
        Execute(db, tx, $"DELETE FROM project_versions WHERE dirty = 0 AND project_id IN ({others})", ("$u", userName));
        Execute(db, tx, $"DELETE FROM projects WHERE id IN ({others}) AND NOT EXISTS (SELECT 1 FROM project_items i WHERE i.project_id = projects.id) AND NOT EXISTS (SELECT 1 FROM project_versions v WHERE v.project_id = projects.id)", ("$u", userName));
        Execute(db, tx, "DELETE FROM meta WHERE key = 'sync_cursor'");
    });
}
