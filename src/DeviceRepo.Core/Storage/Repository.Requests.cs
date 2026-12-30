using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>On the server: requests to delete a shared project, which administrators decide on.</summary>
public sealed partial class Repository
{
    private const int MostInReason = 1000;
    private const string Requests = "SELECT q.*, p.name AS project, p.owner FROM deletion_requests q JOIN projects p ON p.id = q.project_id";

    private static void CreateRequestTable(SqliteConnection db) => Execute(db, null, """
        CREATE TABLE IF NOT EXISTS deletion_requests (id TEXT PRIMARY KEY, project_id TEXT NOT NULL, user TEXT NOT NULL COLLATE NOCASE, reason TEXT, at TEXT NOT NULL,
            state TEXT NOT NULL DEFAULT 'open', decided_by TEXT, decided_at TEXT, answer TEXT, seen INTEGER NOT NULL DEFAULT 0);
        """);

    /// <summary>
    /// Projects that were shared at some time. Making one private again must not be a way round the administrators. An app learns it
    /// from its server. The table came later without a new schema number, because older programs do not mind it.
    /// </summary>
    private void CreateSharedTable()
    {
        using var db = Open();
        Execute(db, null, "CREATE TABLE IF NOT EXISTS shared_once (id TEXT PRIMARY KEY)");
        if (_isServer) Execute(db, null, "INSERT OR IGNORE INTO shared_once SELECT id FROM projects WHERE access <> 'private'");
    }

    private bool WasShared(SqliteConnection db, SqliteTransaction? tx, Project p) =>
        // A project that never reached a server is known to nobody else, whatever was chosen for it.
        p.Access != Access.Private && (_isServer || p.Seq > 0) || Scalar(db, tx, "SELECT 1 FROM shared_once WHERE id = $id", ("$id", p.Id)) is not null;

    /// <summary>People delete their own projects as long as nobody else could use them. The rest is for administrators.</summary>
    private bool MayDelete(SqliteConnection db, SqliteTransaction? tx, Project p, Viewer viewer) => viewer.IsAdmin || viewer.Owns(p) && !WasShared(db, tx, p);

    private static string OnlyAdministrators(Project p) => $"'{p.Name}' {(p.Access == Access.Private ? "was" : "is")} shared with others, so only an administrator can delete it. Open the project and choose Ask to delete.";

    public DeletionRequest RequestDeletion(string projectId, string? reason, Viewer viewer)
    {
        DeletionRequest? made = null;
        Write((db, tx) =>
        {
            var project = VisibleProject(db, tx, projectId, viewer);
            if (MayDelete(db, tx, project, viewer)) throw new DeviceRepoException("You can delete this project yourself.");
            if (OpenRequest(db, tx, projectId) is { } open) throw new DeviceRepoException($"{open.User} has already asked for this project to be deleted.");
            if (reason?.Trim().Length > MostInReason) throw new DeviceRepoException($"The reason is longer than {MostInReason} characters.");
            var id = Identity.New();
            Execute(db, tx, "INSERT INTO deletion_requests (id, project_id, user, reason, at) VALUES ($id, $p, $u, $r, $at)", ("$id", id), ("$p", projectId), ("$u", viewer.Name), ("$r", Blank(reason)), ("$at", Date(DateTimeOffset.UtcNow)));
            Audit(db, tx, viewer.Name, "asked to delete", RecycleKinds.Project, projectId, project.Name);
            made = OpenRequest(db, tx, projectId);
        });
        return made!;
    }

    /// <summary>For an administrator every request that is open, and for everyone their own until they have seen the answer.</summary>
    public List<DeletionRequest> GetDeletionRequests(Viewer viewer)
    {
        using var db = Open();
        return Query(db, null, $"{Requests} WHERE q.state = 'open' AND $all OR q.user = $u AND q.seen = 0 ORDER BY q.at, q.id", ReadRequest, ("$all", viewer.IsAdmin), ("$u", viewer.Name));
    }

    public int CountOpenRequests()
    {
        using var db = Open();
        return Convert.ToInt32(Scalar(db, null, "SELECT COUNT(*) FROM deletion_requests WHERE state = 'open'"));
    }

    /// <summary>Deletes the project, or refuses to. Either way the person who asked is told.</summary>
    public void DecideDeletion(string requestId, bool delete, string? answer, Viewer viewer)
    {
        if (!viewer.IsAdmin) throw new DeviceRepoException("Only an administrator can decide this.");
        if (answer?.Trim().Length > MostInReason) throw new DeviceRepoException($"The answer is longer than {MostInReason} characters.");
        Write((db, tx) =>
        {
            var request = Query(db, tx, $"{Requests} WHERE q.id = $id", ReadRequest, ("$id", requestId)).FirstOrDefault();
            if (request is not { State: RequestStates.Open }) throw new NotFoundException("This request has already been decided.");
            // Deleting closes the request, as it does when the project is deleted in another way.
            if (delete) DeleteProject(db, tx, FindProject(db, tx, request.ProjectId)!, viewer);
            else
            {
                CloseRequests(db, tx, request.ProjectId, RequestStates.Refused, viewer.Name);
                Audit(db, tx, viewer.Name, "refused to delete", RecycleKinds.Project, request.ProjectId, request.Project);
            }
            Execute(db, tx, "UPDATE deletion_requests SET answer = $a WHERE id = $id", ("$a", Blank(answer)), ("$id", requestId));
        });
    }

    /// <summary>The person who asked has read the answer, or takes back the request.</summary>
    public void DismissRequest(string requestId, Viewer viewer) => Write((db, tx) =>
    {
        var request = Query(db, tx, $"{Requests} WHERE q.id = $id AND q.user = $u", ReadRequest, ("$id", requestId), ("$u", viewer.Name)).FirstOrDefault() ?? throw new NotFoundException("That request does not exist.");
        if (request.State != RequestStates.Open) { Execute(db, tx, "UPDATE deletion_requests SET seen = 1 WHERE id = $id", ("$id", requestId)); return; }
        Execute(db, tx, "DELETE FROM deletion_requests WHERE id = $id", ("$id", requestId));
        Audit(db, tx, viewer.Name, "no longer asks to delete", RecycleKinds.Project, request.ProjectId, request.Project);
    });

    private static DeletionRequest? OpenRequest(SqliteConnection db, SqliteTransaction? tx, string projectId) =>
        Query(db, tx, $"{Requests} WHERE q.project_id = $id AND q.state = 'open'", ReadRequest, ("$id", projectId)).FirstOrDefault();

    private static void CloseRequests(SqliteConnection db, SqliteTransaction tx, string projectId, string state, string? user) =>
        Execute(db, tx, "UPDATE deletion_requests SET state = $s, decided_by = $u, decided_at = $at WHERE project_id = $id AND state = 'open'", ("$s", state), ("$u", user), ("$at", Date(DateTimeOffset.UtcNow)), ("$id", projectId));

    private static DeletionRequest ReadRequest(SqliteDataReader r) => new(Text(r, "id")!, Text(r, "project_id")!, Text(r, "project")!, Text(r, "owner"), Text(r, "user")!, Text(r, "reason"), Date(r, "at"), Text(r, "state")!,
        Text(r, "decided_by"), Text(r, "decided_at") is null ? null : Date(r, "decided_at"), Text(r, "answer"));
}
