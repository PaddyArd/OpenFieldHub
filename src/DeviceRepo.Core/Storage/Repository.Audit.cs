using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <param name="Files">For added device files: how many the entry stands for. <see cref="Repository.GetAddedFiles"/> lists them.</param>
public sealed record AuditEntry(long Number, DateTimeOffset At, string? User, string Action, string? Kind, string? Name, string? Via, int Files = 0);

/// <summary>A device file that someone added, as it was then.</summary>
/// <param name="Restored">The file or its device was in the recycle bin and came back with this.</param>
public sealed record AddedFile(string RevisionId, string DeviceId, string Name, string Device, bool Restored);

/// <summary>
/// On the server: the audit trail. Files that are added together have one entry, and the table audit_files lists them. Files can arrive in
/// several requests, so the list grows until the batch is over. The entry itself never changes.
/// </summary>
public sealed partial class Repository
{
    public const string BatchHeader = "X-DeviceRepo-Batch";
    /// <summary>For apps that do not say which requests belong to one sync.</summary>
    private static readonly TimeSpan SameSync = TimeSpan.FromMinutes(10), SameBatch = TimeSpan.FromHours(12);
    private static readonly AsyncLocal<string?> CurrentVia = new(), CurrentBatch = new();
    private readonly Dictionary<string, AddedBatch> _batches = [];

    /// <summary>Where the current request comes from, for the audit trail: the web page, or the name of a computer with the app.</summary>
    public static string? Via { get => CurrentVia.Value; set => CurrentVia.Value = value; }

    /// <summary>What the sender calls the batch that the current request is a part of, or null.</summary>
    public static string? Batch { get => CurrentBatch.Value; set => CurrentBatch.Value = value is { Length: > 0 and <= 64 } ? value : null; }

    /// <summary>What was logged for one import, one project or one sync.</summary>
    private sealed class AddedBatch
    {
        /// <summary>The entry for the files, once there is one.</summary>
        public long? Entry { get; set; }
        public HashSet<string> Revisions { get; init; } = [];
        /// <summary>Projects that this batch made.</summary>
        public HashSet<string> NewProjects { get; init; } = [];
        /// <summary>Projects that have an entry already. Whoever logs something else about a project adds it here.</summary>
        public HashSet<string> LoggedProjects { get; init; } = [];
        public DateTimeOffset LastUsed { get; set; } = DateTimeOffset.UtcNow;
        public AddedBatch Copy() => new() { Entry = Entry, Revisions = [.. Revisions], NewProjects = [.. NewProjects], LoggedProjects = [.. LoggedProjects] };
    }

    private void CreateAuditTables(SqliteConnection db) => Execute(db, null, """
        CREATE TABLE IF NOT EXISTS audit (number INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, user TEXT, action TEXT NOT NULL, kind TEXT, id TEXT, name TEXT, via TEXT);
        -- The device files of an entry. Names are kept, because the files can be deleted later.
        CREATE TABLE IF NOT EXISTS audit_files (entry INTEGER NOT NULL, id TEXT NOT NULL, device_id TEXT NOT NULL, name TEXT NOT NULL, device TEXT NOT NULL, restored INTEGER NOT NULL, PRIMARY KEY (entry, id));
        """);

    // ---------------------------------------------------------------- writing

    /// <summary>Writes something into the audit trail that is not about a record, such as a changed setting.</summary>
    public void Audit(string? user, string action, string? name)
    {
        lock (_writeLock)
        {
            using var db = Open();
            Audit(db, null, user, action, null, null, name);
        }
    }

    private static long Audit(SqliteConnection db, SqliteTransaction? tx, string? user, string action, string? kind, string? id, string? name) =>
        Convert.ToInt64(Scalar(db, tx, "INSERT INTO audit (at, user, action, kind, id, name, via) VALUES ($at, $u, $a, $k, $id, $n, $v) RETURNING number",
            ("$at", Date(DateTimeOffset.UtcNow)), ("$u", user), ("$a", action), ("$k", kind), ("$id", id), ("$n", name), ("$v", user is null ? null : Via)));

    /// <summary>What a person adds on the server is logged, but not what a program does without a request.</summary>
    private bool LogsAdded => _isServer && Via is not null;

