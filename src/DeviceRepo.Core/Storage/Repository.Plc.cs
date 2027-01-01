using System.Text.RegularExpressions;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.PlcProjects;

namespace DeviceRepo.Core.Storage;

/// <summary>A file that a device of a PLC project can use: one from the library, or one that came inside the PLC project.</summary>
public sealed record PlcOption(string Label, string? RevisionId, InputFile? File = null);

/// <param name="Uses">The devices of this type, by name and address.</param>
/// <param name="Suggested">The place in <paramref name="Options"/> of the one certain match, or null if someone has to choose.</param>
/// <param name="Problem">Why there is no certain match.</param>
public sealed record PlcMatch(string Title, string Details, List<string> Uses, List<PlcOption> Options, int? Suggested, string? Problem);
/// <param name="Plc">The name of the PLC, if the file says it.</param>
public sealed record PlcPreview(string Kind, string Name, List<PlcMatch> Matches, List<string> Notes, string? Plc = null)
{
    /// <summary>What is missing, to keep in the description of the new project.</summary>
    public string? Description => Matches.Where(m => m.Options.Count == 0).Select(m => m.Title).Distinct().ToList() is { Count: > 0 } missing ? $"No device file found for: {string.Join(", ", missing)}" : null;
}

/// <summary>A file to put into the new project. The note says which devices use it.</summary>
public sealed record PlcChoice(string? RevisionId, InputFile? File, string? Note);

