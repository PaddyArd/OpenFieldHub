using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>On the server: who may read which contents, and which contents can go.</summary>
public sealed partial class Repository
{
    /// <summary>An app sends the record right after the contents. After this time it is not coming any more.</summary>
    private static readonly TimeSpan KeepUploads = TimeSpan.FromDays(1);
    /// <summary>What one person may have sent without a record. More than an app sends at once: 300 files of 64 MB.</summary>
    private const long MostWaiting = 20L << 30;

    /// <summary>What the server has to hold: everything that is in the library, a project or the recycle bin.</summary>
    internal const string NeededContents = """
        SELECT sha256 FROM revisions WHERE id NOT IN (SELECT id FROM recycled WHERE purged = 1)
        UNION SELECT sha256 FROM pictures WHERE sha256 IS NOT NULL AND id NOT IN (SELECT id FROM recycled WHERE purged = 1)
        UNION SELECT sha256 FROM project_items WHERE deleted = 0 AND project_id NOT IN (SELECT id FROM recycled WHERE purged = 1)
        UNION SELECT f.sha256 FROM project_version_files f JOIN project_versions v ON v.id = f.version_id
            WHERE v.id NOT IN (SELECT id FROM recycled WHERE purged = 1) AND v.project_id NOT IN (SELECT id FROM recycled WHERE purged = 1)
        """;
    /// <summary>Files that people sent and that wait for an administrator. Apart, because a library of an older server does not have the table.</summary>
    internal const string SubmittedContents = "SELECT sha256 FROM submissions WHERE state = 'waiting' AND sha256 IS NOT NULL";
    /// <summary>What something in the library, a project or a version names, also if that was deleted.</summary>
    private const string RecordedContents = "SELECT sha256 FROM revisions UNION SELECT sha256 FROM pictures WHERE sha256 IS NOT NULL UNION SELECT sha256 FROM project_items UNION SELECT sha256 FROM project_version_files";

    private void CreateServerTables()
    {
        using var db = Open();
        Execute(db, null, """
            CREATE INDEX IF NOT EXISTS ix_revisions_sha ON revisions (sha256);
            CREATE INDEX IF NOT EXISTS ix_pictures_sha ON pictures (sha256);
            CREATE INDEX IF NOT EXISTS ix_items_sha ON project_items (sha256);
            CREATE TABLE IF NOT EXISTS uploads (sha256 TEXT NOT NULL, user TEXT NOT NULL COLLATE NOCASE, size INTEGER NOT NULL, at TEXT NOT NULL, PRIMARY KEY (sha256, user));
            CREATE TABLE IF NOT EXISTS unneeded (sha256 TEXT PRIMARY KEY, since TEXT NOT NULL);
            """);
        CreateRecycleTables(db);
        CreateAuditTables(db);
        CreateSubmissionTables(db);
    }

    /// <summary>Saves contents that an app sends ahead of the record they belong to.</summary>
    public void SaveUpload(byte[] data, string user)
    {
        using var adding = Adding();
        using (var db = Open())
        {
            var waiting = Convert.ToInt64(Scalar(db, null, """
                SELECT COALESCE(SUM(size), 0) FROM uploads u WHERE user = $u AND NOT EXISTS (SELECT 1 FROM revisions WHERE sha256 = u.sha256)
                    AND NOT EXISTS (SELECT 1 FROM pictures WHERE sha256 = u.sha256) AND NOT EXISTS (SELECT 1 FROM project_items WHERE sha256 = u.sha256)
                    AND NOT EXISTS (SELECT 1 FROM project_version_files WHERE sha256 = u.sha256)
                """, ("$u", user)));
            if (waiting + data.LongLength > MostWaiting) throw new DeviceRepoException("Too many files were sent that belong to nothing. Try again tomorrow.");
        }
        var sha = Blobs.Save(data);
        lock (_writeLock)
        {
            using var db = Open();
            Execute(db, null, "INSERT INTO uploads VALUES ($s, $u, $n, $at) ON CONFLICT DO UPDATE SET at = $at", ("$s", sha), ("$u", user), ("$n", data.LongLength), ("$at", Date(DateTimeOffset.UtcNow)));
        }
    }

    /// <summary>
    /// Whether someone may fetch these contents: a file of the library, or of a project that they can see. Knowing the checksum is not
    /// enough, and asking for something that is not theirs gives the same answer as asking for something that does not exist.
    /// </summary>
    public bool CanRead(string sha, Viewer viewer)
    {
        if (!BlobStore.IsValidName(sha) || !Blobs.Exists(sha)) return false;
        using var db = Open();
        return CanRead(db, null, sha, viewer);
    }

    /// <summary>Whether this device is in the library and not deleted.</summary>
    public bool HasDevice(string id) { using var db = Open(); return FindDevice(db, null, id) is { Deleted: false }; }

    /// <summary>Whether a visitor who has not signed in may see this device. Templates belong to Siemens, and are no device files.</summary>
    public bool IsOpenToVisitors(string deviceId)
    {
        using var db = Open();
        return FindDevice(db, null, deviceId) is { Deleted: false } d && d.Format != FormatCodes.LinkTemplate;
    }