    /// <summary>The batch of an earlier request under the same name, or a new one.</summary>
    private AddedBatch FindBatch(string? user, string? name)
    {
        if (!LogsAdded || name is null) return new AddedBatch();
        lock (_batches)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var (old, _) in _batches.Where(b => now - b.Value.LastUsed > SameBatch).ToList()) _batches.Remove(old);
            var key = Key(user, name);
            if (!_batches.TryGetValue(key, out var batch) || Batch is null && now - batch.LastUsed > SameSync) _batches[key] = batch = new AddedBatch();
            batch.LastUsed = now;
            return batch;
        }
    }

    private static string Key(string? user, string name) => $"{user?.ToLowerInvariant()}\n{Via}\n{name}";
    private void KeepBatch(string? user, string name, AddedBatch batch) { if (LogsAdded) lock (_batches) _batches[Key(user, name)] = batch; }

    /// <summary>Puts files on the list of the batch and returns its entry. To be set on the batch once the transaction is through.</summary>
    private long? LogAdded(SqliteConnection db, SqliteTransaction tx, AddedBatch batch, string? user, params IReadOnlyCollection<AddedFile> files)
    {
        if (!LogsAdded || files.Count == 0) return batch.Entry;
        var entry = batch.Entry ?? Audit(db, tx, user, "added", "file", null, null);
        foreach (var f in files)
            Execute(db, tx, "INSERT OR IGNORE INTO audit_files VALUES ($e, $id, $d, $n, $dn, $r)", ("$e", entry), ("$id", f.RevisionId), ("$d", f.DeviceId), ("$n", f.Name), ("$dn", f.Device), ("$r", f.Restored ? 1 : 0));
        return entry;
    }

    private static AddedFile Added(Revision revision, Device device, bool restored = false) => new(revision.Id, revision.DeviceId, revision.FileName, Describe(device), restored);

    /// <summary>Logs a project unless the batch did already.</summary>
    private void LogProject(SqliteConnection db, SqliteTransaction tx, AddedBatch batch, string? user, string action, Project project)
    {
        if (LogsAdded && batch.LoggedProjects.Add(project.Id)) Audit(db, tx, user, action, RecycleKinds.Project, project.Id, project.Name + (IsShared(project) ? "" : " (private)"));
    }

    private static bool IsShared(Project project) => project.Access != Access.Private;

    // ---------------------------------------------------------------- reading

    /// <param name="before">The number of the oldest entry that is already known, or null for the latest ones.</param>
    public List<AuditEntry> GetAudit(long? before, int limit)
    {
        using var db = Open();
        return Query(db, null, """
            SELECT a.number, a.at, a.user, a.action, a.kind, a.via, COUNT(f.id) AS files, CASE WHEN COUNT(f.id) = 1 THEN MIN(f.name) || ' (' || MIN(f.device) || ')' || CASE WHEN MIN(f.restored) THEN ', back from the recycle bin' ELSE '' END ELSE a.name END AS name
            FROM (SELECT * FROM audit WHERE $b IS NULL OR number < $b ORDER BY number DESC LIMIT $n) a LEFT JOIN audit_files f ON f.entry = a.number GROUP BY a.number ORDER BY a.number DESC
            """, r => new AuditEntry(Number(r, "number"), Date(r, "at"), Text(r, "user"), Text(r, "action")!, Text(r, "kind"), Text(r, "name") ?? (Number(r, "files") is > 1 and var n ? $"{n} device files" : null), Text(r, "via"), (int)Number(r, "files")),
            ("$b", before), ("$n", Math.Clamp(limit, 1, 1000)));
    }

    /// <summary>The device files that an entry of the audit trail stands for.</summary>
    public List<AddedFile> GetAddedFiles(long entry)
    {
        using var db = Open();
        return Query(db, null, "SELECT * FROM audit_files WHERE entry = $e ORDER BY device COLLATE NOCASE, name COLLATE NOCASE, id",
            r => new AddedFile(Text(r, "id")!, Text(r, "device_id")!, Text(r, "name")!, Text(r, "device")!, Number(r, "restored") != 0), ("$e", entry));
    }
}
