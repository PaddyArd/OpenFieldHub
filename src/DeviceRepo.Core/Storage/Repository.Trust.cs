using System.Text.Json;
using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>
/// Where files come from and what they fit. Both are kept as marks beside the revisions, which never change. The server decides who may
/// set what, checks signatures itself, and never takes the result of such a check from an app.
/// </summary>
public sealed partial class Repository
{
    private const string MarkTable = """
        CREATE TABLE marks (
            id TEXT PRIMARY KEY, device_id TEXT NOT NULL, sha256 TEXT NOT NULL, kind TEXT NOT NULL, value TEXT NOT NULL, note TEXT, signer TEXT, set_by TEXT, set_at TEXT NOT NULL,
            seq INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX ix_marks_device ON marks (device_id);
        CREATE INDEX ix_marks_seq ON marks (seq);
        """;

    private const string OnlyAdministratorsVerify = "Only an administrator can set or change Internal Verified.";

    // ---------------------------------------------------------------- reading

    private static List<Mark> MarksOf(SqliteConnection db, SqliteTransaction? tx, string deviceId) => Query(db, tx, "SELECT * FROM marks WHERE device_id = $d", ReadMark, ("$d", deviceId));

    private static FileTrust TrustOf(string format, Revision revision, IEnumerable<Mark> marks)
    {
        var mine = marks.Where(m => m.Sha256 == revision.Sha256).ToDictionary(m => m.Kind);
        var (said, signature) = (mine.GetValueOrDefault(MarkKinds.Trust), mine.GetValueOrDefault(MarkKinds.Signature));
        var edited = revision.Origin == Origins.Modified;
        var state = signature?.Value == SignatureMarks.Broken ? TrustStates.Broken
            : said?.Value == TrustStates.Verified ? TrustStates.Verified
            : signature?.Value == SignatureMarks.Trusted ? TrustStates.Signed
            : said?.Value == TrustStates.Draft || edited ? TrustStates.Draft
            : said?.Value == TrustStates.Vendor ? TrustStates.Vendor : TrustStates.Unverified;
        // The name of a person belongs beside a state only if it is the one that they chose.
        var by = said is not null && said.Value == state ? said : null;
        return new FileTrust(state, by?.SetBy, by?.SetAt, by?.Note, signature?.Value, signature?.Note, signature?.Signer,
            Fits(MarkKinds.Bus, StatedCompatibility.Bus(format, revision)), Fits(MarkKinds.Firmware, StatedCompatibility.Firmware(format, revision)));

        Compatibility Fits(string kind, string? stated) => mine.GetValueOrDefault(kind) is { Value.Length: > 0 } typed ? new(stated, typed.Value, typed.SetBy) : new(stated, null, null);
    }

    /// <summary>The states of the current files, the least trusted first. A valid signature is listed too if a file was verified on top of it.</summary>
    private static string TrustColumn(string format, List<Revision> current, List<Mark> marks)
    {
        var all = current.Select(r => TrustOf(format, r, marks)).ToList();
        var states = all.Select(t => t.State).Distinct().OrderBy(TrustStates.Rank).ToList();
        if (all.Any(t => t.Signature == SignatureMarks.Trusted) && !states.Contains(TrustStates.Signed)) states.Add(TrustStates.Signed);
        return string.Join('|', states);
    }

    // ---------------------------------------------------------------- setting

    /// <summary>Says where these exact files come from.</summary>
    /// <param name="mayVerify">Whether this person is an administrator. In an app the server has the last word, at the next sync.</param>
    public int SetTrust(IEnumerable<string> revisionIds, string? state, string? note, string? author, bool mayVerify)
    {
        if (!TrustStates.CanBeSet(state)) throw new DeviceRepoException("Choose where the file comes from.");
        note = CheckText(note);
        var count = 0;
        Write((db, tx) =>
        {
            var devices = new HashSet<string>();
            foreach (var id in revisionIds.Distinct())
            {
                var revision = FindRevision(db, tx, id) is { Deleted: false } r ? r : throw new NotFoundException("That revision does not exist.");
                var before = FindMark(db, tx, MarkId(MarkKinds.Trust, revision.DeviceId, revision.Sha256));
                if (!mayVerify && (state == TrustStates.Verified || before?.Value == TrustStates.Verified)) throw new DeviceRepoException(OnlyAdministratorsVerify);
                if (state == TrustStates.Vendor && revision.Origin == Origins.Modified) throw new DeviceRepoException($"'{revision.FileName}' was changed here, so it is not the vendor's file any more.");
                if (state == TrustStates.Verified && FindMark(db, tx, MarkId(MarkKinds.Signature, revision.DeviceId, revision.Sha256))?.Value == SignatureMarks.Broken)
                    throw new DeviceRepoException($"The signature of '{revision.FileName}' is broken, so the file was changed after the vendor signed it. Get it from the vendor again.");
                if ((before?.Value ?? TrustStates.Unverified) == state && before?.Note == note) continue;
                SaveMark(db, tx, NewMark(MarkKinds.Trust, revision, state!, author) with { Note = note });
                AuditMark(db, tx, MarkKinds.Trust, state!, revision, author);
                devices.Add(revision.DeviceId);
                count++;
            }
            foreach (var device in devices) Refresh(db, tx, device);
        });
        return count;
    }

