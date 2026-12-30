using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>Versions of projects. One is made only when someone saves it. The server decides on the numbers and on how many are kept.</summary>
public sealed partial class Repository
{
    public const int MostVersions = 1000;
    private const int NormalVersions = 10;
    private const string PublicVersionsKey = "public_versions", MostPrivateVersionsKey = "most_private_versions", OwnVersionsKey = "private_versions";

    private const string VersionTables = """
        CREATE TABLE project_versions (
            id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id), major INTEGER NOT NULL, minor INTEGER NOT NULL, comment TEXT, details TEXT NOT NULL,
            created_at TEXT NOT NULL, created_by TEXT,
            -- Only used on the server: it came back from the recycle bin, so it does not count as one too many.
            kept INTEGER NOT NULL DEFAULT 0,
            deleted INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE project_version_files (
            version_id TEXT NOT NULL REFERENCES project_versions(id) ON DELETE CASCADE, position INTEGER NOT NULL, device_id TEXT, revision_id TEXT, file_name TEXT NOT NULL,
            sha256 TEXT NOT NULL, size INTEGER NOT NULL, note TEXT, installed TEXT, PRIMARY KEY (version_id, position));
        CREATE INDEX ix_versions_project ON project_versions (project_id);
        CREATE INDEX ix_versions_seq ON project_versions (seq);
        CREATE INDEX ix_version_files_sha ON project_version_files (sha256);
        """;

    // ---------------------------------------------------------------- how many are kept

    /// <summary>On the server: how many versions of a project that is shared are kept.</summary>
    public int PublicVersions { get => ReadCount(PublicVersionsKey); set => SetSetting(PublicVersionsKey, CheckCount(value, MostVersions).ToString()); }

    /// <summary>The highest number that a user may choose for private projects. An app has it from the server.</summary>
    public int MostPrivateVersions { get => ReadCount(MostPrivateVersionsKey, _isServer ? NormalVersions : MostVersions); set => SetSetting(MostPrivateVersionsKey, CheckCount(value, MostVersions).ToString()); }

    /// <summary>How many versions of the private projects of this person are kept. In an app there is only one person, so the name does not matter.</summary>
    public int GetPrivateVersions(string? user) => Math.Min(ReadCount(OwnKey(user), _isServer ? MostPrivateVersions : NormalVersions), MostPrivateVersions);

    public void SetPrivateVersions(string? user, int value) => SetSetting(OwnKey(user), CheckCount(value, MostPrivateVersions).ToString());

    /// <summary>In an app: whether the person chose a number here that the server does not know yet.</summary>
    public bool HasUnsentSettings { get => GetSetting("own_settings_unsent") == "1"; set => SetSetting("own_settings_unsent", value ? "1" : null); }

    private string OwnKey(string? user) => _isServer ? $"{OwnVersionsKey}:{user?.ToLowerInvariant()}" : OwnVersionsKey;
    private int ReadCount(string key, int normal = NormalVersions) => int.TryParse(GetSetting(key), out var n) ? n : normal;
    private static int CheckCount(int value, int most) => value >= 1 && value <= most ? value : throw new DeviceRepoException($"Enter a number of versions from 1 to {most}.");

    // ---------------------------------------------------------------- reading

    /// <summary>The versions of a project, the latest first.</summary>
    public List<ProjectVersionSummary> GetVersions(string projectId, Viewer viewer)
    {
        using var db = Open();
        VisibleProject(db, null, projectId, viewer);
        var all = Versions(db, null, projectId);
        return [.. all.Select((v, i) => new ProjectVersionSummary(v.Id, v.Number, v.Comment, v.CreatedAt, v.CreatedBy, v.Files.Count, i + 1 < all.Count ? Differences(all[i + 1], v) : []))];
    }

    /// <summary>The project as it was in a version.</summary>
    public ProjectDetail GetVersion(string projectId, string versionId, Viewer viewer)
    {
        using var db = Open();
        var project = VisibleProject(db, null, projectId, viewer);
        var version = VisibleVersion(db, null, projectId, versionId);
        var files = version.Files.Select(f => new ProjectFile(ItemFrom(version, f), f.DeviceId is null ? null : FindDevice(db, null, f.DeviceId), f.RevisionId is null ? null : FindRevision(db, null, f.RevisionId), null, null)).Select(f => WithTrust(db, f));
        return new ProjectDetail(Apply(project, version.Details) with { UpdatedAt = version.CreatedAt, UpdatedBy = version.CreatedBy }, Sorted(files), false, false) { Version = version.Number };
    }