public sealed partial class Repository
{
    /// <summary>Finds the devices in a PLC project and their files in the library. Changes nothing.</summary>
    public PlcPreview ReadPlcProject(InputFile file)
    {
        var project = PlcProjectReader.Read(file);
        var matches = project.Devices.GroupBy(d => d.Type with { FileName = d.Type.FileName?.ToUpperInvariant() })
            .Select(g => Match(g.First().Type, [.. g.Select(d => d.Use).OfType<string>()], project.Files));
        return new(project.Kind, project.Name, [.. matches.OrderBy(m => m.Suggested is null).ThenBy(m => m.Options.Count == 0).ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)], project.Notes, project.Plc);
    }

    /// <summary>Makes a project from the confirmed files. Files from the PLC project join the library first.</summary>
    public Project CreatePlcProject(ProjectChanges changes, IEnumerable<PlcChoice> choices, Viewer viewer)
    {
        var chosen = new List<(Revision Revision, string? Note)>();
        var batch = new AddedBatch();
        // Every library file is looked up before anything is changed.
        foreach (var choice in choices.OrderBy(c => c.RevisionId is null))
        {
            if (choice.RevisionId is null && !DeviceFileParser.IsKnownDeviceFile(choice.File?.Name ?? "")) throw new DeviceRepoException("Choose a device file.");
            chosen.Add((GetRevision(choice.RevisionId ?? ImportOne(choice.File!, new ImportOptions { Author = viewer.Name, MayPutBack = MayPutBack(viewer) }, batch).RevisionId!), Blank(choice.Note)));
        }
        var project = CreateProject(changes, viewer, batch);
        EditItems(project.Id, viewer, (db, tx, _) =>
        {
            foreach (var same in chosen.GroupBy(c => c.Revision.Id))
                SaveItem(db, tx, FromRevision(project.Id, same.First().Revision, viewer) with { Note = Blank(string.Join(", ", same.Select(c => c.Note).OfType<string>())) });
        });
        return project;
    }

    private PlcMatch Match(PlcDeviceType type, List<string> uses, List<InputFile> files)
    {
        var title = type.Model ?? type.FileName ?? type.Ident ?? "Unknown device type";
        var details = string.Join(", ", new[]
        {
            type.Model is null ? null : type.FileName, type.Vendor,
            type.Format == FormatCodes.Eds && type.Ident?.Split(':') is [var kind, var code] ? $"vendor {type.VendorId}, type {kind}, code {code}" : type.Ident,
            type.Revision is null ? null : $"revision {type.Revision}",
        }.Where(v => v is not null));
        if (type.Problem is not null) return new(title, details, uses, [], null, type.Problem);

        var (found, certain) = type.Format == FormatCodes.Eds ? FindEds(type) : FindGsd(type);
        found = [.. found.DistinctBy(f => f.Revision.Sha256)];
        var options = found.Select(f => new PlcOption(string.Join(", ", new[] { f.Revision.FileName, f.Device.Vendor, f.Revision.Model ?? f.Device.Model, f.Revision.VendorRevision, f.Revision.Origin != Origins.Modified ? null : f.Revision.CommunityVersion is { } own ? $"community v{own} from {f.Revision.CommunityBase}" : "edited" }.Where(v => v is not null)), f.Revision.Id)).ToList();
        if (files.FirstOrDefault(f => f.Name.Equals(type.FileName, StringComparison.OrdinalIgnoreCase)) is { } own)
        {
            // The file inside the project is the one it was made with.
            var sha = Identity.Sha256(own.Data);
            var known = found.FindIndex(f => f.Revision.Sha256 == sha);
            if (known < 0) options.Insert(0, new($"{own.Name}, from the PLC project. It will be added to the library.", null, own));
            return new(title, details, uses, options, Math.Max(known, 0), null);
        }
        if (certain && options.Count == 1) return new(title, details, uses, options, 0, null);
        return new(title, details, uses, options, null, options.Count == 0 ? "The library has no file for this device."
            : certain ? "More than one file fits."
            : type.Format == FormatCodes.Eds ? "The library has this device, but not in this revision."
            : "The library has files with the same ident number, but for another model.");
    }

    /// <summary>By vendor, product type and product code. The file has to be for the same revision to be certain.</summary>
    private (List<(Device Device, Revision Revision)> Found, bool Certain) FindEds(PlcDeviceType type)
    {
        // Some EDS files write these numbers as 0x1, which has to match 1.
        List<string> ids;
        using (var db = Open())
            ids = [.. Query(db, null, "SELECT id, vendor_id, ident FROM devices WHERE deleted = 0 AND format = $format AND vendor_id IS NOT NULL AND ident IS NOT NULL",
                r => (Id: r.GetString(0), Vendor: r.GetString(1), Ident: r.GetString(2)), ("$format", FormatCodes.Eds)).Where(d => Decimals(d.Vendor) == type.VendorId && Decimals(d.Ident) == type.Ident).Select(d => d.Id)];
        var all = ids.SelectMany(id => LinesOf("SELECT $id", ("$id", id))).Select(l => (l.Device, Revision: Best(l.Line, type.Revision))).ToList();
        var exact = all.Where(f => Same(Decimals(f.Revision.VendorRevision), type.Revision)).ToList();
        return exact.Count > 0 ? (exact, true) : (all, false);
    }

    /// <summary>By file name first, then by ident number and model. Several devices of one vendor can share an ident number.</summary>
    private (List<(Device Device, Revision Revision)> Found, bool Certain) FindGsd(PlcDeviceType type)
    {
        var found = new List<(Device Device, RevisionLine Line)>();
        if (type.FileName is { } name)
        {
            // SIMATIC Manager can give another ending than the file has, such as .GSD for .GSE.
            var stem = Path.GetFileNameWithoutExtension(name);
            found = LinesOf("""
                SELECT DISTINCT d.id FROM devices d JOIN revisions r ON r.device_id = d.id WHERE d.deleted = 0 AND r.deleted = 0
                    AND (r.file_name = $name COLLATE NOCASE OR d.format = 'GSD' AND substr(r.file_name, 1, length($stem) + 1) = $stem || '.' COLLATE NOCASE)
                """, ("$name", name), ("$stem", stem)).Where(l => type.Ident is null || l.Device.Ident is null || l.Device.Ident == type.Ident).ToList();
            var exact = found.Where(l => l.Line.Revisions.Any(r => Same(r.FileName, name))).ToList();
            found = exact.Count > 0 ? exact : OneLanguage(found.Where(l => l.Line.Revisions.Any(r => Same(Path.GetFileNameWithoutExtension(r.FileName), stem))));
        }
        var certain = found.Count > 0;
        if (!certain && type.Ident is not null)
        {
            found = LinesOf("SELECT id FROM devices WHERE deleted = 0 AND format = $format AND ident = $ident", ("$format", FormatCodes.Gsd), ("$ident", type.Ident));
            var model = found.Where(HasModel).ToList();
            certain = model.Count > 0;
            found = OneLanguage(certain ? model : found);
        }
        var files = found.Select(l => (l.Device, l.Line, Revision: Best(l.Line, type.Revision))).ToList();
        // Anything else that is known narrows down several files, but never rules out all of them.
        if (files.Any(f => HasModel((f.Device, f.Line)))) files.RemoveAll(f => !HasModel((f.Device, f.Line)));
        if (files.Any(f => Same(f.Revision.VendorRevision, type.Revision))) files.RemoveAll(f => !Same(f.Revision.VendorRevision, type.Revision));
        return ([.. files.Select(f => (f.Device, f.Revision))], certain);

        bool HasModel((Device Device, RevisionLine Line) l) => type.Model is not null && l.Line.Revisions.Any(r => Same(r.Model, type.Model));
        static List<(Device, RevisionLine)> OneLanguage(IEnumerable<(Device Device, RevisionLine Line)> lines) =>
            [.. lines.GroupBy(l => (l.Device.Id, l.Line.Variant.ToLowerInvariant())).Select(g => g.OrderBy(l => LanguageOrder(l.Line.Language)).First())];
    }

    private List<(Device Device, RevisionLine Line)> LinesOf(string sql, params (string, object?)[] args)
    {
        using var db = Open();
        return [.. Query(db, null, sql, r => r.GetString(0), args).SelectMany(id =>
        {
            var device = FindDevice(db, null, id)!;
            return BuildLines(Query(db, null, "SELECT * FROM revisions WHERE device_id = $id", ReadRevision, ("$id", id))).Select(l => (device, l));
        })];
    }

    /// <summary>The current file, unless only an older one is for the wanted revision of the device.</summary>
    private static Revision Best(RevisionLine line, string? wanted) =>
        line.Revisions.OrderBy(r => r.Id != line.CurrentId).FirstOrDefault(r => wanted is not null && (Same(r.VendorRevision, wanted) || Same(Decimals(r.VendorRevision), wanted))) ?? line.Revisions.First(r => r.Id == line.CurrentId);

    /// <summary>Writes the hexadecimal numbers in a text such as 0x2:0x4D as 2:77.</summary>
    private static string? Decimals(string? text) => text is null ? null : HexNumber().Replace(text, m => Convert.ToUInt32(m.Groups[1].Value, 16).ToString());
    [GeneratedRegex(@"\b0x([0-9a-f]{1,8})\b", RegexOptions.IgnoreCase)] private static partial Regex HexNumber();

    private static bool Same(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
