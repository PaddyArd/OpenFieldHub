using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>What an app keeps on this computer. The details of the whole library are always there.</summary>
public enum OfflineMode { Chosen, DeviceFiles, Everything }

/// <summary>Which supporting files are kept with a device or a project that is kept offline.</summary>
public sealed record OfflineChoice(bool Pictures, bool Documents);

/// <summary>The supporting files of some devices, to offer them with a download. Web links are not counted.</summary>
public sealed record Supporting(int Pictures, long PictureBytes, int Documents, long DocumentBytes);

/// <param name="Files">The export fails without these.</param>
/// <param name="Supporting">These are left out if they cannot be fetched.</param>
public sealed record NeededContents(List<string> Files, List<string> Supporting);

public sealed partial class Repository
{
    /// <summary>
    /// Held for reading while contents are saved and recorded, and for writing while contents are removed. Without it a file
    /// that is added again could be removed between those two steps.
    /// </summary>
    private readonly ReaderWriterLockSlim _contents = new(LockRecursionPolicy.SupportsRecursion);

    private Held Adding() { _contents.EnterReadLock(); return new Held(_contents.ExitReadLock); }
    private readonly struct Held(Action release) : IDisposable { public void Dispose() => release(); }

    /// <summary>Selects the contents that are to be kept on this computer. $files and $all are 0 or 1.</summary>
    private const string Wanted = $"""
        SELECT r.sha256 FROM revisions r JOIN devices d ON d.id = r.device_id LEFT JOIN offline o ON o.id = d.id
            WHERE r.deleted = 0 AND d.deleted = 0 AND ($files OR o.id IS NOT NULL OR d.format = '{FormatCodes.LinkTemplate}')
        UNION SELECT p.sha256 FROM pictures p JOIN devices d ON d.id = p.device_id
            WHERE p.deleted = 0 AND d.deleted = 0 AND p.sha256 IS NOT NULL AND ($all OR EXISTS (
                SELECT 1 FROM offline o WHERE (CASE p.kind WHEN 'picture' THEN o.pictures ELSE o.documents END) AND (o.id = d.id OR o.id IN (
                    SELECT i.project_id FROM project_items i JOIN projects j ON j.id = i.project_id WHERE i.device_id = d.id AND i.deleted = 0 AND j.deleted = 0))))
        UNION SELECT i.sha256 FROM project_items i JOIN projects j ON j.id = i.project_id LEFT JOIN offline o ON o.id = j.id
            WHERE i.deleted = 0 AND j.deleted = 0 AND ($files OR o.id IS NOT NULL)
        UNION SELECT f.sha256 FROM project_version_files f JOIN project_versions v ON v.id = f.version_id JOIN projects j ON j.id = v.project_id LEFT JOIN offline o ON o.id = j.id
            WHERE v.deleted = 0 AND j.deleted = 0 AND ($all OR o.id IS NOT NULL)
        """;

    public OfflineMode OfflineMode
    {
        get => Enum.TryParse<OfflineMode>(GetSetting("offline_mode"), out var mode) ? mode : OfflineMode.Chosen;
        set => SetSetting("offline_mode", value.ToString());
    }

    /// <summary>The choice for one device or project, or null if it is not kept offline by itself.</summary>
    public OfflineChoice? GetOffline(string id)
    {
        using var db = Open();
        return Query(db, null, "SELECT * FROM offline WHERE id = $id", r => new OfflineChoice(Number(r, "pictures") != 0, Number(r, "documents") != 0), ("$id", id)).FirstOrDefault();
    }

    /// <summary>Marks devices or projects to be kept here. The next sync fetches what is missing.</summary>
    public void KeepOffline(IEnumerable<string> ids, OfflineChoice choice) => Write((db, tx) =>
    {
        foreach (var id in ids)
            Execute(db, tx, "INSERT INTO offline VALUES ($id, $p, $d) ON CONFLICT (id) DO UPDATE SET pictures = $p, documents = $d",
                ("$id", id), ("$p", choice.Pictures ? 1 : 0), ("$d", choice.Documents ? 1 : 0));
    });

    /// <summary>Takes back the choice, and removes the contents that nothing else here needs. Returns the bytes that were freed.</summary>
    public long ReleaseOffline(IReadOnlyCollection<string> ids)
    {
        Write((db, tx) => { foreach (var id in ids) Execute(db, tx, "DELETE FROM offline WHERE id = $id", ("$id", id)); });
        return RemoveUnneeded(ids);
    }

    /// <summary>Files that were made or added here are kept here, until someone decides otherwise.</summary>
    private void KeepOwn(SqliteConnection db, SqliteTransaction tx, string id)
    {
        if (!_isServer) Execute(db, tx, "INSERT INTO offline VALUES ($id, 1, 1) ON CONFLICT (id) DO NOTHING", ("$id", id));
    }

    private HashSet<string> GetWanted(SqliteConnection db, SqliteTransaction? tx)
    {
        var mode = OfflineMode;
        return Query(db, tx, Wanted, r => r.GetString(0), ("$files", mode == OfflineMode.Chosen ? 0 : 1), ("$all", mode == OfflineMode.Everything ? 1 : 0)).ToHashSet();
    }

