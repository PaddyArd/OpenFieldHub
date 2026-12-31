using System.Text.RegularExpressions;

namespace DeviceRepo.Core.Storage;

/// <summary>File contents, stored once per distinct content and named after their SHA-256.</summary>
public sealed partial class BlobStore
{
    private readonly string _root;

    /// <summary>New contents are refused if less than this would stay free on the disk. The server sets it, so that nobody can fill its disk.</summary>
    public long KeepFree { get; set; }

    public BlobStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
    }

    /// <summary>Whether <see cref="KeepFree"/> would still be free after this many more bytes.</summary>
    public bool HasRoom(long more = 0) => KeepFree <= 0 || new DriveInfo(Path.GetFullPath(_root)).AvailableFreeSpace - more >= KeepFree;

    public string Save(byte[] data)
    {
        var sha = Identity.Sha256(data);
        var path = PathOf(sha);
        if (File.Exists(path)) return sha;
        if (!HasRoom(data.LongLength))
            throw new DeviceRepoException("The server is running out of disk space, so it takes no new files. Tell an administrator.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write under another name first, so that a crash cannot leave half a file under a valid name.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temporary, data);
        try { File.Move(temporary, path); }
        catch (IOException) when (File.Exists(path)) { File.Delete(temporary); }
        return sha;
    }

    public bool Exists(string sha) => File.Exists(PathOf(sha));

    public byte[] Read(string sha)
    {
        var path = PathOf(sha);
        return File.Exists(path) ? File.ReadAllBytes(path)
            : throw new NotFoundException("This file is not on this computer. Connect to the server to fetch it.");
    }

    /// <summary>Where the contents are, to send them without having all of them in memory. They may only be read.</summary>
    public string Find(string sha) => PathOf(sha) is var path && File.Exists(path) ? Path.GetFullPath(path) : throw new NotFoundException("That file is not on the server.");

    /// <summary>The first bytes, enough to tell what kind of file it is.</summary>
    public byte[] ReadStart(string sha)
    {
        using var file = File.OpenRead(Find(sha));
        var start = new byte[Math.Min(1024, file.Length)];
        file.ReadExactly(start);
        return start;
    }

    public long Length(string sha) => new FileInfo(PathOf(sha)) is { Exists: true } file ? file.Length : 0;

    /// <summary>Returns the bytes that were freed.</summary>
    internal long Delete(string sha)
    {
        var length = Length(sha);
        try { File.Delete(PathOf(sha)); return length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; /* In use, so it stays for now. */ }
    }

    /// <summary>Everything that is stored here.</summary>
    internal List<string> All() => [.. new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).Select(f => f.Name).Where(IsValidName)];

    public long TotalSize() => new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    public static bool IsValidName(string? sha) => sha is not null && Sha().IsMatch(sha);

    private string PathOf(string sha) =>
        IsValidName(sha) ? Path.Combine(_root, sha[..2], sha) : throw new DeviceRepoException("Invalid file reference.");

    [GeneratedRegex("^[0-9a-f]{64}$")] private static partial Regex Sha();
}