    /// <summary>Whether these are the contents of a file that visitors may see. What only a project holds is not.</summary>
    public bool IsContentOpenToVisitors(string sha)
    {
        if (!BlobStore.IsValidName(sha) || !Blobs.Exists(sha)) return false;
        using var db = Open();
        return Scalar(db, null, $"""
            SELECT 1 FROM devices d WHERE d.deleted = 0 AND d.format <> '{FormatCodes.LinkTemplate}' AND d.id IN (
                SELECT device_id FROM revisions WHERE sha256 = $s AND deleted = 0 UNION ALL SELECT device_id FROM pictures WHERE sha256 = $s AND deleted = 0 AND id NOT LIKE '{Identity.NotesPrefix}%') LIMIT 1
            """, ("$s", sha)) is not null;
    }

    private static bool CanRead(SqliteConnection db, SqliteTransaction? tx, string sha, Viewer viewer) =>
        Scalar(db, tx, "SELECT 1 FROM revisions WHERE sha256 = $s AND deleted = 0 UNION ALL SELECT 1 FROM pictures WHERE sha256 = $s AND deleted = 0 LIMIT 1", ("$s", sha)) is not null
        || Query(db, tx, """
            SELECT * FROM projects WHERE deleted = 0 AND id IN (SELECT project_id FROM project_items WHERE sha256 = $s AND deleted = 0
                UNION ALL SELECT v.project_id FROM project_version_files f JOIN project_versions v ON v.id = f.version_id WHERE f.sha256 = $s AND v.deleted = 0)
            """, ReadProject, ("$s", sha)).Any(viewer.CanSee);

    /// <summary>Whether contents are here that this person sent or may read. Otherwise a record could be used to get at the files of others.</summary>
    private bool Arrived(SqliteConnection db, SqliteTransaction tx, string? sha, Viewer viewer) => BlobStore.IsValidName(sha) && Blobs.Exists(sha!)
        && (Scalar(db, tx, "SELECT 1 FROM uploads WHERE sha256 = $s AND user = $u", ("$s", sha), ("$u", viewer.Name)) is not null || CanRead(db, tx, sha!, viewer));

    /// <summary>
    /// Empties the recycle bin of what was there too long, and removes contents that nothing uses. Files that were taken out of a project are kept as long as
    /// something in the recycle bin, and what was sent without a record for a day. Returns the number of files and the bytes that were freed.
    /// </summary>
    public (int Files, long Bytes) RemoveUnusedContents(DateTimeOffset now)
    {
        if (!_isServer) return default;
        _contents.EnterWriteLock();
        try
        {
            var gone = new List<string>();
            lock (_writeLock)
            {
                using var db = Open();
                using var tx = db.BeginTransaction();
                if (!IsCatalogue) TrimAllVersions(db, tx);
                Purge(db, tx, now);
                Execute(db, tx, "DELETE FROM submissions WHERE state <> 'waiting' AND decided_at < $d", ("$d", Date(now - KeepDecided)));
                var keep = TimeSpan.FromDays(RecycleDays);
                HashSet<string> Read(string sql, params (string, object?)[] args) => [.. Query(db, tx, sql, r => r.GetString(0), args)];
                var recorded = Read(RecordedContents);
                var needed = Read($"{NeededContents} UNION {SubmittedContents} UNION SELECT sha256 FROM uploads WHERE at >= $u", ("$u", Date(now - KeepUploads)));
                // Projects wait for the server to be a workspace again, with the files that were taken out of them.
                if (IsCatalogue) needed.UnionWith(Read("SELECT sha256 FROM project_items WHERE project_id NOT IN (SELECT id FROM recycled WHERE purged = 1)"));
                // These have had their time in the recycle bin.
                var purged = Read("""
                    SELECT sha256 FROM revisions WHERE deleted = 1 UNION SELECT sha256 FROM pictures WHERE deleted = 1 AND sha256 IS NOT NULL
                    UNION SELECT i.sha256 FROM project_items i JOIN projects p ON p.id = i.project_id WHERE p.deleted = 1
                    UNION SELECT f.sha256 FROM project_version_files f JOIN project_versions v ON v.id = f.version_id JOIN projects p ON p.id = v.project_id WHERE v.deleted = 1 OR p.deleted = 1
                    EXCEPT SELECT i.sha256 FROM project_items i JOIN projects p ON p.id = i.project_id WHERE i.deleted = 1 AND p.deleted = 0
                    """);
                var sent = Read("SELECT sha256 FROM uploads");
                var since = Query(db, tx, "SELECT sha256, since FROM unneeded", r => (Sha: r.GetString(0), Since: Date(r, "since"))).ToDictionary(r => r.Sha, r => r.Since);
                foreach (var sha in since.Keys.Where(needed.Contains)) Execute(db, tx, "DELETE FROM unneeded WHERE sha256 = $s", ("$s", sha));
                foreach (var sha in Blobs.All().Where(s => !needed.Contains(s)))
                {
                    if (purged.Contains(sha) || sent.Contains(sha) && !recorded.Contains(sha) || since.TryGetValue(sha, out var at) && now - at >= keep)
                    {
                        gone.Add(sha);
                        Execute(db, tx, "DELETE FROM unneeded WHERE sha256 = $s", ("$s", sha));
                    }
                    else if (!since.ContainsKey(sha)) Execute(db, tx, "INSERT INTO unneeded VALUES ($s, $n)", ("$s", sha), ("$n", Date(now)));
                }
                Execute(db, tx, "DELETE FROM uploads WHERE at < $u", ("$u", Date(now - KeepUploads)));
                tx.Commit();
            }
            return (gone.Count, gone.Sum(Blobs.Delete));
        }
        finally { _contents.ExitWriteLock(); }
    }
}
