using System.Text;
using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Storage;

/// <summary>A file that is kept offline and so belongs in the mirror.</summary>
/// <param name="Key">Stays the same when a newer revision replaces the contents.</param>
/// <param name="Type">A code from <see cref="FormatCodes"/>, or <see cref="Mirror.Documents"/> or <see cref="Mirror.Pictures"/>.</param>
/// <param name="Present">False if the contents have not been fetched yet.</param>
public sealed record MirrorItem(string Key, string Type, string Folder, string Name, string Sha256, bool Present, Func<byte[]> Read);

public sealed partial class Repository
{
    /// <summary>
    /// The current files, pictures and documents that are kept offline, by the same rules as <see cref="Wanted"/>. Older revisions
    /// share their name with the current one, and files that belong only to a project have no type, so neither is included.
    /// </summary>
    public List<MirrorItem> GetMirrorItems()
    {
        var mode = OfflineMode;
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        var kept = Query(db, tx, "SELECT * FROM offline", r => (Id: r.GetString(0), Choice: new OfflineChoice(Number(r, "pictures") != 0, Number(r, "documents") != 0))).ToDictionary(o => o.Id, o => o.Choice);
        var inProjects = Query(db, tx, "SELECT i.device_id, i.project_id, i.sha256 FROM project_items i JOIN projects j ON j.id = i.project_id WHERE i.device_id IS NOT NULL AND i.deleted = 0 AND j.deleted = 0",
            r => (Device: r.GetString(0), Project: r.GetString(1), Sha: r.GetString(2))).Where(i => kept.ContainsKey(i.Project)).ToLookup(i => i.Device);
        var revisions = Query(db, tx, "SELECT * FROM revisions", ReadRevision).ToLookup(r => r.DeviceId);
        var attachments = Query(db, tx, "SELECT * FROM pictures WHERE deleted = 0", ReadAttachment).ToLookup(a => a.DeviceId);

        var items = new List<MirrorItem>();
        foreach (var device in Query(db, tx, $"SELECT * FROM devices WHERE deleted = 0 AND format <> '{FormatCodes.LinkTemplate}'", ReadDevice))
        {
            var own = kept.GetValueOrDefault(device.Id);
            var projects = inProjects[device.Id].ToList();
            if (mode == OfflineMode.Chosen && own is null && projects.Count == 0) continue;
            var folder = DeviceFolder(device);

            foreach (var line in BuildLines([.. revisions[device.Id]]))
            {
                var current = line.Revisions.First(r => r.Id == line.CurrentId);
                if (mode != OfflineMode.Chosen || own is not null || projects.Any(p => p.Sha == current.Sha256))
                    items.Add(Stored($"{device.Id}|{line.Variant.ToLowerInvariant()}|{line.Language}", device.Format, folder, current.FileName, current.Sha256));
            }

            var choices = projects.Select(p => kept[p.Project]).Append(own).OfType<OfflineChoice>().ToList();
            foreach (var a in attachments[device.Id])
            {
                var picture = a.Kind == AttachmentKinds.Picture;
                if (mode != OfflineMode.Everything && !choices.Any(c => picture ? c.Pictures : c.Documents)) continue;
                if (a.Sha256 is not null) items.Add(Stored(a.Id, picture ? Mirror.Pictures : Mirror.Documents, folder, a.FileName, a.Sha256));
                else if (!picture && IsWebLink(a.Url))
                {
                    var uri = new Uri(a.Url!.Trim());
                    var data = Shortcut(uri);
                    items.Add(new MirrorItem(a.Id, Mirror.Documents, folder, (a.Caption ?? uri.Host) + ".url", Identity.Sha256(data), true, () => data));
                }
            }
        }
        return items;

        MirrorItem Stored(string key, string type, string folder, string name, string sha) => new(key, type, folder, name, sha, BlobStore.IsValidName(sha) && Blobs.Exists(sha), () => Blobs.Read(sha));
    }
}
