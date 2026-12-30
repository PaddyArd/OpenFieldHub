using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DeviceRepo.Updater;

/// <summary>
/// Backups in the form that the server guide describes: a .tar.gz of the whole data folder. The server must not run
/// meanwhile, for a complete copy, and so that nobody can put links in the way.
/// </summary>
public static partial class Backup
{
    private static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
    private static readonly EnumerationOptions WithoutLinks = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

    [GeneratedRegex(@"\Abefore-[\d.]+-\d{8}-\d{6}\.tar\.gz\z")] private static partial Regex Pattern();
    public static string NameFor(string version) => $"before-{version}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.tar.gz";

    public static long SizeOf(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", WithoutLinks).Sum(f => f.Length);

    public static void Make(string data, string file)
    {
        var part = file + ".part";
        var count = 0;
        try
        {
            using (var output = new FileStream(part, FileMode.Create))
            {
                // It holds password hashes.
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(part, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
                using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
                {
                    tar.WriteEntry(data, "./"); count++;
                    foreach (var path in Directory.EnumerateFileSystemEntries(data, "*", WithoutLinks).Order(StringComparer.Ordinal))
                    {
                        tar.WriteEntry(path, "./" + Path.GetRelativePath(data, path).Replace('\\', '/') + (Directory.Exists(path) ? "/" : "")); count++;
                    }
                }
                output.Flush(flushToDisk: true);
            }
            // A backup that cannot be read is worse than none, because the update would go on.
            var found = 0;
            Read(part, entry => { entry.DataStream?.CopyTo(Stream.Null); found++; });
            if (found != count) throw new InvalidDataException("The backup is not complete.");
            File.Move(part, file);
        }
        finally { File.Delete(part); }
    }

    /// <summary>
    /// Puts the data folder back to exactly what the backup holds. Each file is written beside the old one first, and what does not
    /// belong is removed at the end, so this can be broken off and started again.
    /// </summary>
    public static void Restore(string file, string data)
    {
        foreach (var link in new DirectoryInfo(data).EnumerateFileSystemInfos("*", Everything).Where(i => i.LinkTarget is not null).ToList()) link.Delete();
        var keep = new HashSet<string>(StringComparer.Ordinal);
        Read(file, entry =>
        {
            var name = entry.Name.TrimEnd('/');
            if (name.StartsWith("./")) name = name[2..];
            if (name is "" or ".") { Rights(data, entry); return; }
            var path = Path.GetFullPath(Path.Combine(data, name));
            if (!path.StartsWith(Path.GetFullPath(data) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException("The backup has a file outside the data folder.");
            keep.Add(path);
            if (entry.EntryType == TarEntryType.Directory)
            {
                if (File.Exists(path)) File.Delete(path);
                Directory.CreateDirectory(path); Rights(path, entry); return;
            }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) return;
            if (Directory.Exists(path)) Directory.Delete(path, true);
            var part = path + ".restoring";
            File.Delete(part);
            using (var output = new FileStream(part, FileMode.CreateNew)) entry.DataStream?.CopyTo(output);
            Rights(part, entry);
            File.SetLastWriteTimeUtc(part, entry.ModificationTime.UtcDateTime);
            File.Move(part, path, overwrite: true);
        });
        foreach (var path in Directory.EnumerateFiles(data, "*", Everything).Where(p => !keep.Contains(p)).ToList()) File.Delete(path);
        foreach (var path in Directory.EnumerateDirectories(data, "*", Everything).Where(p => !keep.Contains(p)).OrderByDescending(p => p.Length).ToList()) Directory.Delete(path);
    }

    /// <summary>Removes all but the newest backups that were made here.</summary>
    public static void Prune(string folder, int keep)
    {
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles().Where(f => Pattern().IsMatch(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc).Skip(Math.Max(1, keep)).ToList()) old.Delete();
    }

    private static void Read(string file, Action<TarEntry> each)
    {
        using var stream = File.OpenRead(file);
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry) each(entry);
    }

    private static void Rights(string path, TarEntry entry)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, entry.Mode);
        if (Chown(path, entry.Uid, entry.Gid) != 0) throw new IOException($"The owner of {path} could not be set (error {Marshal.GetLastPInvokeError()}).");
    }

    [LibraryImport("libc", EntryPoint = "chown", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Chown(string path, int owner, int group);
}
