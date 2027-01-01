using System.IO.Compression;
using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Storage;

public sealed record InputFile(string Name, byte[] Data);

/// <summary>Raised when someone who may not put things back adds a file that was deleted.</summary>
public sealed class DeletedException(string what) : DeviceRepoException($"'{what}' was deleted from the library. Only an administrator, or the person who deleted it, can put it back.");

public sealed partial class Repository
{
    /// <summary>
    /// Adds device files, zip archives, pictures and documents. Pictures are attached to the devices that name them, or to the
    /// only device in the batch. Documents are attached to the only device in their zip or in the batch.
    /// </summary>
    public List<ImportResult> Import(IEnumerable<InputFile> files, ImportOptions options)
    {
        var results = new List<ImportResult>();
        var pictures = new List<Waiting>();
        var documents = new List<Waiting>();
        var devices = new List<Waiting>();
        var owners = new List<(string? Archive, string DeviceId)>();
        var archives = new List<ZipArchive>();
        var batch = FindBatch(options.Author, Batch);
        long unpacked = 0;
        try
        {
            foreach (var file in files) Sort(new Waiting(file.Name, null, file.Data.LongLength, () => file.Data));

            // Oldest first, so that histories come out in order.
            foreach (var file in devices.OrderBy(f => DateInName(f.Name), StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                Try(file, () => { results.Add(ImportOne(new InputFile(file.Name, file.Read()), options, batch)); owners.Add((file.Archive, results[^1].DeviceId!)); });
            AttachPictures(pictures, options, results);
            foreach (var file in documents)
            {
                List<string> found = options.DeviceId is not null ? [options.DeviceId] : [.. owners.Where(o => file.Archive is null || o.Archive == file.Archive).Select(o => o.DeviceId).Distinct()];
                if (found.Count != 1) results.Add(new ImportResult(file.Name, ImportStatus.Skipped, null, null, "It is not clear which device this belongs to. Open the device to add it there."));
                else Try(file, () => { AddDocument(found[0], file.Name, file.Read(), null, options.Author, options.MayPutBack); results.Add(new ImportResult(file.Name, ImportStatus.Document, found[0], null, null)); });
            }
        }
        finally { archives.ForEach(z => z.Dispose()); }
        return results;

        void Try(Waiting file, Action add)
        {
            try { add(); }
            catch (DeviceRepoException ex) { results.Add(new ImportResult(file.Name, ImportStatus.Failed, null, null, ex.Message)); }
        }

        void Sort(Waiting file)
        {
            var ext = Path.GetExtension(file.Name).ToLowerInvariant();
            if (file.Name.Length > MostInName) results.Add(new ImportResult(file.Name[..60] + "...", ImportStatus.Failed, null, null, $"The file name is longer than {MostInName} characters."));
            else if (file.Size > ZipLimits.MaxEntryBytes) results.Add(new ImportResult(file.Name, ImportStatus.Failed, null, null, "The file is larger than 64 MB."));
            else if (file.Size == 0) results.Add(new ImportResult(file.Name, ImportStatus.Failed, null, null, "The file is empty."));
            else if (ext == ".zip" && file.Archive is null) Unpack(file);
            else if (DeviceFileParser.IsImage(file.Name)) pictures.Add(file);
            else if (DeviceFileParser.IsDocument(file.Name)) documents.Add(file);
            else if (file.Archive is null || DeviceFileParser.IsKnownDeviceFile(file.Name)) devices.Add(file);
        }

        // Only looks at the list of contents. Each file is unpacked when its turn comes, so that they are never in memory together.
        void Unpack(Waiting archive)
        {
            try
            {
                var zip = new ZipArchive(new MemoryStream(archive.Read()), ZipArchiveMode.Read);
                archives.Add(zip);
                if (zip.Entries.Count > ZipLimits.MaxEntries) throw new DeviceRepoException("The zip holds too many files.");
                var wanted = zip.Entries.Where(e => DeviceFileParser.IsImage(e.Name) || DeviceFileParser.IsDocument(e.Name) || DeviceFileParser.IsKnownDeviceFile(e.Name)).ToList();
                var size = wanted.Sum(e => Math.Min(e.Length, ZipLimits.MaxTotalBytes));
                if (unpacked + size > ZipLimits.MaxTotalBytes) throw new DeviceRepoException("The upload is larger than 1 GB when unpacked.");
                unpacked += size;
                var before = devices.Count + pictures.Count;
                foreach (var entry in wanted) Sort(new Waiting(entry.Name, archive.Name, entry.Length, () => ZipLimits.Read(entry, entry.Length)));
                if (devices.Count + pictures.Count == before)
                    results.Add(new ImportResult(archive.Name, ImportStatus.Skipped, null, null, "No device files were found in this zip."));
            }
            catch (Exception ex) when (ex is InvalidDataException or DeviceRepoException)
            {
                results.Add(new ImportResult(archive.Name, ImportStatus.Failed, null, null, ex is DeviceRepoException ? ex.Message : "The zip is damaged or uses an unsupported format."));
            }
        }
    }

    /// <summary>A file whose turn has not come yet. The size is what the zip says, and reading stops there.</summary>
    private sealed record Waiting(string Name, string? Archive, long Size, Func<byte[]> Read);

    private ImportResult ImportOne(InputFile file, ImportOptions options, AddedBatch batch)
    {
        var name = Path.GetFileName(file.Name.Replace('\\', '/'));
        var parsed = DeviceFileParser.Parse(name, file.Data);
        parsed.Vendor ??= Blank(options.Vendor);
        parsed.Model ??= Blank(options.Model);
        parsed.Ident ??= Blank(options.Ident);
        parsed.VendorRevision ??= Blank(options.VendorRevision);
        using var adding = Adding();
        var sha = Blobs.Save(file.Data);
        var variant = Blank(options.Variant) ?? Identity.VariantName(name);
        ImportResult? result = null;
        long? entry = null;

        Write((db, tx) =>
        {
            var device = options.DeviceId is not null
                ? FindDevice(db, tx, options.DeviceId) ?? throw new NotFoundException("That device does not exist.")
                : null;
            var id = device?.Id ?? Identity.DeviceId(parsed, name);
            // The translation part of an IODD has no device number, so go by the name of the main file.
            if (device is null && parsed.Format == FormatCodes.Iodd && parsed.Ident is null)
                id = Scalar(db, tx, "SELECT r.device_id FROM revisions r JOIN devices d ON d.id = r.device_id WHERE d.format = 'IODD' AND r.variant = $v COLLATE NOCASE LIMIT 1",
                    ("$v", variant)) as string ?? id;
            device ??= FindDevice(db, tx, id);
            var now = DateTimeOffset.UtcNow;
            var isNew = device is null;
            if (device is { Deleted: true } && !MayAddAgain(db, tx, id, options.Author, options.MayPutBack)) throw new DeletedException(Describe(device));
            device ??= new Device
            {
                Id = id, Format = parsed.Format, Vendor = parsed.Vendor, VendorId = parsed.VendorId, Model = parsed.Model, Ident = parsed.Ident,
                Network = parsed.Network, Category = parsed.Category, CreatedAt = now, CreatedBy = options.Author, UpdatedAt = now, UpdatedBy = options.Author,
            };

            var existing = Query(db, tx, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", id));
            var line = BuildLines(existing).FirstOrDefault(l => l.Variant.Equals(variant, StringComparison.OrdinalIgnoreCase) && l.Language == parsed.Language);
            var duplicate = line?.Revisions.FirstOrDefault(r => r.Sha256 == sha);
            if (duplicate is not null && !device.Deleted)
            {
                result = new ImportResult(name, ImportStatus.Duplicate, id, duplicate.Id, "This exact file is already in the library.");
                return;
            }
            var current = line?.Revisions.First(r => r.Id == line.CurrentId);
            var historical = current?.FileDate is not null && parsed.FileDate is not null
                && string.CompareOrdinal(parsed.FileDate, current.FileDate) < 0 && !options.Modified;
            var revisionId = Identity.ImportedRevisionId(id, variant, parsed.Language, sha);
            var returns = duplicate is null && existing.Any(r => r.Id == revisionId);
            if (returns && !MayAddAgain(db, tx, revisionId, options.Author, options.MayPutBack)) throw new DeletedException(name);
            var revision = NewRevision(id, line?.Variant ?? variant, parsed.Language, name, sha, file.Data.Length, parsed) with
            {
                Id = revisionId, Origin = options.Modified ? Origins.Modified : Origins.Vendor,
                Notes = Blank(options.Notes), Author = options.Author, CreatedAt = now, ParentId = historical ? null : current?.Id, Historical = historical,
            };
            var beside = false;
            if (options.Modified)
            {
                // An edit of another version than the current one goes beside it, and not in its place.
                var source = options.Community?.Base ?? FindSource(OthersInLine(db, tx, revision), revision);
                if (current is not null && current.SourceVersion != source && line!.Revisions.FirstOrDefault(r => r.SourceVersion == source && line.EndIds.Contains(r.Id)) is { } end)
                    (revision, beside) = (revision with { ParentId = end.Id }, true);
                revision = options.Community is { } number ? WithFreeNumber(db, tx, revision with { CommunityMajor = number.Major, CommunityMinor = number.Minor, CommunityBase = number.Base }) : WithNextNumber(db, tx, revision, options.Major);
            }
            var comesBack = device.Deleted && !IsPurged(db, tx, id) || returns && !IsPurged(db, tx, revisionId);
            SaveDevice(db, tx, device with { Deleted = false, UpdatedAt = now, UpdatedBy = options.Author });
            if (duplicate is null) { InsertRevision(db, tx, revision); CheckSignature(db, tx, revision, file.Data); }
            Track(db, tx, RecycleKinds.Device, id, Describe(device), device.Deleted, false, options.Author, LogsAdded);
            Track(db, tx, RecycleKinds.Revision, revisionId, name, returns, false, options.Author, LogsAdded);
            entry = LogAdded(db, tx, batch, options.Author, Added(revision, device, comesBack));
            Refresh(db, tx, id);
            KeepOwn(db, tx, id);
            // A deleted file returns to its old place in the history, which may not be the newest one.
            var stays = returns && BuildLines(Query(db, tx, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", id))).First(l => l.Revisions.Any(r => r.Id == revisionId)).CurrentId != revisionId;
            result = beside ? new ImportResult(name, ImportStatus.NewRevision, id, revision.Id, $"Added as an edit of {revision.CommunityBase}. The current file stays the same.")
                : stays ? new ImportResult(name, ImportStatus.NewRevision, id, revisionId, "Put back into the history. A newer file stays current. To use this one, open it there and choose Restore.")
                : isNew ? new ImportResult(name, ImportStatus.Added, id, revision.Id, parsed.Warning)
                : current is not null ? new ImportResult(name, ImportStatus.NewRevision, id, revision.Id,
                    historical ? "Added to the history as an older release." : parsed.Warning)
                : new ImportResult(name, ImportStatus.NewVariant, id, revision.Id, parsed.Warning);
        });
        if (entry is not null)
        {
            batch.Entry = entry;
            batch.Revisions.Add(result!.RevisionId!);
        }
        return result!;
    }

    private void AttachPictures(List<Waiting> pictures, ImportOptions options, List<ImportResult> results)
    {
        if (pictures.Count == 0) return;
        var touched = results.Where(r => r.RevisionId is not null).Select(r => r.DeviceId!).Distinct().ToList();
        var wanted = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in touched)
            foreach (var image in GetDevice(id).Lines.SelectMany(l => l.Revisions).SelectMany(r => r.ImageNames))
            {
                if (!wanted.TryGetValue(Stem(image), out var owners)) wanted[Stem(image)] = owners = [];
                owners.Add(id);
            }
        foreach (var picture in pictures)
        {
            var owners = options.DeviceId is not null ? [options.DeviceId]
                : wanted.TryGetValue(Stem(picture.Name), out var named) ? named.ToList()
                : touched.Count == 1 ? touched : [];
            if (owners.Count == 0)
            {
                results.Add(new ImportResult(picture.Name, ImportStatus.Skipped, null, null, "No device file refers to this picture. Open the device to add it there."));
                continue;
            }
            try
            {
                var data = picture.Read();
                foreach (var owner in owners) AddPicture(owner, picture.Name, data, null, options.Author, options.MayPutBack);
                results.Add(new ImportResult(picture.Name, ImportStatus.Picture, owners[0], null, owners.Count > 1 ? $"Attached to {owners.Count} devices." : null));
            }
            catch (DeviceRepoException ex) { results.Add(new ImportResult(picture.Name, ImportStatus.Failed, null, null, ex.Message)); }
        }

        // GSD files name pictures with or without an extension. Names may contain dots, so only strip known ones.
        static string Stem(string name) => DeviceFileParser.IsImage(name) ? Path.GetFileNameWithoutExtension(name) : name;
    }

    private static string DateInName(string name) => XmlFormats.MatchName(Path.GetFileName(name)) is { Success: true } m ? m.Groups["d"].Value : "";
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