    private static ProjectVersion VisibleVersion(SqliteConnection db, SqliteTransaction? tx, string projectId, string versionId) =>
        FindVersion(db, tx, versionId) is { Deleted: false } v && v.ProjectId == projectId ? v : throw new NotFoundException("That version is no longer there.");

    private static ProjectVersion? FindVersion(SqliteConnection db, SqliteTransaction? tx, string id) =>
        Query(db, tx, "SELECT * FROM project_versions WHERE id = $id", ReadVersion, ("$id", id)).Select(v => WithFiles(db, tx, v)).FirstOrDefault();

    private static List<ProjectVersion> Versions(SqliteConnection db, SqliteTransaction? tx, string projectId) =>
        [.. Query(db, tx, "SELECT * FROM project_versions WHERE project_id = $id AND deleted = 0 ORDER BY major DESC, minor DESC, id", ReadVersion, ("$id", projectId)).Select(v => WithFiles(db, tx, v))];

    private static ProjectVersion? Newest(SqliteConnection db, SqliteTransaction? tx, string projectId) =>
        Query(db, tx, "SELECT * FROM project_versions WHERE project_id = $id AND deleted = 0 ORDER BY major DESC, minor DESC, id LIMIT 1", ReadVersion, ("$id", projectId)).Select(v => WithFiles(db, tx, v)).FirstOrDefault();

    /// <summary>The highest number that was ever given. Those of deleted versions are not used again.</summary>
    private static (int Major, int Minor)? HighestNumber(SqliteConnection db, SqliteTransaction? tx, string projectId) =>
        Query(db, tx, "SELECT major, minor FROM project_versions WHERE project_id = $id ORDER BY major DESC, minor DESC LIMIT 1", r => ((int, int)?)(r.GetInt32(0), r.GetInt32(1)), ("$id", projectId)).FirstOrDefault();

    private static (int Major, int Minor) NextNumber((int Major, int Minor)? highest, bool major) =>
        highest is not { } h ? (1, 0) : major ? (h.Major + 1, 0) : (h.Major, h.Minor + 1);

    // ---------------------------------------------------------------- changing

    /// <summary>Keeps the project as it is now. The number goes up by a minor one, unless this is a major update.</summary>
    public ProjectVersion SaveVersion(string projectId, bool major, string? comment, Viewer viewer)
    {
        ProjectVersion? saved = null;
        Write((db, tx) => saved = SaveVersion(db, tx, EditableProject(db, tx, projectId, viewer), major, comment, viewer));
        return saved!;
    }

    private ProjectVersion SaveVersion(SqliteConnection db, SqliteTransaction tx, Project project, bool major, string? comment, Viewer viewer)
    {
        if (comment?.Trim().Length > ProjectVersion.MostInComment) throw new DeviceRepoException($"The comment is longer than {ProjectVersion.MostInComment} characters.");
        var now = StateOf(db, tx, project);
        if (!major && Newest(db, tx, project.Id) is { } last && SameState(last, now)) throw new DeviceRepoException($"Nothing has changed since version {last.Number}.");
        var (first, second) = NextNumber(HighestNumber(db, tx, project.Id), major);
        var version = now with { Id = Identity.New(), Major = first, Minor = second, Comment = Blank(comment), CreatedAt = DateTimeOffset.UtcNow, CreatedBy = viewer.Name };
        InsertVersion(db, tx, version);
        AuditSaved(db, tx, project, version, viewer.Name);
        TrimVersions(db, tx, project);
        return version;
    }

