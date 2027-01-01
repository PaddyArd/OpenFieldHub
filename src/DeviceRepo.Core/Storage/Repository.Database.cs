using System.Globalization;
using System.Text.Json;
using DeviceRepo.Core.Formats;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

public sealed partial class Repository
{
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }

    private void Write(Action<SqliteConnection, SqliteTransaction> action)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            action(db, tx);
            tx.Commit();
        }
        Changed?.Invoke();
    }

    /// <summary>SQL that records a change: the next change number on the server, or an unsynced mark in the app.</summary>
    private string Stamp(SqliteConnection db, SqliteTransaction tx) => _isServer ? $"seq = {NextSeq(db, tx)}" : "dirty = dirty + 1";

    private static long NextSeq(SqliteConnection db, SqliteTransaction tx) =>
        Convert.ToInt64(Scalar(db, tx, "UPDATE meta SET value = CAST(value AS INTEGER) + 1 WHERE key = 'seq' RETURNING CAST(value AS INTEGER)"));

    private static Device? FindDevice(SqliteConnection db, SqliteTransaction? tx, string id) =>
        Query(db, tx, "SELECT * FROM devices WHERE id = $id", ReadDevice, ("$id", id)).FirstOrDefault();

    private static Revision? FindRevision(SqliteConnection db, SqliteTransaction? tx, string id) =>
        Query(db, tx, "SELECT * FROM revisions WHERE id = $id", ReadRevision, ("$id", id)).FirstOrDefault();

    private static Revision NewRevision(string deviceId, string variant, string language, string fileName, string sha, long size, ParsedFile parsed) => new()
    {
        DeviceId = deviceId, Variant = variant, Language = language, FileName = fileName, Sha256 = sha, Size = size, CreatedAt = DateTimeOffset.UtcNow,
        Model = parsed.Model, VendorRevision = parsed.VendorRevision, FileDate = parsed.FileDate, IsText = parsed.IsText, Warning = parsed.Warning,
        Properties = new Dictionary<string, string>(parsed.Properties), ImageNames = [.. parsed.Images],
    };

    private void SaveDevice(SqliteConnection db, SqliteTransaction tx, Device d, string? stamp = null)
    {
        stamp ??= Stamp(db, tx);
        Execute(db, tx, $"""
            INSERT INTO devices (id, format, vendor, vendor_id, model, ident, network, category, notes, created_at, created_by, updated_at, updated_by, deleted)
            VALUES ($id, $format, $vendor, $vendorId, $model, $ident, $network, $category, $notes, $createdAt, $createdBy, $updatedAt, $updatedBy, $deleted)
            ON CONFLICT (id) DO UPDATE SET format = $format, vendor = $vendor, vendor_id = $vendorId, model = $model, ident = $ident, network = $network,
                category = $category, notes = $notes, updated_at = $updatedAt, updated_by = $updatedBy, deleted = $deleted
            """,
            ("$id", d.Id), ("$format", d.Format), ("$vendor", d.Vendor), ("$vendorId", d.VendorId), ("$model", d.Model), ("$ident", d.Ident),
            ("$network", d.Network), ("$category", d.Category), ("$notes", d.Notes), ("$createdAt", Date(d.CreatedAt)), ("$createdBy", d.CreatedBy),
            ("$updatedAt", Date(d.UpdatedAt)), ("$updatedBy", d.UpdatedBy), ("$deleted", d.Deleted ? 1 : 0));
        Execute(db, tx, $"UPDATE devices SET {stamp} WHERE id = $id", ("$id", d.Id));
        Refresh(db, tx, d.Id);
    }

    private void InsertRevision(SqliteConnection db, SqliteTransaction tx, Revision r, string? stamp = null)
    {
        Execute(db, tx, """
            INSERT INTO revisions (id, device_id, variant, language, file_name, sha256, size, origin, notes, author, created_at, parent_id, merged_ids,
                model, vendor_revision, file_date, historical, is_text, warning, properties, image_names, community_major, community_minor, community_base, deleted)
            VALUES ($id, $device, $variant, $language, $file, $sha, $size, $origin, $notes, $author, $created, $parent, $merged,
                $model, $revision, $date, $historical, $text, $warning, $properties, $images, $major, $minor, $base, $deleted)
            ON CONFLICT (id) DO UPDATE SET deleted = $deleted
            """,
            ("$id", r.Id), ("$device", r.DeviceId), ("$variant", r.Variant), ("$language", r.Language), ("$file", r.FileName), ("$sha", r.Sha256),
            ("$size", r.Size), ("$origin", r.Origin), ("$notes", r.Notes), ("$author", r.Author), ("$created", Date(r.CreatedAt)), ("$parent", r.ParentId),
            ("$merged", string.Join(',', r.MergedIds)), ("$model", r.Model), ("$revision", r.VendorRevision), ("$date", r.FileDate),
            ("$historical", r.Historical ? 1 : 0), ("$text", r.IsText ? 1 : 0), ("$warning", r.Warning),
            ("$properties", JsonSerializer.Serialize(r.Properties)), ("$images", JsonSerializer.Serialize(r.ImageNames)), ("$major", r.CommunityMajor), ("$minor", r.CommunityMinor), ("$base", r.CommunityBase), ("$deleted", r.Deleted ? 1 : 0));
        Execute(db, tx, $"UPDATE revisions SET {stamp ?? Stamp(db, tx)} WHERE id = $id", ("$id", r.Id));
    }

    private void UpsertAttachment(SqliteConnection db, SqliteTransaction tx, Attachment p, string? stamp = null)
    {
        Execute(db, tx, """
            INSERT INTO pictures (id, device_id, file_name, sha256, url, caption, created_at, created_by, kind, size, deleted)
            VALUES ($id, $device, $file, $sha, $url, $caption, $created, $by, $kind, $size, $deleted)
            ON CONFLICT (id) DO UPDATE SET caption = $caption, size = $size, deleted = $deleted
            """,
            ("$id", p.Id), ("$device", p.DeviceId), ("$file", p.FileName), ("$sha", p.Sha256), ("$url", p.Url), ("$caption", p.Caption),
            ("$created", Date(p.CreatedAt)), ("$by", p.CreatedBy), ("$kind", p.Kind), ("$size", p.Size), ("$deleted", p.Deleted ? 1 : 0));
        Execute(db, tx, $"UPDATE pictures SET {stamp ?? Stamp(db, tx)} WHERE id = $id", ("$id", p.Id));
    }

    private void TouchDevice(SqliteConnection db, SqliteTransaction tx, string id, string? author)
    {
        Execute(db, tx, $"UPDATE devices SET updated_at = $at, updated_by = $by, {Stamp(db, tx)} WHERE id = $id",
            ("$at", Date(DateTimeOffset.UtcNow)), ("$by", author), ("$id", id));
        Refresh(db, tx, id);
    }

    /// <summary>Recalculates the columns that searching and browsing use.</summary>
    private static void Refresh(SqliteConnection db, SqliteTransaction tx, string id)
    {
        var device = FindDevice(db, tx, id);
        if (device is null) return;
        var lines = BuildLines(Query(db, tx, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", id)));
        var attachments = Query(db, tx, "SELECT * FROM pictures WHERE device_id = $id AND deleted = 0 ORDER BY created_at, id", ReadAttachment, ("$id", id));
        var picture = attachments.FirstOrDefault(a => a.Kind == AttachmentKinds.Picture && a.Sha256 is not null);
        var documents = attachments.Where(a => a.Kind == AttachmentKinds.Document).ToList();
        var revisions = lines.SelectMany(l => l.Revisions).ToList();
        var current = lines.Select(l => l.Revisions.First(r => r.Id == l.CurrentId)).ToList();
        var search = new[]
            {
                device.Vendor, device.VendorId, device.Model, device.Ident, device.Network, device.Category, device.Notes,
                FormatCodes.All.FirstOrDefault(f => f.Code == device.Format).Description, device.Format,
            }
            .Concat(revisions.Select(r => r.FileName)).Concat(revisions.Select(r => r.Notes)).Concat(current.Select(r => r.Model))
            .Concat(current.Select(r => r.VendorRevision)).Concat(current.SelectMany(r => r.Properties.Values))
            .Concat(documents.SelectMany(d => new[] { d.Caption, d.FileName })).Where(v => !string.IsNullOrEmpty(v)).Distinct();
        Execute(db, tx, """
            UPDATE devices SET revision_count = $count, languages = $languages, variants = $variants, modified = $modified, conflict = $conflict,
                picture_sha = $sha, picture_name = $name, document_count = $documents, search = $search, trust = $trust WHERE id = $id
            """,
            ("$trust", current.Count == 0 ? TrustStates.Unverified : TrustColumn(device.Format, current, MarksOf(db, tx, id))), ("$count", revisions.Count), ("$languages", string.Join('|', lines.Select(l => l.Language).Distinct())),
            ("$variants", string.Join('|', lines.Select(l => l.Variant.Replace('|', '/')).Distinct(StringComparer.OrdinalIgnoreCase))),
            ("$modified", revisions.Any(r => r.Origin == Origins.Modified) ? 1 : 0), ("$conflict", lines.Any(l => l.Conflict) ? 1 : 0),
            ("$sha", picture?.Sha256), ("$name", picture?.FileName), ("$documents", documents.Count), ("$search", string.Join('\n', search).ToLowerInvariant()), ("$id", id));
    }

    // ---------------------------------------------------------------- mapping

    private static Device ReadDevice(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, Format = Text(r, "format")!, Vendor = Text(r, "vendor"), VendorId = Text(r, "vendor_id"), Model = Text(r, "model"),
        Ident = Text(r, "ident"), Network = Text(r, "network"), Category = Text(r, "category"), Notes = Text(r, "notes"),
        CreatedAt = Date(r, "created_at"), CreatedBy = Text(r, "created_by"), UpdatedAt = Date(r, "updated_at"), UpdatedBy = Text(r, "updated_by"),
        Deleted = Number(r, "deleted") != 0, Seq = Number(r, "seq"),
    };

    private static DeviceSummary ReadSummary(SqliteDataReader r) => new(
        Text(r, "id")!, Text(r, "format")!, Text(r, "vendor"), Text(r, "model"), Text(r, "ident"), Text(r, "network"), Text(r, "category"),
        (int)Number(r, "revision_count"), Split(Text(r, "languages")), Split(Text(r, "variants")), Number(r, "modified") != 0, Number(r, "conflict") != 0,
        Text(r, "picture_sha"), Text(r, "picture_name"), Date(r, "updated_at"), Number(r, "deleted") != 0, Number(r, "dirty") != 0,
        (int)Number(r, "document_count"), Number(r, "offline") != 0, Split(Text(r, "trust")));

    private static Revision ReadRevision(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, DeviceId = Text(r, "device_id")!, Variant = Text(r, "variant")!, Language = Text(r, "language")!, FileName = Text(r, "file_name")!,
        Sha256 = Text(r, "sha256")!, Size = Number(r, "size"), Origin = Text(r, "origin")!, Notes = Text(r, "notes"), Author = Text(r, "author"),
        CreatedAt = Date(r, "created_at"), ParentId = Text(r, "parent_id"),
        MergedIds = [.. (Text(r, "merged_ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)], Model = Text(r, "model"),
        VendorRevision = Text(r, "vendor_revision"), CommunityMajor = (int)Number(r, "community_major"), CommunityMinor = (int)Number(r, "community_minor"), CommunityBase = Text(r, "community_base"), FileDate = Text(r, "file_date"), Historical = Number(r, "historical") != 0,
        IsText = Number(r, "is_text") != 0, Warning = Text(r, "warning"),
        Properties = JsonSerializer.Deserialize<Dictionary<string, string>>(Text(r, "properties")!) ?? [],
        ImageNames = JsonSerializer.Deserialize<List<string>>(Text(r, "image_names")!) ?? [],
        Deleted = Number(r, "deleted") != 0, Seq = Number(r, "seq"),
    };

    private static Attachment ReadAttachment(SqliteDataReader r) => new()
    {
        Id = Text(r, "id")!, DeviceId = Text(r, "device_id")!, FileName = Text(r, "file_name")!, Sha256 = Text(r, "sha256"), Url = Text(r, "url"),
        Kind = Text(r, "kind")!, Size = Number(r, "size"),
        Caption = Text(r, "caption"), CreatedAt = Date(r, "created_at"), CreatedBy = Text(r, "created_by"),
        Deleted = Number(r, "deleted") != 0, Seq = Number(r, "seq"),
    };

    private static List<string> Split(string? value) => [.. (value ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)];
    private static string? Text(SqliteDataReader r, string column) => r.GetOrdinal(column) is var i && r.IsDBNull(i) ? null : r.GetString(i);
    private static long Number(SqliteDataReader r, string column) => r.GetInt64(r.GetOrdinal(column));
    private static string Date(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    private static DateTimeOffset Date(SqliteDataReader r, string column) =>
        DateTimeOffset.Parse(r.GetString(r.GetOrdinal(column)), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    // ---------------------------------------------------------------- SQL helpers

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, (string Name, object? Value)[] args)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static int Execute(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var command = Command(db, tx, sql, args);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var command = Command(db, tx, sql, args);
        return command.ExecuteScalar();
    }

    private static List<T> Query<T>(SqliteConnection db, SqliteTransaction? tx, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var command = Command(db, tx, sql, args);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }
}
