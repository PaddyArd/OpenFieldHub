using System.Globalization;
using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>
/// What people give to a catalogue: files and suggestions, which administrators decide on, and ratings. A file that waits is no part of the
/// library. Its contents are kept, but no address gives them out except the one for administrators.
/// </summary>
public sealed partial class Repository
{
    public const long MostInSubmission = 32L << 20;
    public const int MostWaitingOfOne = 20;
    /// <summary>Of everyone together, so that strangers with many accounts cannot fill the disk.</summary>
    private const int MostWaitingOfAll = 500;
    private const long MostWaitingBytes = 5L << 30;
    private const int MostInUrl = 2000;
    private static readonly TimeSpan KeepDecided = TimeSpan.FromDays(365);
    private readonly Lock _deciding = new();

    private static void CreateSubmissionTables(SqliteConnection db) => Execute(db, null, """
        CREATE TABLE IF NOT EXISTS submissions (id TEXT PRIMARY KEY, user TEXT NOT NULL COLLATE NOCASE, at TEXT NOT NULL, file_name TEXT, sha256 TEXT, size INTEGER NOT NULL DEFAULT 0,
            format TEXT, vendor TEXT, model TEXT, ident TEXT, vendor_revision TEXT, warning TEXT, signature TEXT, signature_text TEXT, source TEXT, note TEXT, url TEXT,
            state TEXT NOT NULL DEFAULT 'waiting', decided_by TEXT, decided_at TEXT, answer TEXT, device_id TEXT);
        CREATE INDEX IF NOT EXISTS ix_submissions_state ON submissions (state, user);
        CREATE TABLE IF NOT EXISTS ratings (device_id TEXT NOT NULL, sha256 TEXT NOT NULL, user TEXT NOT NULL COLLATE NOCASE, stars INTEGER NOT NULL, at TEXT NOT NULL, PRIMARY KEY (device_id, sha256, user));
        """);

    // ---------------------------------------------------------------- sending

    /// <summary>Checks and keeps what someone sent. Reading a hostile package can take long, so the caller lets only one do so at a time.</summary>
    public Submission Submit(NewSubmission sent, string user)
    {
        var made = new Submission { Id = Identity.New(), User = user, At = DateTimeOffset.UtcNow, Note = CheckNote(sent.Note), Url = CheckUrl(sent.Url) };
        if (sent.FileName is null || sent.Data is null)
        {
            if (made.Note is null) throw new DeviceRepoException("Say which device or file is missing.");
        }
        else made = Examine(made, sent.FileName, sent.Data, sent.Source);
        CheckRoom(made);
        using var adding = Adding();
        if (sent.Data is { } data && made.Sha256 is not null) Blobs.Save(data);
        Write((db, tx) =>
        {
            CheckRoom(db, tx, made);
            Execute(db, tx, """
                INSERT INTO submissions (id, user, at, file_name, sha256, size, format, vendor, model, ident, vendor_revision, warning, signature, signature_text, source, note, url, device_id)
                VALUES ($id, $u, $at, $f, $s, $n, $fo, $v, $m, $i, $vr, $w, $si, $st, $so, $no, $url, $d)
                """, ("$id", made.Id), ("$u", user), ("$at", Date(made.At)), ("$f", made.FileName), ("$s", made.Sha256), ("$n", made.Size), ("$fo", made.Format), ("$v", made.Vendor), ("$m", made.Model), ("$i", made.Ident),
                ("$vr", made.VendorRevision), ("$w", made.Warning), ("$si", made.Signature), ("$st", made.SignatureText), ("$so", made.Source), ("$no", made.Note), ("$url", made.Url), ("$d", made.DeviceId));
        });
        return made;
    }