    /// <summary>The same for the current files of these devices.</summary>
    public int SetDeviceTrust(IEnumerable<string> deviceIds, string? state, string? note, string? author, bool mayVerify) =>
        SetTrust(deviceIds.Distinct().Select(GetDevice).SelectMany(d => d.Lines.Select(l => l.CurrentId)).ToList(), state, note, author, mayVerify);

    /// <summary>Adds what a file fits, for what it does not say itself. What the file says stays beside it.</summary>
    public void SetCompatibility(string revisionId, CompatibilityChanges changes, string? author)
    {
        var values = new[] { (Kind: MarkKinds.Bus, Value: changes.Bus), (Kind: MarkKinds.Firmware, Value: changes.Firmware) }.Where(v => v.Value is not null).Select(v => (v.Kind, Value: CheckText(v.Value) ?? "")).ToList();
        Write((db, tx) =>
        {
            var revision = FindRevision(db, tx, revisionId) is { Deleted: false } r ? r : throw new NotFoundException("That revision does not exist.");
            foreach (var (kind, value) in values)
            {
                if ((FindMark(db, tx, MarkId(kind, revision.DeviceId, revision.Sha256))?.Value ?? "") == value) continue;
                SaveMark(db, tx, NewMark(kind, revision, value, author));
                AuditMark(db, tx, kind, value, revision, author);
            }
        });
    }

    private static string? CheckText(string? text)
    {
        text = Blank(text?.ReplaceLineEndings(" "));
        return text?.Length > Mark.MostInText ? throw new DeviceRepoException($"The text is longer than {Mark.MostInText} characters.") : text;
    }

    private static Mark NewMark(string kind, Revision r, string value, string? author) =>
        new() { Id = MarkId(kind, r.DeviceId, r.Sha256), DeviceId = r.DeviceId, Sha256 = r.Sha256, Kind = kind, Value = value, SetBy = author, SetAt = DateTimeOffset.UtcNow };

    private static string MarkId(string kind, string deviceId, string sha256) => Identity.Hash($"mark|{kind}|{deviceId}|{sha256}");

    private void AuditMark(SqliteConnection db, SqliteTransaction tx, string kind, string value, Revision r, string? user)
    {
        if (!_isServer) return;
        var what = kind switch { MarkKinds.Trust => TrustStates.Label(value), MarkKinds.Bus => "bus revision " + (value.Length > 0 ? value : "cleared"), _ => "firmware " + (value.Length > 0 ? value : "cleared") };
        Audit(db, tx, user, "marked", RecycleKinds.Revision, r.Id, $"{r.FileName} ({Describe(FindDevice(db, tx, r.DeviceId)!)}): {what}");
    }

    // ---------------------------------------------------------------- signatures

    /// <summary>Checks the signature of a new file and keeps the result. An app keeps it for itself, and takes the server's once that has the file.</summary>
    private void CheckSignature(SqliteConnection db, SqliteTransaction tx, Revision r, byte[]? data = null)
    {
        if (!PackageSignature.MayHave(r.FileName) || FindMark(db, tx, MarkId(MarkKinds.Signature, r.DeviceId, r.Sha256)) is not null || data is null && !Blobs.Exists(r.Sha256)) return;
        var trusted = Signers(db, tx).Select(s => s.Fingerprint).ToHashSet();
        var result = PackageSignature.Check(data ?? Blobs.Read(r.Sha256), trusted.Contains);
        var value = Found(result, trusted);
        var issuer = result.Issuer is null ? "" : $" Certificate issued by {result.Issuer}, valid until {result.ValidUntil:yyyy-MM-dd}.";
        SaveMark(db, tx, NewMark(MarkKinds.Signature, r, value, null) with { Note = result.Text + issuer, Signer = result.Signer }, _isServer ? null : "dirty = 0");
    }

