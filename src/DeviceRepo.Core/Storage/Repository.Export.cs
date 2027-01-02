using System.IO.Compression;
using System.Text;
using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Storage;

public sealed record ExportOptions
{
    /// <summary>Every revision instead of only the current ones.</summary>
    public bool AllRevisions { get; init; }
    /// <summary>Exactly the files to take of a device, in place of its current ones. A device without any here gives its current files.</summary>
    public IReadOnlyCollection<string> Chosen { get; init; } = [];
    public bool Pictures { get; init; } = true;
    public bool Documents { get; init; } = true;
    /// <summary>All files in one folder, which suits engineering tools that import a whole folder.</summary>
    public bool Flat { get; init; }
    /// <summary>Leaves out names of people and notes, for visitors who have not signed in.</summary>
    public bool Anonymous { get; init; }
}

public sealed partial class Repository
{
    /// <summary>Writes a zip with one folder per vendor and device, and a list of the contents that opens in Excel.</summary>
    public int Export(IEnumerable<string> deviceIds, Stream output, ExportOptions options)
    {
        var list = new StringBuilder("Path,Type,Vendor,Model,Ident number,Revision,Language,Origin,Author,Date,Notes,Source,Signature,Bus revision,Firmware,Community version,Edited from\r\n");
        if (options.Chosen.Count > 0 && options.Chosen.Except(deviceIds.Distinct().SelectMany(d => GetDevice(d).Lines).SelectMany(l => l.Revisions).Select(r => r.Id)).Any())
            throw new DeviceRepoException("One of the chosen versions is not in the library any more, or belongs to another device.");
        var count = 0;
        using var package = new Package(output);
        foreach (var id in deviceIds.Distinct())
        {
            var detail = GetDevice(id);
            var (device, lines, _, _) = detail;
            var folder = options.Flat ? "" : DeviceFolder(device);
            foreach (var line in lines)
            {
                var exported = Exported(detail, line, options);
                var first = exported.Find(r => r.Id == line.CurrentId) ?? exported.FirstOrDefault();
                foreach (var revision in exported)
                {
                    // Versions of a file share its name, so all but one go into folders named after them. The name itself matters to engineering tools.
                    var other = revision == first ? "" : $"other versions/{Safe((revision.SourceVersion ?? "unknown") + (revision.CommunityVersion is { } own ? ", community v" + own : ""))}/";
                    var path = package.Add(folder + other, revision.FileName, GetContent(revision), revision.CreatedAt);
                    list.AppendJoin(',', ((string?[])[path, device.Format, device.Vendor, revision.Model ?? device.Model, device.Ident, revision.VendorRevision, revision.Language,
                        revision.Origin, options.Anonymous ? null : revision.Author, revision.CreatedAt.ToString("yyyy-MM-dd HH:mm"), options.Anonymous ? null : revision.Notes, .. TrustCells(detail.Trust[revision.Id]), revision.CommunityVersion, revision.CommunityBase]).Select(Csv)).Append("\r\n");
                    count++;
                }
            }
            AddSupporting(package, folder, Chosen(detail, options.Pictures, options.Documents).Where(a => !options.Anonymous || !Identity.IsNotes(a.Id)));
        }
        package.Add("", "contents.csv", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(list.ToString())], DateTimeOffset.UtcNow);
        return count;
    }

    private static List<Revision> Exported(DeviceDetail device, RevisionLine line, ExportOptions options)
    {
        if (options.AllRevisions) return line.Revisions;
        var chosen = options.Chosen.Count > 0 && device.Lines.Any(l => l.Revisions.Any(r => options.Chosen.Contains(r.Id)));
        return [.. line.Revisions.Where(r => chosen ? options.Chosen.Contains(r.Id) : r.Id == line.CurrentId)];
    }

    /// <summary>For the list of contents. What a person typed is marked, so that nobody takes it for something that the file says.</summary>
    private static string?[] TrustCells(FileTrust? trust)
    {
        return trust is null ? [null, null, null, null] : [trust.Label, trust.Signature is null or SignatureMarks.None ? null : trust.SignatureText, Text(trust.Bus), Text(trust.Firmware)];
        static string? Text(Compatibility c) => c.Typed is null ? c.Stated : c.Stated is null ? c.Typed + " (typed in)" : $"{c.Stated}; {c.Typed} (typed in)";
    }

    /// <summary>One file of a device together with the supporting files someone picked, for a download.</summary>
    public void ExportFile(string revisionId, IReadOnlyCollection<string> attachmentIds, Stream output)
    {
        var revision = GetRevision(revisionId);
        using var package = new Package(output);
        package.Add("", revision.FileName, GetContent(revision), revision.CreatedAt);
        AddSupporting(package, "", Chosen(GetDevice(revision.DeviceId), true, true).Where(a => attachmentIds.Contains(a.Id)));
    }

    /// <summary>Contents that are not on this computer are left out. Linked documents become shortcuts.</summary>
    private List<(string Path, Attachment Attachment)> AddSupporting(Package package, string folder, IEnumerable<Attachment> attachments)
    {
        var added = new List<(string, Attachment)>();
        foreach (var a in attachments)
        {
            if (a.Sha256 is not null) { if (Blobs.Exists(a.Sha256)) added.Add((package.Add(folder, a.FileName, Blobs.Read(a.Sha256), a.CreatedAt), a)); }
            else if (a.Kind == AttachmentKinds.Document && IsWebLink(a.Url))
            {
                var uri = new Uri(a.Url!.Trim());
                package.Add(folder, Safe(a.Caption ?? uri.Host) + ".url", Shortcut(uri), a.CreatedAt);
            }
        }
        return added;
    }

    /// <summary>The address is written in its escaped form, so that it cannot add lines of its own to the shortcut.</summary>
    private static byte[] Shortcut(Uri address) => Encoding.ASCII.GetBytes($"[InternetShortcut]\r\nURL={address.AbsoluteUri}\r\n");

    private static string DeviceFolder(Device device) =>
        $"{Safe(device.Vendor ?? "Unknown vendor")}/{Safe(string.Join(' ', new[] { device.Model, device.Ident }.Where(v => v is not null)) is { Length: > 0 } n ? n : device.Format)}/";

    /// <summary>A zip in which files with the same name and folder are kept apart, as their names matter to engineering tools.</summary>
    private sealed class Package(Stream output) : IDisposable
    {
        private readonly ZipArchive _zip = new(output, ZipArchiveMode.Create, leaveOpen: true);
        private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
        public void Dispose() => _zip.Dispose();

        public string Add(string folder, string name, byte[] data, DateTimeOffset time)
        {
            name = Safe(name);
            var path = folder + name;
            for (var i = 2; !_used.Add(path); i++) path = $"{folder}{i}/{name}";
            var entry = _zip.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = time.Year is >= 1980 and < 2107 ? time : DateTimeOffset.UtcNow;
            using var stream = entry.Open();
            stream.Write(data);
            return path;
        }
    }

    public static string Safe(string name)
    {
        var cleaned = new string([.. name.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c)]).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "_" : cleaned.Length > 100 ? cleaned[..100].Trim() : cleaned;
    }

    private static string Csv(string? value)
    {
        value ??= "";
        // Stops Excel from running text that looks like a formula.
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