    private Submission Examine(Submission made, string fileName, byte[] data, string? source)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/')).Trim();
        if (name.Length is 0 or > MostInName) throw new DeviceRepoException($"The file name has to have 1 to {MostInName} characters.");
        // Such characters can make a name look like another one.
        if (name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)) throw new DeviceRepoException("The file name has characters that cannot be seen. Rename the file.");
        if (data.LongLength == 0) throw new DeviceRepoException("The file is empty.");
        if (data.LongLength > MostInSubmission) throw new DeviceRepoException($"The file is larger than {MostInSubmission >> 20} MB.");
        if (Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase)) throw new DeviceRepoException("Unpack the zip and send the device files in it one by one.");
        if (!TrustStates.CanBeSet(source) || source == TrustStates.Verified) throw new DeviceRepoException("Choose where the file comes from.");
        if (!DeviceFileParser.IsKnownDeviceFile(name)) throw new DeviceRepoException("This is not a device file. For a manual or a picture, send a suggestion with a link to it.");
        var parsed = DeviceFileParser.Parse(name, data);
        if (parsed.Format is FormatCodes.Other or FormatCodes.LinkTemplate) throw new DeviceRepoException("This is not a device file of a kind that the catalogue knows.");
        var sha = Identity.Sha256(data);
        using (var db = Open())
        {
            if (Scalar(db, null, "SELECT 1 FROM revisions r JOIN devices d ON d.id = r.device_id WHERE r.sha256 = $s AND r.deleted = 0 AND d.deleted = 0 LIMIT 1", ("$s", sha)) is not null)
                throw new DeviceRepoException($"The library already has this exact file. Search for {parsed.Model ?? name} to find it.");
        }
        SignatureResult? signed = null;
        HashSet<string> trusted = [];
        if (PackageSignature.MayHave(name)) { trusted = GetSigners().Select(s => s.Fingerprint).ToHashSet(); signed = PackageSignature.Check(data, trusted.Contains); }
        return made with
        {
            FileName = name, Sha256 = sha, Size = data.LongLength, Format = parsed.Format, Vendor = Short(parsed.Vendor), Model = Short(parsed.Model), Ident = Short(parsed.Ident), VendorRevision = Short(parsed.VendorRevision),
            Warning = Short(parsed.Warning, MostInReason), Signature = signed is null ? null : Found(signed, trusted), SignatureText = Short(signed?.Text, MostInReason), Source = source, DeviceId = Identity.DeviceId(parsed, name),
        };
    }

    private static string? Short(string? text, int most = 200) => text?.Length > most ? text[..most] : text;

    private static string? CheckNote(string? text) => text?.Trim().Length > MostInReason ? throw new DeviceRepoException($"The text is longer than {MostInReason} characters.") : Blank(text);

    private static string? CheckUrl(string? url)
    {
        if (Blank(url) is not { } text) return null;
        // Administrators open it, so nothing but an ordinary page, and no name in it that hides where it leads.
        if (text.Length > MostInUrl || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0) throw new DeviceRepoException("The link has to start with https:// or http:// and lead to a page.");
        return uri.AbsoluteUri;
    }

    private void CheckRoom(Submission made) { using var db = Open(); CheckRoom(db, null, made); }

    private static void CheckRoom(SqliteConnection db, SqliteTransaction? tx, Submission made)
    {
        var (mine, all, bytes) = Query(db, tx, "SELECT COUNT(*) FILTER (WHERE user = $u) AS mine, COUNT(*) AS everyone, COALESCE(SUM(size), 0) AS bytes FROM submissions WHERE state = 'waiting'",
            r => (Number(r, "mine"), Number(r, "everyone"), Number(r, "bytes")), ("$u", made.User)).Single();
        if (mine >= MostWaitingOfOne) throw new DeviceRepoException($"{MostWaitingOfOne} of your submissions are waiting. Wait until an administrator has decided on some of them.");
        if (all >= MostWaitingOfAll || bytes + made.Size > MostWaitingBytes) throw new DeviceRepoException("Too much is waiting for the administrators at the moment. Try again in some days.");
        // Only one's own, because what others have sent is not to be known.
        if (made.Sha256 is not null && Scalar(db, tx, "SELECT 1 FROM submissions WHERE state = 'waiting' AND user = $u AND sha256 = $s", ("$u", made.User), ("$s", made.Sha256)) is not null) throw new DeviceRepoException("You have already sent this file. It is waiting for an administrator.");
    }

    // ---------------------------------------------------------------- reading

    /// <summary>For an administrator everything that waits and the latest decisions, and for everyone else their own.</summary>
    public List<Submission> GetSubmissions(Viewer viewer)
    {
        using var db = Open();
        // The link is only given for a device that everyone can open.
        return Query(db, null, """
            SELECT s.*, (SELECT id FROM devices WHERE id = s.device_id AND deleted = 0) AS shown_device FROM submissions s
            WHERE $all OR s.user = $u ORDER BY s.state <> 'waiting', CASE WHEN s.state = 'waiting' THEN s.at END, s.decided_at DESC, s.id LIMIT $n
            """, r => ReadSubmission(r) with { DeviceId = Text(r, "shown_device"), DecidedBy = viewer.IsAdmin ? Text(r, "decided_by") : null }, ("$all", viewer.IsAdmin), ("$u", viewer.Name), ("$n", MostWaitingOfAll + 100));
    }

    public int CountWaitingSubmissions()
    {
        using var db = Open();
        return Convert.ToInt32(Scalar(db, null, "SELECT COUNT(*) FROM submissions WHERE state = 'waiting'"));
    }

    /// <summary>A file that waits, for an administrator who wants to look at it first.</summary>
    public (string Name, string Sha256) GetSubmittedFile(string id, Viewer viewer)
    {
        if (!viewer.IsAdmin) throw new NotFoundException(NoSubmission);
        using var db = Open();
        return FindSubmission(db, null, id) is { State: SubmissionStates.Waiting, FileName: { } name, Sha256: { } sha } ? (name, sha) : throw new NotFoundException(NoSubmission);
    }

    private const string NoSubmission = "That submission does not exist, or was already decided.";
    private static Submission? FindSubmission(SqliteConnection db, SqliteTransaction? tx, string id) => Query(db, tx, "SELECT * FROM submissions WHERE id = $id", ReadSubmission, ("$id", id)).FirstOrDefault();

    // ---------------------------------------------------------------- deciding

    /// <summary>
    /// Takes the file into the library, or marks a suggestion as done. The file keeps the source that the person chose. That it was approved
    /// says nothing about whether it is right for a machine, so nothing becomes Internal Verified here.
    /// </summary>
    /// <returns>What became of the file, or null for a suggestion.</returns>
    public ImportResult? Approve(string id, string? answer, Viewer viewer)
    {
        answer = CheckDecision(answer, viewer);
        lock (_deciding)
        {
            var sent = Undecided(id);
            ImportResult? result = null;
            if (sent.Sha256 is not null)
            {
                result = Import([new InputFile(sent.FileName!, Blobs.Read(sent.Sha256))], new ImportOptions { Author = sent.User, MayPutBack = true }).Single();
                if (result.RevisionId is null) throw new DeviceRepoException(result.Message ?? "The file could not be added.");
                // What an administrator has said about this exact file before counts more.
                if (sent.Source != TrustStates.Unverified && result.Status != ImportStatus.Duplicate && GetDevice(result.DeviceId!).Trust.GetValueOrDefault(result.RevisionId) is { State: not (TrustStates.Verified or TrustStates.Broken), SetBy: null })
                    SetTrust([result.RevisionId], sent.Source, null, sent.User, mayVerify: false);
            }
            Decide(sent, SubmissionStates.Approved, answer, viewer, result?.DeviceId);
            return result;
        }
    }

    /// <summary>A declined file is deleted at once and does not go to the recycle bin.</summary>
    public void Decline(string id, string? answer, Viewer viewer)
    {
        answer = CheckDecision(answer, viewer);
        lock (_deciding)
        {
            var sent = Undecided(id);
            Decide(sent, SubmissionStates.Declined, answer, viewer, null);
            Discard(sent.Sha256);
        }
    }

    private static string? CheckDecision(string? answer, Viewer viewer) => viewer.IsAdmin ? CheckNote(answer) : throw new DeviceRepoException("Only an administrator can decide this.");

    private Submission Undecided(string id) { using var db = Open(); return FindSubmission(db, null, id) is { State: SubmissionStates.Waiting } sent ? sent : throw new NotFoundException(NoSubmission); }

    private void Decide(Submission sent, string state, string? answer, Viewer viewer, string? deviceId) => Write((db, tx) =>
    {
        Execute(db, tx, "UPDATE submissions SET state = $s, decided_by = $u, decided_at = $at, answer = $a, device_id = COALESCE($d, device_id) WHERE id = $id",
            ("$s", state), ("$u", viewer.Name), ("$at", Date(DateTimeOffset.UtcNow)), ("$a", answer), ("$d", deviceId), ("$id", sent.Id));
        Audit(db, tx, viewer.Name, state, null, null, $"{sent.FileName ?? "Suggestion"}, sent by {sent.User}");
    });

    /// <summary>Takes back something that still waits, or removes the answer to it from one's own list.</summary>
    public void RemoveSubmission(string id, Viewer viewer)
    {
        lock (_deciding)
        {
            string? sha = null;
            Write((db, tx) =>
            {
                if (FindSubmission(db, tx, id) is not { } sent || !sent.User.Equals(viewer.Name, StringComparison.OrdinalIgnoreCase)) throw new NotFoundException(NoSubmission);
                Execute(db, tx, "DELETE FROM submissions WHERE id = $id", ("$id", id));
                sha = sent.Sha256;
            });
            Discard(sha);
        }
    }

    /// <summary>Deletes the contents of something that will not be taken, unless they are here for another reason. Otherwise sending and taking back would fill the disk.</summary>
    private void Discard(string? sha)
    {
        if (sha is null) return;
        _contents.EnterWriteLock();
        try
        {
            using var db = Open();
            if (Scalar(db, null, $"SELECT 1 FROM ({RecordedContents} UNION SELECT sha256 FROM uploads UNION SELECT sha256 FROM submissions WHERE state = 'waiting') WHERE sha256 = $s", ("$s", sha)) is null) Blobs.Delete(sha);
        }
        finally { _contents.ExitWriteLock(); }
    }

    // ---------------------------------------------------------------- ratings

    /// <summary>What one person thinks of one exact file, from 1 to 5, or null to take it back. It has nothing to do with where the file comes from.</summary>
    public void Rate(string revisionId, int? stars, string user) => Write((db, tx) =>
    {
        if (stars is < 1 or > 5) throw new DeviceRepoException("A rating is from 1 to 5.");
        if (FindRevision(db, tx, revisionId) is not { Deleted: false } r || FindDevice(db, tx, r.DeviceId) is not { Deleted: false } d || d.Format == FormatCodes.LinkTemplate) throw new NotFoundException("That revision does not exist.");
        if (stars is null) Execute(db, tx, "DELETE FROM ratings WHERE device_id = $d AND sha256 = $s AND user = $u", ("$d", r.DeviceId), ("$s", r.Sha256), ("$u", user));
        else Execute(db, tx, "INSERT INTO ratings VALUES ($d, $s, $u, $n, $at) ON CONFLICT DO UPDATE SET stars = $n, at = $at", ("$d", r.DeviceId), ("$s", r.Sha256), ("$u", user), ("$n", stars), ("$at", Date(DateTimeOffset.UtcNow)));
    });

    /// <summary>The ratings of the files of a device, by the ID of the revision. Files without one are left out.</summary>
    public Dictionary<string, FileRating> GetRatings(DeviceDetail detail, string? user)
    {
        using var db = Open();
        var found = Query(db, null, "SELECT sha256, AVG(stars) AS average, COUNT(*) AS count, MAX(CASE WHEN user = $u THEN stars END) AS mine FROM ratings WHERE device_id = $d GROUP BY sha256",
            r => (Sha: Text(r, "sha256")!, Rating: new FileRating(Math.Round(r.GetDouble(r.GetOrdinal("average")), 1), (int)Number(r, "count"), r.IsDBNull(r.GetOrdinal("mine")) ? null : (int)Number(r, "mine"))),
            ("$d", detail.Device.Id), ("$u", user)).ToDictionary(x => x.Sha, x => x.Rating);
        return detail.Lines.SelectMany(l => l.Revisions).Where(r => found.ContainsKey(r.Sha256)).ToDictionary(r => r.Id, r => found[r.Sha256]);
    }

    /// <summary>For a user who was removed, and before someone else gets the name.</summary>
    public void ForgetSubmitter(string user)
    {
        lock (_deciding)
        {
            List<string> sent = [];
            Write((db, tx) =>
            {
                sent = Query(db, tx, "SELECT DISTINCT sha256 FROM submissions WHERE user = $u AND sha256 IS NOT NULL", r => r.GetString(0), ("$u", user));
                Execute(db, tx, "DELETE FROM submissions WHERE user = $u", ("$u", user));
                Execute(db, tx, "DELETE FROM ratings WHERE user = $u", ("$u", user));
            });
            sent.ForEach(Discard);
        }
    }

    private static Submission ReadSubmission(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, User = Text(r, "user")!, At = Date(r, "at"), FileName = Text(r, "file_name"), Sha256 = Text(r, "sha256"), Size = Number(r, "size"), Format = Text(r, "format"), Vendor = Text(r, "vendor"),
        Model = Text(r, "model"), Ident = Text(r, "ident"), VendorRevision = Text(r, "vendor_revision"), Warning = Text(r, "warning"), Signature = Text(r, "signature"), SignatureText = Text(r, "signature_text"),
        Source = Text(r, "source"), Note = Text(r, "note"), Url = Text(r, "url"), State = Text(r, "state")!, DecidedBy = Text(r, "decided_by"), DecidedAt = Text(r, "decided_at") is null ? null : Date(r, "decided_at"),
        Answer = Text(r, "answer"), DeviceId = Text(r, "device_id"),
    };
}