    private static string Found(SignatureResult result, HashSet<string> trusted) => result.Finding switch
    {
        SignatureFinding.None => SignatureMarks.None, SignatureFinding.Broken => SignatureMarks.Broken, SignatureFinding.Partial => SignatureMarks.Partial,
        _ => trusted.Contains(result.Signer!) ? SignatureMarks.Trusted : SignatureMarks.Unknown,
    };

    /// <summary>For files that were there before signatures were checked.</summary>
    private void CheckOldSignatures()
    {
        List<Revision> files;
        using (var db = Open()) files = Query(db, null, "SELECT * FROM revisions WHERE deleted = 0", ReadRevision).Where(r => PackageSignature.MayHave(r.FileName)).ToList();
        // Each by itself, so that large packages are not all in memory and nothing waits long.
        foreach (var file in files) Write((db, tx) => { CheckSignature(db, tx, file); Refresh(db, tx, file.DeviceId); });
    }

    private const string SignersKey = "trusted_signers";
    private static List<TrustedSigner> Signers(SqliteConnection db, SqliteTransaction? tx) =>
        Scalar(db, tx, "SELECT value FROM meta WHERE key = $k", ("$k", SignersKey)) is string json ? JsonSerializer.Deserialize<List<TrustedSigner>>(json)! : [];

    public List<TrustedSigner> GetSigners() { using var db = Open(); return Signers(db, null); }

    /// <summary>
    /// Accepts a certificate as one of a vendor. All files that it signed, now and later, are Vendor Signed. This is a decision about one
    /// certificate and not about its issuer, because an issuer gives certificates to many companies.
    /// </summary>
    public void TrustSigner(string fingerprint, string? user) => ChangeSigners(fingerprint, user, (signers, name) =>
        signers.Any(s => s.Fingerprint == fingerprint) ? signers : [.. signers, new TrustedSigner(fingerprint, name, user, DateTimeOffset.UtcNow)], "trusted a signer");

    public void DistrustSigner(string fingerprint, string? user) => ChangeSigners(fingerprint, user, (signers, _) => [.. signers.Where(s => s.Fingerprint != fingerprint)], "stopped trusting a signer");