    /// <summary>File contents that are to be kept here but have not been fetched yet.</summary>
    public List<string> GetMissingBlobs()
    {
        using var db = Open();
        return GetWanted(db, null).Where(s => BlobStore.IsValidName(s) && !Blobs.Exists(s)).ToList();
    }

    /// <summary>What could be removed: neither chosen to be kept, nor still waiting to be sent to the server.</summary>
    public (int Files, long Bytes) CountUnneeded()
    {
        var files = GetUnneeded(null);
        return (files.Count, files.Sum(Blobs.Length));
    }

    /// <summary>Removes contents that were only looked at. They can be fetched from the server again.</summary>
    /// <param name="ids">Devices and projects to limit this to, or null for all.</param>
    public long RemoveUnneeded(IReadOnlyCollection<string>? ids = null)
    {
        _contents.EnterWriteLock();
        try { return GetUnneeded(ids).Sum(Blobs.Delete); }
        finally { _contents.ExitWriteLock(); }
    }

    private List<string> GetUnneeded(IReadOnlyCollection<string>? ids)
    {
        // Without a server this computer holds the only copy.
        if (_isServer || GetSetting("sync_library") is null) return [];
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        const string records = """
            SELECT sha256, device_id AS owner, NULL AS project, seq, dirty FROM revisions UNION ALL SELECT sha256, device_id, NULL, seq, dirty FROM pictures WHERE sha256 IS NOT NULL
            UNION ALL SELECT sha256, device_id, project_id, seq, dirty FROM project_items
            UNION ALL SELECT f.sha256, f.device_id, v.project_id, v.seq, v.dirty FROM project_version_files f JOIN project_versions v ON v.id = f.version_id
            """;
        var chosen = ids?.ToHashSet();
        // A project also brings the supporting files of its devices.
        if (chosen is not null) chosen.UnionWith(Query(db, tx, "SELECT project_id, device_id FROM project_items WHERE device_id IS NOT NULL", r => (r.GetString(0), r.GetString(1))).Where(i => ids!.Contains(i.Item1)).Select(i => i.Item2).ToList());
        var all = Query(db, tx, records, r => (Sha: r.GetString(0), Owner: Text(r, "owner"), Project: Text(r, "project"), Sent: Number(r, "seq") > 0 && Number(r, "dirty") == 0));
        var needed = GetWanted(db, tx);
        needed.UnionWith(all.Where(r => !r.Sent).Select(r => r.Sha));
        return all.Where(r => chosen is null || r.Owner is not null && chosen.Contains(r.Owner) || r.Project is not null && chosen.Contains(r.Project))
            .Select(r => r.Sha).Distinct().Where(s => !needed.Contains(s) && BlobStore.IsValidName(s) && Blobs.Exists(s)).ToList();
    }

    // ---------------------------------------------------------------- supporting files

    /// <summary>Counts the supporting files of these devices. A project counts with the devices in it.</summary>
    public Supporting GetSupporting(IEnumerable<string> ids, bool anonymous = false)
    {
        using var db = Open();
        var devices = new HashSet<string>(ids);
        foreach (var project in devices.ToList()) devices.UnionWith(Items(db, null, project).Select(i => i.DeviceId).OfType<string>());
        var found = Query(db, null, "SELECT p.* FROM pictures p WHERE p.deleted = 0 AND p.sha256 IS NOT NULL", ReadAttachment).Where(a => devices.Contains(a.DeviceId) && (!anonymous || !Identity.IsNotes(a.Id))).DistinctBy(a => (a.Kind, a.Sha256)).ToLookup(a => a.Kind);
        var (pictures, documents) = (found[AttachmentKinds.Picture].ToList(), found[AttachmentKinds.Document].ToList());
        return new Supporting(pictures.Count, pictures.Sum(p => p.Size), documents.Count, documents.Sum(d => d.Size));
    }

    public NeededContents NeededForExport(IEnumerable<string> deviceIds, ExportOptions options)
    {
        var devices = deviceIds.Distinct().Select(GetDevice).ToList();
        return new NeededContents([.. devices.SelectMany(d => d.Lines).SelectMany(l => options.AllRevisions ? l.Revisions : l.Revisions.Where(r => r.Id == l.CurrentId)).Select(r => r.Sha256).Distinct()],
            [.. devices.SelectMany(d => Chosen(d, options.Pictures, options.Documents)).Select(a => a.Sha256).OfType<string>().Distinct()]);
    }

    public NeededContents NeededForProject(string id, bool pictures, bool documents, Viewer viewer, string? versionId = null)
    {
        var files = (versionId is null ? GetProject(id, viewer) : GetVersion(id, versionId, viewer)).Files;
        return new NeededContents([.. files.Select(f => f.Item.Sha256).Distinct()],
            [.. files.Where(f => f.Device is not null).Select(f => f.Device!.Id).Distinct().SelectMany(d => Chosen(GetDevice(d), pictures, documents)).Select(a => a.Sha256).OfType<string>().Distinct()]);
    }

    private static IEnumerable<Attachment> Chosen(DeviceDetail d, bool pictures, bool documents) => [.. pictures ? d.Pictures : [], .. documents ? d.Documents : []];
}