    /// <summary>Puts the project back to a version. Its access stays as it is, and no version is made of the result until someone saves one.</summary>
    /// <param name="saveFirst">Whether to save the present state as a version before, if it is not one yet.</param>
    public void RestoreVersion(string projectId, string versionId, bool saveFirst, Viewer viewer) => Write((db, tx) =>
    {
        var project = EditableProject(db, tx, projectId, viewer);
        var version = VisibleVersion(db, tx, projectId, versionId);
        if (saveFirst && !IsSaved(db, tx, project)) SaveVersion(db, tx, project, false, $"Saved before version {version.Number} was restored", viewer);
        var wanted = version.Files.Select(f => ItemFrom(version, f) with { AddedAt = DateTimeOffset.UtcNow, AddedBy = viewer.Name }).DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        foreach (var item in Items(db, tx, projectId))
        {
            if (!wanted.Remove(item.Id, out var same)) SaveItem(db, tx, item with { Deleted = true });
            else if (item.Note != same.Note || item.Replaces is not null || (same.Installed ?? item.Installed) != item.Installed) SaveItem(db, tx, item with { Note = same.Note, Installed = same.Installed ?? item.Installed, Replaces = null });
        }
        foreach (var item in wanted.Values) SaveItem(db, tx, item);
        SaveProject(db, tx, Apply(project, version.Details) with { UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = viewer.Name });
    });

    /// <summary>On a server only administrators delete versions. An app without a server belongs to one person.</summary>
    public bool MayDeleteVersions(Viewer viewer) => viewer.IsAdmin || !_isServer && GetSetting("sync_library") is null;

    public void DeleteVersion(string projectId, string versionId, Viewer viewer)
    {
        if (!MayDeleteVersions(viewer)) throw new DeviceRepoException("Only an administrator can delete a version.");
        Write((db, tx) =>
        {
            var project = VisibleProject(db, tx, projectId, viewer);
            DropVersion(db, tx, project, VisibleVersion(db, tx, projectId, versionId), viewer.Name);
        });
    }

    private void DropVersion(SqliteConnection db, SqliteTransaction tx, Project project, ProjectVersion version, string? user)
    {
        Execute(db, tx, $"UPDATE project_versions SET deleted = 1, kept = 0, {Stamp(db, tx)} WHERE id = $id", ("$id", version.Id));
        Track(db, tx, RecycleKinds.Version, version.Id, NameOf(project, version), false, true, user);
    }

    /// <summary>What someone saves in a private project is nobody else's business.</summary>
    private void AuditSaved(SqliteConnection db, SqliteTransaction tx, Project project, ProjectVersion version, string? user)
    {
        if (_isServer && project.Access != Access.Private) Audit(db, tx, user, "saved", RecycleKinds.Version, version.Id, NameOf(project, version));
    }

    private static string NameOf(Project project, ProjectVersion version) => $"{project.Name}, version {version.Number}";

    /// <summary>Moves the oldest versions to the recycle bin if there are too many. An app leaves that to its server.</summary>
    private void TrimVersions(SqliteConnection db, SqliteTransaction tx, Project project)
    {
        if (project.Deleted || !_isServer && GetSetting("sync_library") is not null) return;
        var most = _isServer && project.Access != Access.Private ? PublicVersions : GetPrivateVersions(project.Owner);
        var tooMany = Query(db, tx, "SELECT * FROM project_versions WHERE project_id = $id AND deleted = 0 AND kept = 0 ORDER BY major DESC, minor DESC, id LIMIT -1 OFFSET $n", ReadVersion, ("$id", project.Id), ("$n", most));
        foreach (var version in tooMany) DropVersion(db, tx, project, version, null);
    }

    /// <summary>For settings that were changed since the last version was saved.</summary>
    private void TrimAllVersions(SqliteConnection db, SqliteTransaction tx)
    {
        foreach (var project in Query(db, tx, "SELECT * FROM projects WHERE deleted = 0 AND id IN (SELECT project_id FROM project_versions WHERE deleted = 0)", ReadProject)) TrimVersions(db, tx, project);
    }

    // ---------------------------------------------------------------- sync