    private void ChangeSigners(string fingerprint, string? user, Func<List<TrustedSigner>, string, List<TrustedSigner>> change, string action) => Write((db, tx) =>
    {
        var before = Signers(db, tx);
        var marks = Query(db, tx, "SELECT * FROM marks WHERE kind = 'signature' AND signer = $s", ReadMark, ("$s", fingerprint));
        var name = before.FirstOrDefault(s => s.Fingerprint == fingerprint)?.Name ?? marks.Select(m => NameOfSigner(m.Note)).FirstOrDefault() ?? throw new NotFoundException("No file in the library was signed with that certificate.");
        var after = change(before, name);
        if (after.Count == before.Count) return;
        Execute(db, tx, "INSERT INTO meta VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$k", SignersKey), ("$v", JsonSerializer.Serialize(after)));
        var trusted = after.Any(s => s.Fingerprint == fingerprint);
        foreach (var mark in marks.Where(m => m.Value is SignatureMarks.Trusted or SignatureMarks.Unknown))
        {
            SaveMark(db, tx, mark with { Value = trusted ? SignatureMarks.Trusted : SignatureMarks.Unknown }, _isServer ? null : "dirty = 0");
            Refresh(db, tx, mark.DeviceId);
        }
        if (_isServer) Audit(db, tx, user, action, null, null, $"{name}, certificate {fingerprint}");
    });

    /// <summary>The note says "Signed by X. The contents …" or "Signed by X, but …".</summary>
    private static string NameOfSigner(string? note)
    {
        const string start = "Signed by ";
        if (note is null || !note.StartsWith(start, StringComparison.Ordinal)) return "Unknown";
        var end = note.IndexOf(". The contents are unchanged.", StringComparison.Ordinal);
        return end < 0 ? note[start.Length..] : note[start.Length..end];
    }

    // ---------------------------------------------------------------- sync

    /// <summary>Takes a mark from an app, or says why not. What the app has to put back goes into <paramref name="restore"/>.</summary>
    private string? ReceiveMark(SqliteConnection db, SqliteTransaction tx, Mark incoming, Viewer viewer, List<Mark> restore)
    {
        var current = FindMark(db, tx, incoming.Id);
        // Without a mark on the server, an empty one takes away what the app had.
        var server = current ?? incoming with { Value = "", Note = null, Signer = null, SetBy = null, Seq = 0 };
        string? Refuse(string? reason) { restore.Add(server); return reason; }

        if (current is not null && current.Value == incoming.Value && current.Note == incoming.Note) return Refuse(null);
        var file = Query(db, tx, "SELECT * FROM revisions WHERE device_id = $d AND sha256 = $s ORDER BY deleted LIMIT 1", ReadRevision, ("$d", incoming.DeviceId), ("$s", incoming.Sha256)).FirstOrDefault();
        if (file is null) return Refuse("The source or compatibility of a file was not sent, because the server does not have the file.");
        // Changed in both places: the later change stands.
        if (incoming.Seq != (current?.Seq ?? 0) && current is not null && incoming.SetAt < current.SetAt) return Refuse(null);
        if (incoming.Kind == MarkKinds.Trust)
        {
            if (!viewer.IsAdmin && (incoming.Value == TrustStates.Verified || current?.Value == TrustStates.Verified)) return Refuse($"The source of '{file.FileName}' was not changed. {OnlyAdministratorsVerify}");
            // A check is something that one person vouches for. Someone else who syncs the same library, or takes it to a server, does not.
            if (incoming.Value == TrustStates.Verified && !string.Equals(incoming.SetBy, viewer.Name, StringComparison.OrdinalIgnoreCase))
                return Refuse($"'{file.FileName}' was set to Internal Verified by {incoming.SetBy ?? "someone else"} and not by you, so the server did not take it. Set it again if you have checked the file.");
        }
        SaveMark(db, tx, incoming with { Signer = null, SetBy = viewer.Name, SetAt = NotInFuture(incoming.SetAt) });
        AuditMark(db, tx, incoming.Kind, incoming.Value, file, viewer.Name);
        Refresh(db, tx, incoming.DeviceId);
        return null;
    }

    /// <summary>Whether an app may send this at all. The result of a signature check is none of these.</summary>
    private static bool IsValid(Mark m) => m is { DeviceId: not null, Sha256: not null, Value: not null } && m.Id == MarkId(m.Kind, m.DeviceId, m.Sha256) && m.Value.Length <= Mark.MostInText && !(m.Note?.Length > Mark.MostInText)
        && (m.Kind is MarkKinds.Bus or MarkKinds.Firmware || m.Kind == MarkKinds.Trust && TrustStates.CanBeSet(m.Value));

    /// <summary>For another server: what the last one said does not count there, but what people typed here is offered.</summary>
    private static void ForgetServerMarks(SqliteConnection db, SqliteTransaction tx)
    {
        Execute(db, tx, "DELETE FROM marks WHERE kind = 'signature' OR kind = 'trust' AND seq > 0");
        Execute(db, tx, "DELETE FROM meta WHERE key = $k", ("$k", SignersKey));
    }

    // ---------------------------------------------------------------- database

    private static Mark? FindMark(SqliteConnection db, SqliteTransaction? tx, string id) => Query(db, tx, "SELECT * FROM marks WHERE id = $id", ReadMark, ("$id", id)).FirstOrDefault();

    private void SaveMark(SqliteConnection db, SqliteTransaction tx, Mark m, string? stamp = null)
    {
        stamp ??= Stamp(db, tx);
        Execute(db, tx, """
            INSERT INTO marks (id, device_id, sha256, kind, value, note, signer, set_by, set_at) VALUES ($id, $device, $sha, $kind, $value, $note, $signer, $by, $at)
            ON CONFLICT (id) DO UPDATE SET value = $value, note = $note, signer = $signer, set_by = $by, set_at = $at
            """,
            ("$id", m.Id), ("$device", m.DeviceId), ("$sha", m.Sha256), ("$kind", m.Kind), ("$value", m.Value), ("$note", m.Note), ("$signer", m.Signer), ("$by", m.SetBy), ("$at", Date(m.SetAt)));
        Execute(db, tx, $"UPDATE marks SET {stamp} WHERE id = $id", ("$id", m.Id));
    }

    private static Mark ReadMark(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, DeviceId = Text(r, "device_id")!, Sha256 = Text(r, "sha256")!, Kind = Text(r, "kind")!, Value = Text(r, "value")!, Note = Text(r, "note"), Signer = Text(r, "signer"),
        SetBy = Text(r, "set_by"), SetAt = Date(r, "set_at"), Seq = Number(r, "seq"),
    };
}
