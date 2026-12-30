using System.Security.Cryptography;
using System.Text.Json;
using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Storage;

public sealed record MirrorOptions
{
    public bool Enabled { get; init; }
    /// <summary>Device files and pictures directly in their folder, which suits tools that import one folder. Documents always get a folder per device.</summary>
    public bool Flat { get; init; } = true;
    /// <summary>The destination of each type. A type without one is not mirrored.</summary>
    public Dictionary<string, string> Folders { get; init; } = [];
}

/// <param name="Files">Files in the mirror that are up to date.</param>
/// <param name="Problems">What was left alone or could not be done, in words for the user.</param>
public sealed record MirrorReport(int Files, int Written, int Removed, List<string> Problems);

/// <summary>
/// Copies the files that are kept offline to ordinary folders under their own names. The library stays the master copy: nothing is
/// read back. A list of what was written makes sure that only the mirror's own, unchanged files are ever replaced or removed.
/// </summary>
public sealed class Mirror(Repository repository, string listFile)
{
    public const string Documents = "documents", Pictures = "pictures";

    /// <summary>Everything that can have a destination.</summary>
    public static readonly IReadOnlyList<(string Type, string Description)> Types = [.. FormatCodes.All, (Documents, "Manuals and documents"), (Pictures, "Pictures")];

    /// <param name="Before">The contents that are being replaced. Both count as the mirror's own until the writing is done.</param>
    private sealed record Entry(string Path, string Root, string Type, List<string> Keys, string Sha256, string? Before = null, long Size = -1, DateTime Time = default)
    {
        public bool Wrote(string sha) => sha == Sha256 || sha == Before;
    }
    private sealed record Written(string LibraryId, List<Entry> Files);
    private sealed record Target(string Root, string Folder, string Name, string Sha256, List<MirrorItem> Items);

    public MirrorReport Update(MirrorOptions options, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var roots = new Dictionary<string, string>();
        foreach (var group in options.Folders.Where(f => Path.IsPathFullyQualified(f.Value) && Types.Any(t => t.Type == f.Key)).GroupBy(f => Full(f.Value)))
            // Not made again if it is gone: it may be on a drive or a network share that is not connected now.
            if (Directory.Exists(group.Key)) foreach (var (type, _) in group) roots[type] = group.Key;
            else problems.Add($"The folder {group.Key} cannot be reached, so nothing was changed there.");

        var list = Load();
        var items = repository.GetMirrorItems().Where(i => roots.ContainsKey(i.Type)).ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The copy from before stays until the newer contents have arrived.
        var waiting = items.Where(i => !i.Present).Select(i => i.Key).ToHashSet();
        used.UnionWith(list.Values.Where(e => e.Keys.Any(waiting.Contains)).Select(e => e.Path));

        var plan = Assign(items.Where(i => i.Present), roots, options.Flat, list, used);

        int files = 0, written = 0, removed = 0;
        var write = new List<(string Path, Target Target, string? Replaces)>();
        foreach (var (path, target) in plan)
        {
            ct.ThrowIfCancellationRequested();
            Try(path, () =>
            {
                var entry = list.GetValueOrDefault(path);
                var file = new FileInfo(path);
                if (!file.Exists) { write.Add((path, target, null)); return; }
                var current = entry is { Before: null } && entry.Size == file.Length && entry.Time == file.LastWriteTimeUtc ? entry.Sha256 : Hash(path);
                if (current == target.Sha256)
                {
                    // An equal file that someone else put there is as good, but it is not the mirror's to change later.
                    if (entry is not null && entry.Wrote(current)) list[path] = NewEntry(path, target);
                    files++;
                }
                else if (entry is null) problems.Add($"{path} was not replaced, because the mirror did not write it.");
                else if (entry.Wrote(current)) write.Add((path, target, current));
                else problems.Add($"{path} was changed in the folder, so it was left as it is. Move or rename it to get the library's version.");
            });
        }

        // Only below the folders that are in use now. Files in a folder that was given up stay there.
        foreach (var entry in list.Values.Where(e => !used.Contains(e.Path) && roots.GetValueOrDefault(e.Type) == e.Root).ToList())
        {
            ct.ThrowIfCancellationRequested();
            Try(entry.Path, () =>
            {
                if (File.Exists(entry.Path))
                {
                    if (entry.Wrote(Hash(entry.Path))) { File.Delete(entry.Path); removed++; RemoveEmptyFolders(entry); }
                    else problems.Add($"{entry.Path} no longer belongs in the mirror, but it was changed in the folder, so it was kept.");
                }
                list.Remove(entry.Path);
            });
        }

        // Written down first, so that the files are still known as the mirror's own if the app stops half way.
        foreach (var (path, target, replaces) in write)
            list[path] = NewEntry(path, target) with { Before = replaces, Size = -1 };
        Save(list);
        try
        {
            foreach (var (path, target, replaces) in write)
            {
                ct.ThrowIfCancellationRequested();
                Try(path, () =>
                {
                    byte[] data;
                    try { data = target.Items[0].Read(); }
                    catch (NotFoundException) { return; /* Taken off this computer in the meantime. The next update sorts it out. */ }
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
                    try { File.WriteAllBytes(temporary, data); File.Move(temporary, path, replaces is not null); }
                    finally { File.Delete(temporary); }
                    list[path] = NewEntry(path, target);
                    files++; written++;
                });
            }
        }
        finally { Save(list); }
        return new MirrorReport(files, written, removed, problems);

        void Try(string path, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{path}: {ex.Message}"); }
        }
    }

