using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

public static class RecycleKinds
{
    public const string Device = "device", Revision = "revision", Picture = AttachmentKinds.Picture, Document = AttachmentKinds.Document, Project = "project", Version = "version";
}

/// <summary>Something that was deleted and can still be restored.</summary>
/// <param name="Until">When it is removed for good.</param>
public sealed record RecycledItem(string Kind, string Id, string Name, string? DeviceId, string? Device, string? DeletedBy, DateTimeOffset DeletedAt, DateTimeOffset Until);

/// <summary>
/// On the server: the recycle bin and the audit trail. Deleting still only sets the flag of the record, so that it can be synced. Who
/// deleted it and when is kept here, apart from the records, because an app must not be able to say so.
/// </summary>
public sealed partial class Repository
{
    public const int MostRecycleDays = 3650;
    private const int NormalRecycleDays = 30;

    /// <summary>How long deleted things can be restored.</summary>
    public int RecycleDays
    {
        get => int.TryParse(GetSetting("recycle_days"), out var days) ? days : NormalRecycleDays;
        set
        {
            if (value is < 1 or > MostRecycleDays) throw new DeviceRepoException($"Enter a number of days from 1 to {MostRecycleDays}.");
            SetSetting("recycle_days", value.ToString());
        }
    }

    /// <summary>Whether people may look at the library without signing in.</summary>
    public bool AllowsVisitors { get => GetSetting("visitors") == "1"; set => SetSetting("visitors", value ? "1" : null); }

    private void CreateRecycleTables(SqliteConnection db)
    {
        Execute(db, null, """
            -- purged: removed for good. The record stays marked as deleted, so that the apps hear of it.
            CREATE TABLE IF NOT EXISTS recycled (kind TEXT NOT NULL, id TEXT NOT NULL, deleted_by TEXT COLLATE NOCASE, deleted_at TEXT NOT NULL, purged INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (id));
            """);
        CreateRequestTable(db);
        // What an earlier version deleted. Nobody knows any more who did it, so only administrators can restore it, and its time starts now.
        using var tx = db.BeginTransaction();
        foreach (var (kind, table) in new[] { ("'device'", "devices"), ("'revision'", "revisions"), ("kind", "pictures"), ("'project'", "projects") })
            Execute(db, tx, $"INSERT INTO recycled SELECT {kind}, id, NULL, $at, 0 FROM {table} WHERE deleted = 1 AND id NOT IN (SELECT id FROM recycled)", ("$at", Date(DateTimeOffset.UtcNow)));
        tx.Commit();
    }

    /// <summary>Notes that a record was deleted or came back. To be called wherever the flag of a record may have changed.</summary>
    /// <param name="listed">Whether what comes back is in the audit trail as an added file.</param>
    private void Track(SqliteConnection db, SqliteTransaction tx, string kind, string id, string? name, bool was, bool isDeleted, string? user, bool listed = false)
    {
        if (!_isServer || was == isDeleted) return;
        // What was removed for good and is added again is new.
        listed |= !isDeleted && IsPurged(db, tx, id);
        if (isDeleted) Execute(db, tx, "INSERT OR REPLACE INTO recycled VALUES ($k, $id, $u, $at, 0)", ("$k", kind), ("$id", id), ("$u", user), ("$at", Date(DateTimeOffset.UtcNow)));
        else Execute(db, tx, "DELETE FROM recycled WHERE id = $id", ("$id", id));
        if (!listed) Audit(db, tx, user, isDeleted ? "deleted" : "restored", kind, id, name);
        if (isDeleted && kind == RecycleKinds.Project) CloseRequests(db, tx, id, RequestStates.Deleted, user);
    }

    /// <summary>Administrators may bring anything back, others what they deleted themselves.</summary>
    private bool MayRestore(SqliteConnection db, SqliteTransaction? tx, string id, string? user, bool isAdmin) =>
        !_isServer || isAdmin || user is not null && Scalar(db, tx, $"SELECT 1 FROM recycled x WHERE id = $id AND purged = 0 AND (deleted_by = $u OR {OwnVersion})", ("$id", id), ("$u", user)) is not null;

    /// <summary>A version that the server deleted because there were too many. The owner of the project can restore it.</summary>
    private const string OwnVersion = "x.kind = 'version' AND x.deleted_by IS NULL AND EXISTS (SELECT 1 FROM project_versions w JOIN projects o ON o.id = w.project_id WHERE w.id = x.id AND o.owner = $u COLLATE NOCASE)";