    /// <summary>
    /// Takes a version from an app. If someone else used its number first, it gets the next one, so that versions saved offline by two
    /// people both stay. Returns why it was refused, or null.
    /// </summary>
    private string? ReceiveVersion(SqliteConnection db, SqliteTransaction tx, ProjectVersion incoming, Viewer viewer, List<ProjectVersion> restore)
    {
        var current = FindVersion(db, tx, incoming.Id);
        var project = FindProject(db, tx, current?.ProjectId ?? incoming.ProjectId);
        if (project is null || !viewer.CanEdit(project))
        {
            restore.Add(current is not null && project is not null && viewer.CanSee(project) ? current : incoming with { Deleted = true });
            return "You may not save versions of a project that is shared for viewing only.";
        }
        if (current is not null)
        {
            // What is in a version never changes, so only a deletion can be new.
            if (!incoming.Deleted || current.Deleted) { restore.Add(current); return null; }
            if (incoming.Seq == 0 || !viewer.IsAdmin) { restore.Add(current); return incoming.Seq == 0 ? null : "Only an administrator can delete a version."; }
            DropVersion(db, tx, project, current, viewer.Name);
            return null;
        }
        if (incoming.Deleted) return null;
        if (incoming.Files.FirstOrDefault(f => !Arrived(db, tx, f.Sha256, viewer)) is { } missing) return $"The contents of '{missing.FileName}' in version {incoming.Number} of '{project.Name}' did not arrive.";
        var number = (incoming.Major, incoming.Minor);
        if (HighestNumber(db, tx, project.Id) is { } highest && number.CompareTo(highest) <= 0) number = NextNumber(highest, incoming.Minor == 0);
        var version = incoming with
        {
            Major = number.Major, Minor = number.Minor, CreatedBy = viewer.Name, CreatedAt = NotInFuture(incoming.CreatedAt), Comment = Blank(incoming.Comment),
            Details = DetailsOf(Apply(new Project(), incoming.Details with { Access = null })), Files = [.. incoming.Files.Select(f => f with { FileName = SafeName(f.FileName) })],
        };
        InsertVersion(db, tx, version);
        AuditSaved(db, tx, project, version, viewer.Name);
        TrimVersions(db, tx, project);
        return null;
    }

    private static bool IsValid(ProjectVersion v) => IsValidId(v.ProjectId) && v.Major is >= 1 and < 1_000_000 && v.Minor is >= 0 and < 1_000_000 && !(v.Comment?.Length > ProjectVersion.MostInComment)
        && v.Details is { Name.Length: <= 200 } d && !string.IsNullOrWhiteSpace(d.Name) && v.Files is { Count: <= 10_000 } && v.Files.All(f => f is not null && !string.IsNullOrWhiteSpace(f.FileName) && BlobStore.IsValidName(f.Sha256) && !(f.Installed?.Length > Mark.MostInText));

    // ---------------------------------------------------------------- details

    private static ProjectChanges DetailsOf(Project p) => new()
    {
        Name = p.Name, Number = p.Number ?? "", Customer = p.Customer ?? "", Site = p.Site ?? "", Area = p.Area ?? "", Plc = p.Plc ?? "", Description = p.Description ?? "",
    };

    private static ProjectVersion StateOf(SqliteConnection db, SqliteTransaction? tx, Project project) => new()
    {
        ProjectId = project.Id, Details = DetailsOf(project),
        Files = [.. Items(db, tx, project.Id).OrderBy(i => i.FileName, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id, StringComparer.Ordinal).Select(i => new ProjectVersionFile(i.DeviceId, i.RevisionId, i.FileName, i.Sha256, i.Size, i.Note, i.Installed ?? ""))],
    };

    private static bool SameState(ProjectVersion a, ProjectVersion b) => a.Details == b.Details && a.Files.Select(Known).ToHashSet().SetEquals(b.Files.Select(Known));
    private static ProjectVersionFile Known(ProjectVersionFile f) => f with { Installed = f.Installed ?? "" };

    private static bool IsSaved(SqliteConnection db, SqliteTransaction? tx, Project project) => Newest(db, tx, project.Id) is { } last && SameState(last, StateOf(db, tx, project));

    private static ProjectItem ItemFrom(ProjectVersion version, ProjectVersionFile f)
    {
        var item = new ProjectItem
        {
            ProjectId = version.ProjectId, DeviceId = f.DeviceId, RevisionId = f.RevisionId, FileName = f.FileName, Sha256 = f.Sha256, Size = f.Size, Note = f.Note, Installed = f.Installed, AddedAt = version.CreatedAt, AddedBy = version.CreatedBy,
        };
        return item with { Id = ItemId(version.ProjectId, item) };
    }

