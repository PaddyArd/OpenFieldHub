using System.IO.Compression;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.GsdLink;

namespace DeviceRepo.Core.Storage;

public sealed partial class Repository
{
    /// <summary>The link types that can be built, which depends on the Siemens templates that were added.</summary>
    public IReadOnlySet<LinkKind> AvailableLinks() =>
        LinkBuilder.Variants.Where(v => FindTemplate(v.Kind) is not null).Select(v => v.Kind).ToHashSet();

    /// <summary>
    /// Takes the .dat templates from the Siemens tool, either as single files or from its zip. They belong to Siemens, so they are
    /// not shipped with this product. They are kept in the library, so every synced computer gets them.
    /// </summary>
    public int AddLinkTemplates(IEnumerable<InputFile> files, string? author)
    {
        var templates = new List<InputFile>();
        foreach (var file in files)
        {
            if (LinkBuilder.IsTemplateName(file.Name)) { templates.Add(file); continue; }
            if (Path.GetExtension(file.Name).ToLowerInvariant() is not (".zip" or ".jar")) continue;
            try
            {
                using var zip = new ZipArchive(new MemoryStream(file.Data), ZipArchiveMode.Read);
                templates.AddRange(ZipLimits.ReadTogether(zip.Entries.Where(e => LinkBuilder.IsTemplateName(e.Name)).Take(100), 64L << 20));
            }
            catch (InvalidDataException) { throw new DeviceRepoException($"{file.Name} is damaged or is not a zip file."); }
        }
        var valid = templates.Where(t => LinkBuilder.Recognise(TextCodec.Decode(t.Data).Text) is not null).ToList();
        if (valid.Count == 0)
            throw new DeviceRepoException("No link templates were found. Choose the zip of the Siemens GSD tool, or its .dat files.");

        foreach (var template in valid)
        {
            var name = Path.GetFileName(template.Name).ToLowerInvariant();
            using var adding = Adding();
            var sha = Blobs.Save(template.Data);
            var id = TemplateId(name);
            Write((db, tx) =>
            {
                var now = DateTimeOffset.UtcNow;
                var device = FindDevice(db, tx, id) ?? new Device { Id = id, Format = FormatCodes.LinkTemplate, Vendor = "Siemens", Model = name, CreatedAt = now, CreatedBy = author };
                var before = Query(db, tx, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", id));
                var line = BuildLines(before).FirstOrDefault();
                if (line?.Revisions.Any(r => r.Sha256 == sha) == true && !device.Deleted) return;
                SaveDevice(db, tx, device with { Deleted = false, UpdatedAt = now, UpdatedBy = author });
                var revisionId = Identity.ImportedRevisionId(id, name, "default", sha);
                Track(db, tx, RecycleKinds.Device, id, name, device.Deleted, false, author);
                Track(db, tx, RecycleKinds.Revision, revisionId, name, before.Any(r => r.Id == revisionId && r.Deleted), false, author);
                InsertRevision(db, tx, NewRevision(id, name, "default", name, sha, template.Data.Length, new ParsedFile { IsText = true }) with
                {
                    Id = revisionId, Author = author, ParentId = line?.CurrentId,
                });
                Refresh(db, tx, id);
            });
        }
        return valid.Count;
    }

    /// <summary>Builds a combined file from revisions in the library, or adds them to <paramref name="existing"/>.</summary>
    public LinkResult BuildLink(LinkKind kind, IEnumerable<string> revisionIds, LinkOptions options, InputFile? existing = null)
    {
        var files = revisionIds.Distinct().Select(GetRevision).Select(r => (r.FileName, GetContent(r))).ToList();
        if (files.Count == 0) throw new DeviceRepoException("Choose at least one device.");
        if (existing is not null) return LinkBuilder.Extend(existing.Name, existing.Data, files, options);
        var template = FindTemplate(kind) ?? throw new DeviceRepoException(
            $"The template {LinkBuilder.Variant(kind).TemplateName} is not in the library yet. Add the zip of the Siemens GSD tool first.");
        return LinkBuilder.Create(kind, GetContent(template), files, options);
    }

    private Revision? FindTemplate(LinkKind kind)
    {
        var id = TemplateId(LinkBuilder.Variant(kind).TemplateName);
        using (var db = Open()) if (FindDevice(db, null, id) is not { Deleted: false }) return null;
        var line = GetDevice(id).Lines.FirstOrDefault();
        var current = line?.Revisions.First(r => r.Id == line.CurrentId);
        return current is not null && Blobs.Exists(current.Sha256) ? current : null;
    }

    private static string TemplateId(string name) => Identity.Hash("linktemplate|" + name);
}