    /// <summary>What was removed for good is out of the library, so anyone may add its file again like any other.</summary>
    private bool IsPurged(SqliteConnection db, SqliteTransaction? tx, string id) =>
        _isServer && Scalar(db, tx, "SELECT 1 FROM recycled WHERE id = $id AND purged = 1", ("$id", id)) is not null;

    private bool MayAddAgain(SqliteConnection db, SqliteTransaction? tx, string id, string? user, bool isAdmin) => MayRestore(db, tx, id, user, isAdmin) || IsPurged(db, tx, id);

    /// <summary>What this person can restore, the latest first.</summary>
    public List<RecycledItem> GetRecycled(Viewer viewer)
    {
        using var db = Open();
        var days = TimeSpan.FromDays(RecycleDays);
        return Query(db, null, $"""
            SELECT x.kind, x.id, x.deleted_by, x.deleted_at, d.id AS device_id,
                COALESCE(p.name, vp.name || ', version ' || v.major || '.' || v.minor, r.file_name, a.caption, NULLIF(a.file_name, ''), a.url, d.model, d.ident, d.format) AS name,
                CASE WHEN x.kind IN ('project', 'version') THEN NULL ELSE TRIM(COALESCE(d.vendor, '') || ' ' || COALESCE(d.model, d.ident, d.format)) END AS device
            FROM recycled x LEFT JOIN revisions r ON r.id = x.id LEFT JOIN pictures a ON a.id = x.id LEFT JOIN projects p ON p.id = x.id
                LEFT JOIN project_versions v ON v.id = x.id LEFT JOIN projects vp ON vp.id = v.project_id
                LEFT JOIN devices d ON d.id = COALESCE(r.device_id, a.device_id, x.id)
            WHERE x.purged = 0{WithoutProjects("x.kind")} AND ($all OR x.deleted_by = $u OR {OwnVersion}) ORDER BY x.deleted_at DESC, x.id
            """, r => new RecycledItem(Text(r, "kind")!, Text(r, "id")!, Text(r, "name") ?? "", Text(r, "device_id"), Text(r, "device"), Text(r, "deleted_by"), Date(r, "deleted_at"), Date(r, "deleted_at") + days),
            ("$all", viewer.IsAdmin), ("$u", viewer.Name));
    }

    /// <summary>Takes something out of the recycle bin.</summary>
    public void RestoreDeleted(string id, Viewer viewer) => Write((db, tx) =>
    {
        // The same answer for what is not there and what is not theirs.
        var kind = Scalar(db, tx, $"SELECT kind FROM recycled WHERE id = $id AND purged = 0{WithoutProjects()}", ("$id", id)) as string;
        if (kind is null || !MayRestore(db, tx, id, viewer.Name, viewer.IsAdmin)) throw new NotFoundException("That is not in your recycle bin. It may have been restored or removed for good already.");
        var now = DateTimeOffset.UtcNow;
        string? name;
        switch (kind)
        {
            case RecycleKinds.Device:
                var device = FindDevice(db, tx, id)!;
                SaveDevice(db, tx, device with { Deleted = false, UpdatedAt = now, UpdatedBy = viewer.Name });
                name = Describe(device);
                break;
            case RecycleKinds.Project:
                var project = FindProject(db, tx, id)!;
                SaveProject(db, tx, project with { Deleted = false, UpdatedAt = now, UpdatedBy = viewer.Name });
                // Apps may have dropped its files with it.
                TouchItems(db, tx, id);
                name = project.Name;
                break;
            case RecycleKinds.Version:
                var version = FindVersion(db, tx, id)!;
                var versioned = FindProject(db, tx, version.ProjectId)!;
                if (versioned.Deleted) throw new DeviceRepoException("The project that this belongs to is deleted. Restore the project first.");
                Execute(db, tx, $"UPDATE project_versions SET deleted = 0, kept = 1, {Stamp(db, tx)} WHERE id = $id", ("$id", id));
                name = NameOf(versioned, version);
                break;
            case RecycleKinds.Revision:
                var revision = FindRevision(db, tx, id)!;
                NeedsDevice(revision.DeviceId, revision.Sha256);
                Execute(db, tx, $"UPDATE revisions SET deleted = 0, {Stamp(db, tx)} WHERE id = $id", ("$id", id));
                TouchDevice(db, tx, revision.DeviceId, viewer.Name);
                name = revision.FileName;
                break;
            default:
                var attachment = FindAttachment(db, tx, id)!;
                NeedsDevice(attachment.DeviceId, attachment.Sha256);
                Execute(db, tx, $"UPDATE pictures SET deleted = 0, {Stamp(db, tx)} WHERE id = $id", ("$id", id));
                TouchDevice(db, tx, attachment.DeviceId, viewer.Name);
                name = NameOf(attachment);
                break;
        }
        Track(db, tx, kind, id, name, true, false, viewer.Name);

        void NeedsDevice(string deviceId, string? sha)
        {
            if (FindDevice(db, tx, deviceId) is not { Deleted: false }) throw new DeviceRepoException("The device that this belongs to is deleted. Restore the device first.");
            if (sha is not null && !Blobs.Exists(sha)) throw new DeviceRepoException("The contents of this file are no longer on the server. Add the file again.");
        }
    });