    /// <summary>Says in words what someone changed between two versions.</summary>
    private static List<string> Differences(ProjectVersion before, ProjectVersion after)
    {
        static string Key(ProjectVersionFile f) => f.RevisionId ?? f.FileName.ToLowerInvariant() + "|" + f.Sha256;
        var (old, now) = (before.Files.DistinctBy(Key).ToDictionary(Key), after.Files.DistinctBy(Key).ToDictionary(Key));
        var added = now.Where(f => !old.ContainsKey(f.Key)).Select(f => f.Value).ToList();
        var words = new List<string>();
        foreach (var gone in old.Where(f => !now.ContainsKey(f.Key)).Select(f => f.Value))
        {
            // Another file of the same device took its place. A file made for the project goes by its name.
            var next = added.FirstOrDefault(f => gone.DeviceId is null ? f.DeviceId is null && f.FileName.Equals(gone.FileName, StringComparison.OrdinalIgnoreCase) : f.DeviceId == gone.DeviceId);
            if (next is null) { words.Add($"Removed {gone.FileName}"); continue; }
            added.Remove(next);
            words.Add(next.FileName == gone.FileName ? $"Updated {gone.FileName}" : $"Updated {gone.FileName} to {next.FileName}");
        }
        words.AddRange(added.Select(f => $"Added {f.FileName}"));
        words.AddRange(now.Where(f => old.TryGetValue(f.Key, out var same) && same.Note != f.Value.Note).Select(f => $"Changed the note of {f.Value.FileName}"));
        words.AddRange(now.Where(f => f.Value.Installed is not null && old.TryGetValue(f.Key, out var same) && (same.Installed ?? "") != f.Value.Installed).Select(f => $"Changed the installed firmware of {f.Value.FileName}"));
        if (before.Details != after.Details) words.Add("Changed the project details");
        return words;
    }

    private void InsertVersion(SqliteConnection db, SqliteTransaction tx, ProjectVersion v, string? stamp = null)
    {
        var isNew = Execute(db, tx, """
            INSERT INTO project_versions (id, project_id, major, minor, comment, details, created_at, created_by, deleted) VALUES ($id, $project, $major, $minor, $comment, $details, $at, $by, $deleted)
            ON CONFLICT (id) DO NOTHING
            """,
            ("$id", v.Id), ("$project", v.ProjectId), ("$major", v.Major), ("$minor", v.Minor), ("$comment", v.Comment), ("$details", JsonSerializer.Serialize(v.Details)), ("$at", Date(v.CreatedAt)), ("$by", v.CreatedBy), ("$deleted", v.Deleted ? 1 : 0)) > 0;
        if (isNew)
            for (var i = 0; i < v.Files.Count; i++)
                Execute(db, tx, "INSERT INTO project_version_files VALUES ($v, $n, $device, $revision, $file, $sha, $size, $note, $installed)",
                    ("$v", v.Id), ("$n", i), ("$device", v.Files[i].DeviceId), ("$revision", v.Files[i].RevisionId), ("$file", v.Files[i].FileName), ("$sha", v.Files[i].Sha256), ("$size", v.Files[i].Size), ("$note", v.Files[i].Note), ("$installed", v.Files[i].Installed));
        // The server may have given it another number, author and time.
        else Execute(db, tx, "UPDATE project_versions SET major = $major, minor = $minor, created_at = $at, created_by = $by, deleted = $deleted WHERE id = $id",
            ("$major", v.Major), ("$minor", v.Minor), ("$at", Date(v.CreatedAt)), ("$by", v.CreatedBy), ("$deleted", v.Deleted ? 1 : 0), ("$id", v.Id));
        Execute(db, tx, $"UPDATE project_versions SET {stamp ?? Stamp(db, tx)} WHERE id = $id", ("$id", v.Id));
    }

    private static ProjectVersion ReadVersion(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, ProjectId = Text(r, "project_id")!, Major = (int)Number(r, "major"), Minor = (int)Number(r, "minor"), Comment = Text(r, "comment"),
        Details = JsonSerializer.Deserialize<ProjectChanges>(Text(r, "details")!)!, CreatedAt = Date(r, "created_at"), CreatedBy = Text(r, "created_by"), Deleted = Number(r, "deleted") != 0, Seq = Number(r, "seq"),
    };

    private static ProjectVersion WithFiles(SqliteConnection db, SqliteTransaction? tx, ProjectVersion v) => v with
    {
        Files = Query(db, tx, "SELECT * FROM project_version_files WHERE version_id = $id ORDER BY position",
            r => new ProjectVersionFile(Text(r, "device_id"), Text(r, "revision_id"), Text(r, "file_name")!, Text(r, "sha256")!, Number(r, "size"), Text(r, "note"), Text(r, "installed")), ("$id", v.Id)),
    };
}