    /// <summary>Gives each file its place. A file keeps the place it has, and files that share a name go into numbered folders, as in an export.</summary>
    private static List<(string, Target)> Assign(IEnumerable<MirrorItem> items, Dictionary<string, string> roots, bool flat, Dictionary<string, Entry> list, HashSet<string> used)
    {
        // Devices that share one file need it only once in a folder.
        var targets = items.Select(i => (Item: i, Root: roots[i.Type], Folder: flat && i.Type != Documents ? "" : string.Join(Path.DirectorySeparatorChar, i.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(n => Clean(n))), Name: Clean(i.Name)))
            .GroupBy(t => (t.Root, Folder: t.Folder.ToLowerInvariant(), Name: t.Name.ToLowerInvariant(), t.Item.Sha256))
            .Select(g => new Target(g.Key.Root, g.First().Folder, g.First().Name, g.Key.Sha256, [.. g.Select(t => t.Item).OrderBy(i => i.Key, StringComparer.Ordinal)]))
            .OrderBy(t => t.Items[0].Key, StringComparer.Ordinal).ToList();
        var places = list.Values.SelectMany(e => e.Keys.Select(k => (k, e))).ToLookup(p => p.k, p => p.e);
        var result = new List<(string, Target)>();
        var open = new List<Target>();
        foreach (var target in targets)
        {
            var place = target.Items.SelectMany(i => places[i.Key]).FirstOrDefault(e => IsPlace(e.Path, target) && !used.Contains(e.Path));
            if (place is null) open.Add(target);
            else { used.Add(place.Path); result.Add((place.Path, target)); }
        }
        foreach (var target in open)
        {
            var number = 1;
            while (!used.Add(Place(target, number))) number++;
            result.Add((Place(target, number), target));
        }
        return result;
    }

    private static string Place(Target t, int number) => number == 1 ? Path.Combine(t.Root, t.Folder, t.Name) : Path.Combine(t.Root, t.Folder, number.ToString(), t.Name);

    private static bool IsPlace(string path, Target t)
    {
        if (Same(path, Place(t, 1))) return true;
        return int.TryParse(Path.GetFileName(Path.GetDirectoryName(path)), out var number) && number > 1 && Same(path, Place(t, number));
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A name that Windows accepts as it is. Names come from other people's files, so they cannot be trusted.</summary>
    private static string Clean(string name)
    {
        var extension = Path.GetExtension(name);
        // Keeps the extension of a very long name, because tools go by it.
        if (name.Length > 100 && extension.Length is > 0 and < 12) name = name[..(100 - extension.Length)] + extension;
        name = Repository.Safe(name).TrimEnd(' ', '.');
        if (name.Length == 0) return "_";
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]);
        return reserved ? "_" + name : name;
    }

    private static string Full(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    private static Entry NewEntry(string path, Target t)
    {
        var file = new FileInfo(path);
        return new Entry(path, t.Root, t.Items[0].Type, [.. t.Items.Select(i => i.Key)], t.Sha256, null, file.Exists ? file.Length : -1, file.Exists ? file.LastWriteTimeUtc : default);
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void RemoveEmptyFolders(Entry entry)
    {
        for (var folder = Path.GetDirectoryName(entry.Path)!; folder.Length > entry.Root.Length && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!)
            Directory.Delete(folder);
    }

    // ---------------------------------------------------------------- the list of what was written

    private Dictionary<string, Entry> Load()
    {
        var list = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // With another library, the files of the earlier one are treated like anyone else's.
            if (File.Exists(listFile) && JsonSerializer.Deserialize<Written>(File.ReadAllText(listFile)) is { } known && known.LibraryId == repository.LibraryId)
                foreach (var entry in known.Files) list[entry.Path] = entry;
        }
        catch (JsonException) { /* Damaged, so nothing counts as the mirror's own and nothing is replaced. */ }
        return list;
    }

    private void Save(Dictionary<string, Entry> list)
    {
        var temporary = listFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new Written(repository.LibraryId, [.. list.Values])));
        File.Move(temporary, listFile, true);
    }
}