    /// <summary>Someone who gets the name of an earlier user is not the one who deleted these things.</summary>
    public void ForgetWhoDeleted(string user) => Write((db, tx) =>
    {
        Execute(db, tx, "UPDATE recycled SET deleted_by = NULL WHERE deleted_by = $u", ("$u", user));
        Execute(db, tx, "UPDATE deletion_requests SET seen = 1 WHERE user = $u", ("$u", user));
        Execute(db, tx, "DELETE FROM meta WHERE key = $k", ("$k", OwnKey(user)));
    });

    /// <summary>Removes for good what has been in the recycle bin for too long. Its contents go with <see cref="RemoveUnusedContents"/>.</summary>
    private void Purge(SqliteConnection db, SqliteTransaction tx, DateTimeOffset now)
    {
        var old = Query(db, tx, $"SELECT kind, id FROM recycled WHERE purged = 0 AND deleted_at < $o{WithoutProjects()}", r => (Kind: r.GetString(0), Id: r.GetString(1)), ("$o", Date(now - TimeSpan.FromDays(RecycleDays))));
        foreach (var (kind, id) in old)
        {
            Execute(db, tx, "UPDATE recycled SET purged = 1 WHERE id = $id", ("$id", id));
            var name = kind switch
            {
                RecycleKinds.Device => Describe(FindDevice(db, tx, id)!), RecycleKinds.Project => FindProject(db, tx, id)!.Name,
                RecycleKinds.Version => FindVersion(db, tx, id) is var v ? NameOf(FindProject(db, tx, v!.ProjectId)!, v) : "",
                RecycleKinds.Revision => FindRevision(db, tx, id)!.FileName, _ => NameOf(FindAttachment(db, tx, id)!),
            };
            Audit(db, tx, null, "removed", kind, id, name);
            if (kind != RecycleKinds.Device) continue;
            // Its files go too. Otherwise they would be back, without contents, once someone adds the device again.
            foreach (var table in new[] { "revisions", "pictures" })
                foreach (var child in Query(db, tx, $"SELECT id FROM {table} WHERE device_id = $id", r => r.GetString(0), ("$id", id)))
                {
                    Execute(db, tx, $"UPDATE {table} SET deleted = 1, {Stamp(db, tx)} WHERE id = $id AND deleted = 0", ("$id", child));
                    Execute(db, tx, $"INSERT INTO recycled SELECT {(table == "revisions" ? "'revision'" : "kind")}, id, NULL, $at, 1 FROM {table} WHERE id = $id ON CONFLICT DO UPDATE SET purged = 1", ("$at", Date(now)), ("$id", child));
                }
            Execute(db, tx, $"UPDATE devices SET {Stamp(db, tx)} WHERE id = $id", ("$id", id));
            Refresh(db, tx, id);
        }
    }

    private static string NameOf(Attachment a) => a.Caption ?? (a.FileName.Length > 0 ? a.FileName : a.Url ?? "");

    private static Attachment? FindAttachment(SqliteConnection db, SqliteTransaction? tx, string id) =>
        Query(db, tx, "SELECT * FROM pictures WHERE id = $id", ReadAttachment, ("$id", id)).FirstOrDefault();
}
