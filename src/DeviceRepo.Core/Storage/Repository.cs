using System.Text.Json;
using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>
/// The device library: a SQLite database plus a folder of file contents. The server and the desktop app use the same class.
/// The server numbers every change. The desktop app marks its own changes as unsynced instead.
/// </summary>
public sealed partial class Repository : IDisposable
{
    internal const int SchemaVersion = 7;
    private readonly string _connectionString;
    private readonly bool _isServer;
    private readonly Lock _writeLock = new();

    public BlobStore Blobs { get; }
    public string Folder { get; }

    /// <summary>Raised after local changes, outside any lock.</summary>
    public event Action? Changed;

    public Repository(string folder, bool isServer)
    {
        Folder = folder;
        _isServer = isServer;
        Directory.CreateDirectory(folder);
        Blobs = new BlobStore(Path.Combine(folder, "blobs"));
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "library.db"), ForeignKeys = true, DefaultTimeout = 30,
        }.ToString();
        var upgraded = CreateSchema();
        CreateSharedTable();
        if (isServer) CreateServerTables();
        if (upgraded < 5) CheckOldSignatures();
    }

    public void Dispose() => SqliteConnection.ClearPool(new SqliteConnection(_connectionString));

    // ---------------------------------------------------------------- schema

    /// <summary>Returns the version that the library had, or the current one if it is new.</summary>
    private int CreateSchema()
    {
        using var db = Open();
        Execute(db, null, "PRAGMA journal_mode = WAL");
        var version = Convert.ToInt32(Scalar(db, null, "PRAGMA user_version"));
        if (version > SchemaVersion)
            throw new DeviceRepoException("This library was created by a newer version of the application. Update the application to open it.");
        if (version == SchemaVersion) return version;
        if (version > 0) { Upgrade(db, version); return version; }
        using var tx = db.BeginTransaction();
        Execute(db, tx, """
            CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE devices (
                id TEXT PRIMARY KEY, format TEXT NOT NULL, vendor TEXT, vendor_id TEXT, model TEXT, ident TEXT, network TEXT,
                category TEXT, notes TEXT, created_at TEXT NOT NULL, created_by TEXT, updated_at TEXT NOT NULL, updated_by TEXT,
                deleted INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0,
                -- Worked out from the revisions and pictures:
                revision_count INTEGER NOT NULL DEFAULT 0, languages TEXT NOT NULL DEFAULT '', variants TEXT NOT NULL DEFAULT '',
                modified INTEGER NOT NULL DEFAULT 0, conflict INTEGER NOT NULL DEFAULT 0,
                picture_sha TEXT, picture_name TEXT, document_count INTEGER NOT NULL DEFAULT 0, search TEXT NOT NULL DEFAULT '', trust TEXT NOT NULL DEFAULT 'unverified');
            CREATE TABLE revisions (
                id TEXT PRIMARY KEY, device_id TEXT NOT NULL REFERENCES devices(id), variant TEXT NOT NULL, language TEXT NOT NULL,
                file_name TEXT NOT NULL, sha256 TEXT NOT NULL, size INTEGER NOT NULL, origin TEXT NOT NULL, notes TEXT, author TEXT,
                created_at TEXT NOT NULL, parent_id TEXT, merged_ids TEXT NOT NULL, model TEXT, vendor_revision TEXT, file_date TEXT,
                historical INTEGER NOT NULL, is_text INTEGER NOT NULL, warning TEXT, properties TEXT NOT NULL, image_names TEXT NOT NULL,
                community_major INTEGER NOT NULL DEFAULT 0, community_minor INTEGER NOT NULL DEFAULT 0, community_base TEXT,
                deleted INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0);
            -- Pictures and, with another kind, documents:
            CREATE TABLE pictures (
                id TEXT PRIMARY KEY, device_id TEXT NOT NULL REFERENCES devices(id), file_name TEXT NOT NULL, sha256 TEXT, url TEXT,
                caption TEXT, created_at TEXT NOT NULL, created_by TEXT, kind TEXT NOT NULL DEFAULT 'picture', size INTEGER NOT NULL DEFAULT 0,
                deleted INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE projects (
                id TEXT PRIMARY KEY, name TEXT NOT NULL, number TEXT, customer TEXT, site TEXT, area TEXT, plc TEXT, description TEXT, owner TEXT, access TEXT NOT NULL,
                created_at TEXT NOT NULL, updated_at TEXT NOT NULL, updated_by TEXT,
                deleted INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE project_items (
                id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id), device_id TEXT, revision_id TEXT, file_name TEXT NOT NULL,
                sha256 TEXT NOT NULL, size INTEGER NOT NULL, note TEXT, installed TEXT, replaces TEXT, added_at TEXT NOT NULL, added_by TEXT,
                deleted INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0);
            -- Only used in the app: the devices and projects that are kept on this computer.
            CREATE TABLE offline (id TEXT PRIMARY KEY, pictures INTEGER NOT NULL, documents INTEGER NOT NULL);
            CREATE INDEX ix_projects_seq ON projects (seq);
            CREATE INDEX ix_items_project ON project_items (project_id);
            CREATE INDEX ix_items_seq ON project_items (seq);
            CREATE INDEX ix_devices_vendor ON devices (vendor COLLATE NOCASE, model COLLATE NOCASE);
            CREATE INDEX ix_devices_seq ON devices (seq);
            CREATE INDEX ix_revisions_device ON revisions (device_id);
            CREATE INDEX ix_revisions_seq ON revisions (seq);
            CREATE INDEX ix_pictures_device ON pictures (device_id);
            CREATE INDEX ix_pictures_seq ON pictures (seq);
            """);
        Execute(db, tx, VersionTables);
        Execute(db, tx, MarkTable);
        Execute(db, tx, "INSERT INTO meta VALUES ('library_id', $id), ('seq', '0')", ("$id", Identity.New()));
        Execute(db, tx, $"PRAGMA user_version = {SchemaVersion}");
        tx.Commit();
        return SchemaVersion;
    }

    private void Upgrade(SqliteConnection db, int version)
    {
        var copy = Path.Combine(Folder, "library-before-upgrade.db");
        File.Delete(copy);
        Execute(db, null, "VACUUM INTO $copy", ("$copy", copy));
        using var tx = db.BeginTransaction();
        if (version < 2) AddDocuments(db, tx);
        // 2 to 3: the site, the plant area and the PLC of a project. What was written as "customer or site" stays the customer.
        if (version < 3) Execute(db, tx, "ALTER TABLE projects ADD COLUMN site TEXT; ALTER TABLE projects ADD COLUMN area TEXT; ALTER TABLE projects ADD COLUMN plc TEXT");
        // 3 to 4: versions of projects.
        if (version < 4) Execute(db, tx, VersionTables);
        // 6 to 7: community numbers. Before the marks, because that step reads revisions.
        if (version < 7) AddCommunityNumbers(db, tx);
        if (version < 5) AddMarks(db, tx);
        // 5 to 6: the installed firmware of each file in a project.
        if (version < 6) Execute(db, tx, "ALTER TABLE project_items ADD COLUMN installed TEXT" + (version < 4 ? "" : "; ALTER TABLE project_version_files ADD COLUMN installed TEXT"));
        // Edits of different versions of the vendor's file are no conflict since 7.
        if (version < 7) foreach (var id in Query(db, tx, $"SELECT DISTINCT device_id FROM revisions WHERE origin = '{Origins.Modified}' UNION SELECT id FROM devices WHERE conflict = 1", r => r.GetString(0))) Refresh(db, tx, id);
        // An app reads the server's list again from the start, for what the earlier version did not know.
        Execute(db, tx, "DELETE FROM meta WHERE key = 'sync_cursor'");
        Execute(db, tx, $"PRAGMA user_version = {SchemaVersion}");
        tx.Commit();
    }

    /// <summary>4 to 5: where files come from. Nobody has said so for those that are here, and no earlier version checked a signature.</summary>
    private static void AddMarks(SqliteConnection db, SqliteTransaction tx)
    {
        Execute(db, tx, MarkTable);
        Execute(db, tx, "ALTER TABLE devices ADD COLUMN trust TEXT NOT NULL DEFAULT 'unverified'");
        Execute(db, tx, "UPDATE revisions SET properties = replace(properties, 'Signed GSDX container', 'GSDX container') WHERE properties LIKE '%Signed GSDX container%'");
        foreach (var id in Query(db, tx, "SELECT id FROM devices WHERE modified = 1", r => r.GetString(0))) Refresh(db, tx, id);
    }

    private void AddDocuments(SqliteConnection db, SqliteTransaction tx)
    {
        // 1 to 2: documents, and a choice of what is kept offline. Until then an app held everything, so it goes on holding that.
        Execute(db, tx, """
            ALTER TABLE devices ADD COLUMN document_count INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE pictures ADD COLUMN kind TEXT NOT NULL DEFAULT 'picture';
            ALTER TABLE pictures ADD COLUMN size INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE offline (id TEXT PRIMARY KEY, pictures INTEGER NOT NULL, documents INTEGER NOT NULL);
            """);
        if (!_isServer) Execute(db, tx, "INSERT INTO offline SELECT id, 1, 1 FROM devices UNION SELECT id, 1, 1 FROM projects");
        foreach (var sha in Query(db, tx, "SELECT DISTINCT sha256 FROM pictures WHERE sha256 IS NOT NULL", r => r.GetString(0)).Where(BlobStore.IsValidName))
            Execute(db, tx, "UPDATE pictures SET size = $n WHERE sha256 = $sha", ("$n", Blobs.Length(sha)), ("$sha", sha));
    }

    // ---------------------------------------------------------------- settings

    public string LibraryId => GetSetting("library_id")!;

    public string? GetSetting(string key)
    {
        using var db = Open();
        return Scalar(db, null, "SELECT value FROM meta WHERE key = $k", ("$k", key)) as string;
    }

    public void SetSetting(string key, string? value)
    {
        lock (_writeLock)
        {
            using var db = Open();
            if (value is null) Execute(db, null, "DELETE FROM meta WHERE key = $k", ("$k", key));
            else Execute(db, null, "INSERT INTO meta VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$k", key), ("$v", value));
        }
    }

    // ---------------------------------------------------------------- reading

    /// <param name="skip">The filter to leave out, for counting its own values.</param>
    private static (string Sql, List<(string, object?)> Args) Filter(DeviceQuery query, string? skip = null)
    {
        // A deleted device without revisions was removed for good.
        var where = new List<string> { query.DeletedOnly ? "deleted = 1 AND revision_count > 0" : "deleted = 0", $"format <> '{FormatCodes.LinkTemplate}'" };
        var args = new List<(string, object?)>();
        void AnyOf(string name, List<string> values, string sql)
        {
            if (values.Count == 0 || name == skip) return;
            // {0} stands for the value.
            where.Add("(" + string.Join(" OR ", values.Take(200).Select((v, i) => { args.Add(($"${name}{i}", v)); return sql.Replace("{0}", $"${name}{i}"); })) + ")");
        }
        AnyOf("format", query.Formats, "format = {0}");
        AnyOf("vendor", query.Vendors, "vendor = {0} COLLATE NOCASE");
        AnyOf("network", query.Networks, "instr(', ' || lower(network) || ', ', ', ' || lower({0}) || ', ') > 0");
        AnyOf("category", query.Categories, "category = {0} COLLATE NOCASE");
        AnyOf("language", query.Languages, "instr('|' || languages || '|', '|' || {0} || '|') > 0");
        AnyOf("trust", query.Trust, "instr('|' || trust || '|', '|' || {0} || '|') > 0");
        if (query.WithPicture) where.Add("picture_sha IS NOT NULL");
        if (query.WithDocument) where.Add("document_count > 0");
        if (query.OfflineOnly) where.Add(IsOffline);
        if (query.ModifiedOnly) where.Add("modified = 1");
        if (query.ConflictsOnly) where.Add("conflict = 1");
        var words = (query.Text ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length && i < 10; i++)
        {
            where.Add($"search LIKE $w{i} ESCAPE '\\'");
            args.Add(($"$w{i}", "%" + words[i].Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
            if (query.WithoutNotes) where.Add(FoundOutsideNotes(words[i], $"$w{i}"));
        }
        return (string.Join(" AND ", where), args);
    }

    /// <summary>The column that is searched also holds the notes. This looks where a match is, for people who may not read them.</summary>
    private static string FoundOutsideNotes(string word, string like)
    {
        string Any(params string[] columns) => string.Join(" OR ", columns.Select(c => $"lower({c}) LIKE {like} ESCAPE '\\'"));
        var formats = FormatCodes.All.Where(f => f.Description.Contains(word, StringComparison.OrdinalIgnoreCase)).Select(f => $"'{f.Code}'");
        return $"""
            ({Any("vendor", "vendor_id", "model", "ident", "network", "category", "format")} OR format IN ({string.Join(", ", formats)})
                OR EXISTS (SELECT 1 FROM revisions r WHERE r.device_id = devices.id AND r.deleted = 0 AND ({Any("r.file_name", "r.model", "r.vendor_revision")}
                    OR EXISTS (SELECT 1 FROM json_each(r.properties) j WHERE {Any("j.value")})))
                OR EXISTS (SELECT 1 FROM pictures p WHERE p.device_id = devices.id AND p.deleted = 0 AND p.kind = 'document' AND p.id NOT LIKE '{Identity.NotesPrefix}%' AND ({Any("p.caption", "p.file_name")})))
            """;
    }

    private const string IsOffline = "EXISTS (SELECT 1 FROM offline o WHERE o.id = devices.id)";

    public DevicePage Search(DeviceQuery query)
    {
        var (filter, args) = Filter(query);
        var order = query.Sort switch
        {
            "updated" => "updated_at DESC, id",
            "model" => "model IS NULL, model COLLATE NOCASE, id",
            "ident" => "ident IS NULL, ident, id",
            "category" => "category IS NULL, category COLLATE NOCASE, vendor COLLATE NOCASE, model COLLATE NOCASE, id",
            "network" => "network IS NULL, network COLLATE NOCASE, vendor COLLATE NOCASE, model COLLATE NOCASE, id",
            "format" => "format, vendor COLLATE NOCASE, model COLLATE NOCASE, id",
            _ => "vendor IS NULL, vendor COLLATE NOCASE, model COLLATE NOCASE, id",
        };
        using var db = Open();
        var total = Convert.ToInt32(Scalar(db, null, $"SELECT COUNT(*) FROM devices WHERE {filter}", [.. args]));
        args.Add(("$limit", Math.Clamp(query.Limit, 1, 5000)));
        args.Add(("$offset", Math.Max(query.Offset, 0)));
        var items = Query(db, null, $"SELECT *, {IsOffline} AS offline FROM devices WHERE {filter} ORDER BY {order} LIMIT $limit OFFSET $offset", ReadSummary, [.. args]);
        return new DevicePage(items, total);
    }

    public Facets GetFacets(DeviceQuery? query = null)
    {
        query ??= new DeviceQuery();
        using var db = Open();
        List<Facet> Group(string column, string name, string? separator = null)
        {
            var (filter, args) = Filter(query, name);
            var values = Query(db, null, $"SELECT {column} FROM devices WHERE {filter} AND {column} IS NOT NULL AND {column} <> ''", r => r.GetString(0), [.. args]);
            return [.. values.SelectMany(v => separator is null ? [v] : v.Split(separator, StringSplitOptions.RemoveEmptyEntries).Distinct())
                .GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Select(g => new Facet(g.First(), g.Count())).OrderBy(f => f.Value, StringComparer.OrdinalIgnoreCase)];
        }
        int Count(string extra)
        {
            var (filter, args) = Filter(query);
            return Convert.ToInt32(Scalar(db, null, $"SELECT COUNT(*) FROM devices WHERE {filter}{extra}", [.. args]));
        }
        return new Facets(Group("format", "format"), Group("vendor", "vendor"), Group("network", "network", ", "), Group("category", "category"), Group("languages", "language", "|"),
            Count(""), Count(" AND conflict = 1"), Count(" AND modified = 1"), Count(" AND picture_sha IS NOT NULL"), Count(" AND document_count > 0"), Count(" AND " + IsOffline),
            [.. Group("trust", "trust", "|").OrderByDescending(f => TrustStates.Rank(f.Value))]);
    }

    public DeviceDetail GetDevice(string id)
    {
        using var db = Open();
        var device = FindDevice(db, null, id) ?? throw new NotFoundException("That device does not exist.");
        var revisions = Query(db, null, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", id));
        var attachments = Query(db, null, "SELECT * FROM pictures WHERE device_id = $id AND deleted = 0 ORDER BY created_at, id", ReadAttachment, ("$id", id)).ToLookup(a => a.Kind);
        return new DeviceDetail(device, BuildLines(revisions), [.. attachments[AttachmentKinds.Picture]],
            [.. attachments[AttachmentKinds.Document].OrderBy(d => d.Caption ?? d.FileName, StringComparer.OrdinalIgnoreCase)])
        {
            Trust = TrustByRevision(device, revisions, MarksOf(db, null, id)),
        };
    }

    private static Dictionary<string, FileTrust> TrustByRevision(Device device, List<Revision> revisions, List<Mark> marks) =>
        revisions.Where(r => !r.Deleted).ToDictionary(r => r.Id, r => TrustOf(device.Format, r, marks));

    public Revision GetRevision(string id)
    {
        using var db = Open();
        return FindRevision(db, null, id) is { Deleted: false } revision ? revision : throw new NotFoundException("That revision does not exist.");
    }

    public byte[] GetContent(Revision revision) => Blobs.Read(revision.Sha256);

    public TextContent GetText(Revision revision)
    {
        if (!revision.IsText) throw new DeviceRepoException("This is a binary file, so it cannot be shown as text. Export it instead.");
        return TextCodec.Decode(GetContent(revision));
    }

    /// <summary>
    /// Groups revisions into lines and finds the current one in each. Two edits of the same version of the vendor's file, of which neither
    /// came after the other, are a conflict that someone has to resolve. Edits of different versions stand side by side. Of those, the
    /// version is current that was added or restored last, so an edit of an older one leaves the current file as it is. Two versions that were
    /// added without knowing of each other are a conflict too.
    /// </summary>
    public static List<RevisionLine> BuildLines(List<Revision> all)
    {
        var byId = all.ToDictionary(r => r.Id);
        // Goes through deleted revisions too, so that deleting one in the middle does not bring its parent back.
        var before = all.ToDictionary(r => r.Id, r =>
        {
            var found = new HashSet<string>();
            var queue = new Queue<string>(Parents(r));
            while (queue.TryDequeue(out var id))
                if (found.Add(id) && byId.TryGetValue(id, out var parent))
                    foreach (var next in Parents(parent)) queue.Enqueue(next);
            return found;
        });
        var superseded = all.Where(r => !r.Deleted).SelectMany(r => before[r.Id]).ToHashSet();
        var lines = new List<RevisionLine>();
        foreach (var group in all.GroupBy(r => (Variant: r.Variant.ToLowerInvariant(), r.Language)))
        {
            var revisions = group.Where(r => !r.Deleted).OrderByDescending(r => r.Historical ? 0 : 1)
                .ThenByDescending(r => r.Historical ? r.FileDate : null, StringComparer.Ordinal)
                .ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
            if (revisions.Count == 0) continue;
            var heads = revisions.Where(r => !r.Historical && !superseded.Contains(r.Id)).ToList();
            var ends = revisions.Where(r => !revisions.Any(later => later.SourceVersion == r.SourceVersion && before[later.Id].Contains(r.Id))).ToList();
            var sources = heads.Select(h => h.SourceVersion).Distinct().ToList();
            // When a version became the current one: it was added, or it was restored or kept in place of another.
            var starts = group.Where(r => !r.Historical && (!Parents(r).Any() || Parents(r).Any(p => byId.TryGetValue(p, out var parent) && parent.SourceVersion != r.SourceVersion))).ToLookup(r => r.SourceVersion);
            var leading = sources.Where(s => !sources.Any(other => other != s && starts[s].All(a => starts[other].Any(b => before[b.Id].Contains(a.Id))))).ToList();
            var rivals = leading.Count == 0 ? heads : [.. heads.Where(h => leading.Contains(h.SourceVersion))];
            var current = rivals.FirstOrDefault() ?? revisions[0];
            // One conflict at a time: first which version is current, then the edits of each.
            var choices = new[] { leading.Count > 1 ? rivals : [] }.Concat(sources.Select(s => ends.Where(e => !e.Historical && e.SourceVersion == s).ToList()))
                // Two people adding the same contents is not a disagreement.
                .FirstOrDefault(c => c.Select(r => r.Sha256).Distinct().Count() > 1);
            lines.Add(new RevisionLine(revisions[0].Variant, group.Key.Language, current.Id, choices is not null, [.. (choices ?? heads).Select(r => r.Id)], revisions) { EndIds = [.. ends.Select(e => e.Id)] });
        }
        return [.. lines.OrderBy(l => l.Variant, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Language == "default" ? "" : l.Language, StringComparer.Ordinal)];

        static IEnumerable<string> Parents(Revision r) => r.ParentId is null ? r.MergedIds : r.MergedIds.Prepend(r.ParentId);
    }

    // ---------------------------------------------------------------- changing

    /// <summary>Saves edited text as a new revision based on <paramref name="basedOnId"/>.</summary>
    /// <param name="major">Whether the community number goes up by a major one.</param>
    public Revision SaveText(string basedOnId, string text, string? notes, string? author, bool major = false)
    {
        var original = GetRevision(basedOnId);
        return SaveEdit(original, TextCodec.Encode(text, GetText(original)), notes, author, major);
    }

    private Revision SaveEdit(Revision original, byte[] data, string? notes, string? author, bool major)
    {
        if (string.IsNullOrWhiteSpace(notes)) throw new DeviceRepoException("Say what you changed in the revision notes.");
        if (Identity.Sha256(data) == original.Sha256) throw new DeviceRepoException("Nothing was changed, so there is no new revision to save.");
        using var adding = Adding();
        var sha = Blobs.Save(data);
        var parsed = DeviceFileParser.Parse(original.FileName, data);
        var revision = NewRevision(original.DeviceId, original.Variant, original.Language, original.FileName, sha, data.Length, parsed) with
        {
            Id = Identity.New(), Origin = Origins.Modified, Notes = notes.Trim(), Author = author, ParentId = original.Id,
        };
        Write((db, tx) =>
        {
            revision = WithNextNumber(db, tx, revision, major);
            InsertRevision(db, tx, revision);
            TouchDevice(db, tx, original.DeviceId, author);
            KeepOwn(db, tx, original.DeviceId);
            LogAdded(db, tx, new AddedBatch(), author, Added(revision, FindDevice(db, tx, original.DeviceId)!));
        });
        return revision;
    }

    /// <summary>Ends a conflict by making one revision current. The others stay in the history.</summary>
    public Revision ResolveConflict(string keepRevisionId, string? notes, string? author)
    {
        var keep = GetRevision(keepRevisionId);
        var line = GetDevice(keep.DeviceId).Lines.First(l => l.Revisions.Any(r => r.Id == keep.Id));
        if (!line.Conflict || !line.HeadIds.Contains(keep.Id)) throw new DeviceRepoException("This file has no conflict to resolve.");
        var revision = keep with
        {
            Id = Identity.New(), ParentId = keep.Id, MergedIds = [.. line.HeadIds.Where(h => h != keep.Id)], CreatedAt = DateTimeOffset.UtcNow,
            Author = author, Notes = string.IsNullOrWhiteSpace(notes) ? $"Conflict resolved by keeping the version from {keep.Author ?? "an unknown user"}." : notes.Trim(),
            Seq = 0,
        };
        Write((db, tx) => { InsertRevision(db, tx, revision); TouchDevice(db, tx, keep.DeviceId, author); });
        return revision;
    }

    /// <summary>Makes an earlier revision current again by adding a copy of it to the history.</summary>
    public Revision Restore(string revisionId, string? author)
    {
        var old = GetRevision(revisionId);
        var line = GetDevice(old.DeviceId).Lines.First(l => l.Revisions.Any(r => r.Id == old.Id));
        if (line.CurrentId == old.Id) throw new DeviceRepoException("This is already the current revision.");
        if (line.Conflict) throw new DeviceRepoException("Resolve the conflict first.");
        // The latest edit of its own version is replaced as well, or the next edit would be in conflict with that one.
        var replaced = line.Revisions.Where(r => r.Id != line.CurrentId && r.SourceVersion == old.SourceVersion && line.EndIds.Contains(r.Id)).Select(r => r.Id);
        var revision = old with
        {
            Id = Identity.New(), ParentId = line.CurrentId, MergedIds = [.. replaced], CreatedAt = DateTimeOffset.UtcNow, Author = author, Historical = false,
            Notes = $"Restored the revision from {old.CreatedAt:yyyy-MM-dd HH:mm} UTC.", Seq = 0,
        };
        Write((db, tx) => { InsertRevision(db, tx, revision); TouchDevice(db, tx, old.DeviceId, author); });
        return revision;
    }

    /// <summary>In the app, the setting that remembers which notes an unsent change started from.</summary>
    private const string NotesBase = "notes_base:";

    /// <summary>Changes the details of a device. Null leaves a field alone and an empty string clears it.</summary>
    public Device UpdateDevice(string id, DeviceChanges changes, string? author)
    {
        Device? result = null;
        Write((db, tx) =>
        {
            var device = FindDevice(db, tx, id) ?? throw new NotFoundException("That device does not exist.");
            var written = changes.Notes?.ReplaceLineEndings("\n");
            static string? Pick(string? change, string? current) => change is null ? current : change.Trim() is { Length: > 0 } v ? v : null;
            result = device with
            {
                Vendor = Pick(changes.Vendor, device.Vendor), Model = Pick(changes.Model, device.Model), Ident = Pick(changes.Ident, device.Ident),
                Network = Pick(changes.Network, device.Network), Category = Pick(changes.Category, device.Category), Notes = Pick(written, device.Notes),
                UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = author,
            };
            if (result.Notes != device.Notes)
            {
                if (changes.NotesFrom is { } from && from != (device.Notes ?? ""))
                    throw new DeviceRepoException("Someone else changed these notes while you were writing. Copy your text, close this and open the notes again.");
                DeviceNotes.Check(result.Notes);
                if (!_isServer) Execute(db, tx, "INSERT OR IGNORE INTO meta VALUES ($k, $v)", ("$k", NotesBase + id), ("$v", DeviceNotes.Fingerprint(device.Notes)));
            }
            SaveDevice(db, tx, result);
        });
        return result!;
    }

    /// <summary>On a server, <see cref="RestoreDeleted"/> also checks who may put it back.</summary>
    public void SetDeviceDeleted(string id, bool deleted, string? author) => Write((db, tx) =>
    {
        var device = FindDevice(db, tx, id) ?? throw new NotFoundException("That device does not exist.");
        if (device.Deleted == deleted) return;
        SaveDevice(db, tx, device with { Deleted = deleted, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = author });
        Track(db, tx, RecycleKinds.Device, id, Describe(device), device.Deleted, deleted, author);
    });

    public void DeleteRevision(string id, string? author) => Write((db, tx) =>
    {
        var revision = FindRevision(db, tx, id) is { Deleted: false } found ? found : throw new NotFoundException("That revision does not exist.");
        var remaining = Convert.ToInt32(Scalar(db, tx, "SELECT COUNT(*) FROM revisions WHERE device_id = $d AND deleted = 0 AND id <> $id",
            ("$d", revision.DeviceId), ("$id", id)));
        if (remaining == 0) throw new DeviceRepoException("This is the only file of the device. Delete the device instead.");
        Execute(db, tx, $"UPDATE revisions SET deleted = 1, {Stamp(db, tx)} WHERE id = $id", ("$id", id));
        TouchDevice(db, tx, revision.DeviceId, author);
        Track(db, tx, RecycleKinds.Revision, id, revision.FileName, false, true, author);
    });

    /// <param name="mayPutBack">Whether this may bring back a picture that someone else deleted.</param>
    public Attachment AddPicture(string deviceId, string fileName, byte[] data, string? caption, string? author, bool mayPutBack = true)
    {
        if (!IsPictureData(data)) throw new DeviceRepoException($"'{fileName}' is not a picture that can be shown (BMP, PNG, JPEG, GIF, WebP or ICO).");
        return SaveFile(AttachmentKinds.Picture, deviceId, fileName, data, caption, author, mayPutBack);
    }

    public Attachment LinkPicture(string deviceId, string url, string? caption, string? author, bool mayPutBack = true) => SaveLink(AttachmentKinds.Picture, deviceId, url, caption, author, mayPutBack);

    /// <summary>Adds a manual or another file that belongs with the device. Any kind of file is accepted.</summary>
    public Attachment AddDocument(string deviceId, string fileName, byte[] data, string? title, string? author, bool mayPutBack = true)
    {
        if (data.LongLength is 0 or > ZipLimits.MaxEntryBytes) throw new DeviceRepoException($"'{fileName}' is empty or larger than 64 MB.");
        return SaveFile(AttachmentKinds.Document, deviceId, fileName, data, title, author, mayPutBack);
    }

    public Attachment LinkDocument(string deviceId, string url, string? title, string? author, bool mayPutBack = true) => SaveLink(AttachmentKinds.Document, deviceId, url, title, author, mayPutBack);

    /// <summary>The address if it is one on the web, or null.</summary>
    public static Uri? WebLink(string? url) => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;
    internal static bool IsWebLink(string? url) => WebLink(url) is not null;

    private Attachment SaveFile(string kind, string deviceId, string fileName, byte[] data, string? caption, string? author, bool mayPutBack)
    {
        using var adding = Adding();
        var sha = Blobs.Save(data);
        return SaveAttachment(new Attachment
        {
            Id = kind == AttachmentKinds.Picture ? Identity.PictureId(deviceId, sha) : Identity.DocumentId(deviceId, sha), DeviceId = deviceId, Kind = kind,
            FileName = SafeName(fileName), Sha256 = sha, Size = data.Length, Caption = Blank(caption), CreatedAt = DateTimeOffset.UtcNow, CreatedBy = author,
        }, mayPutBack);
    }

    private Attachment SaveLink(string kind, string deviceId, string url, string? caption, string? author, bool mayPutBack)
    {
        if (!IsWebLink(url)) throw new DeviceRepoException("Enter a full web address that starts with http:// or https://.");
        url = new Uri(url.Trim()).AbsoluteUri;
        return SaveAttachment(new Attachment
        {
            Id = kind == AttachmentKinds.Picture ? Identity.PictureId(deviceId, url) : Identity.DocumentId(deviceId, url), DeviceId = deviceId, Kind = kind, Url = url,
            FileName = Path.GetFileName(new Uri(url).LocalPath), Caption = Blank(caption), CreatedAt = DateTimeOffset.UtcNow, CreatedBy = author,
        }, mayPutBack);
    }

    private Attachment SaveAttachment(Attachment attachment, bool mayPutBack)
    {
        Write((db, tx) =>
        {
            if (FindDevice(db, tx, attachment.DeviceId) is null) throw new NotFoundException("That device does not exist.");
            var before = FindAttachment(db, tx, attachment.Id);
            if (before is { Deleted: true } && !MayAddAgain(db, tx, before.Id, attachment.CreatedBy, mayPutBack)) throw new DeletedException(NameOf(before));
            UpsertAttachment(db, tx, attachment);
            TouchDevice(db, tx, attachment.DeviceId, attachment.CreatedBy);
            Track(db, tx, attachment.Kind, attachment.Id, NameOf(attachment), before?.Deleted ?? false, false, attachment.CreatedBy);
        });
        return attachment;
    }

    public Attachment GetAttachment(string id)
    {
        using var db = Open();
        return Query(db, null, "SELECT * FROM pictures WHERE id = $id AND deleted = 0", ReadAttachment, ("$id", id)).FirstOrDefault()
            ?? throw new NotFoundException("That file is no longer in the library.");
    }

    public void DeleteAttachment(string id, string? author) => Write((db, tx) =>
    {
        var attachment = FindAttachment(db, tx, id) is { Deleted: false } found ? found : throw new NotFoundException("That file is no longer in the library.");
        Execute(db, tx, $"UPDATE pictures SET deleted = 1, {Stamp(db, tx)} WHERE id = $id", ("$id", id));
        TouchDevice(db, tx, attachment.DeviceId, author);
        Track(db, tx, attachment.Kind, id, NameOf(attachment), false, true, author);
    });

    public static bool IsPictureData(byte[] d) => PictureType(d) is not null;

    /// <summary>Goes by the contents, because .dib and .bmp names are used interchangeably in GSD packages.</summary>
    public static string? PictureType(byte[] d)
    {
        if (d.Length < 12) return null;
        if (d[0] == 'B' && d[1] == 'M') return "image/bmp";
        if (d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G') return "image/png";
        if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d[0] == 'G' && d[1] == 'I' && d[2] == 'F' && d[3] == '8') return "image/gif";
        if (d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P') return "image/webp";
        return d[0] == 0 && d[1] == 0 && d[2] == 1 && d[3] == 0 ? "image/x-icon" : null;
    }
}
