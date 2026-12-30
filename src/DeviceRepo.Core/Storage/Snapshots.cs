using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DeviceRepo.Core.Updates;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <param name="Folder">Where the snapshots go, best on another disk.</param>
/// <param name="Place">What the administrator set as the folder, to notice when that changes. Empty for the Docker volume beside the library.</param>
public sealed record SnapshotOptions(string Data, string Folder, string Place = "", int Daily = 14, int Weekly = 8, int Monthly = 12);

/// <summary>The file snapshot.json, which completes a snapshot.</summary>
/// <param name="Missing">Contents that the server itself did not have any more.</param>
public sealed record SnapshotInfo(string Version, string LibraryId, DateTimeOffset At, int Devices, int Files, long Bytes, int Missing, Dictionary<string, string> Checksums);

/// <summary>How the snapshots are going. Kept in the data folder, where the web page of the server finds it.</summary>
public sealed record SnapshotStatus
{
    public string Place { get; init; } = "";
    /// <summary>The mark in the folder, so that an empty folder is not taken for it when the network share is away.</summary>
    public string? Mark { get; init; }
    public DateTimeOffset? LastGood { get; init; }
    public DateTimeOffset? LastTry { get; init; }
    public DateTimeOffset? LastCheck { get; init; }
    public string? Error { get; init; }
    public string? Warning { get; init; }
    public string? Newest { get; init; }
    public DateTimeOffset? Oldest { get; init; }
    public int Count { get; init; }
    public int Files { get; init; }
    public long Bytes { get; init; }
}

public sealed record RestoreReport(string Name, SnapshotInfo Info, string? Before, bool AccountsRestored, List<string> UsersNow, List<string> UsersInSnapshot, int Incomplete);

/// <summary>
/// Copies of the server's library that are made while it runs. Every snapshot has its own copy of the databases, and all of them share the
/// file contents, which never change. The server itself takes no part and cannot reach the snapshots.
/// </summary>
public sealed partial class Snapshots(SnapshotOptions options, string version, Action<string> log)
{
    private const string Library = "library.db", Accounts = "accounts.db", Info = "snapshot.json", List = "files.txt", MarkFile = "device-file-repository.json";
    private const string Before = "library-before-restore-", Restoring = "library.restoring";
    private sealed record Mark(string Id, string LibraryId);

    [GeneratedRegex(@"\A\d{4}-\d\d-\d\d_\d{6}\z")] private static partial Regex Pattern();
    private string Files => Path.Combine(options.Folder, "files");
    private string StatusFile => StatusIn(options.Data);
    public static string StatusIn(string data) => Path.Combine(data, "snapshots.json");
    public SnapshotStatus Status => UpdateFiles.Read<SnapshotStatus>(StatusFile) ?? new();

    /// <summary>Whether the server has started here before. Both containers start at the same time.</summary>
    public bool HasLibrary => File.Exists(Path.Combine(options.Data, "library", Library)) && File.Exists(Path.Combine(options.Data, Accounts));

    /// <summary>The finished snapshots, the newest first.</summary>
    public List<(string Name, SnapshotInfo Info)> All() => !Directory.Exists(options.Folder) ? [] :
        [.. Names().Select(n => (Name: n, Info: UpdateFiles.Read<SnapshotInfo>(Path.Combine(options.Folder, n, Info))!)).Where(s => s.Info is not null)];
    private List<string> Names() => [.. new DirectoryInfo(options.Folder).EnumerateDirectories().Select(d => d.Name).Where(n => Pattern().IsMatch(n)).OrderDescending(StringComparer.Ordinal)];

    // ---------------------------------------------------------------- making one

    /// <summary>Whether the next snapshot is due. After a failure it is tried again every hour.</summary>
    public static bool IsDue(SnapshotStatus status, DateTimeOffset now, TimeOnly at, TimeSpan? retry = null)
    {
        var due = new DateTimeOffset(now.Date + at.ToTimeSpan(), now.Offset);
        if (due > now) due = due.AddDays(-1);
        if (status.LastGood >= due) return false;
        return status.LastTry is not { } tried || tried < due || now - tried >= (retry ?? TimeSpan.FromHours(1));
    }

    /// <summary>Makes a snapshot and removes those that are too old. What goes wrong is in the status too.</summary>
    /// <param name="newFolder">Take the folder as it is, although it is not the one of the last time.</param>
    public string Make(DateTimeOffset now, bool newFolder = false)
    {
        var status = Status;
        try
        {
            if (!HasLibrary) throw new DeviceRepoException("There is no library yet. Start the server first.");
            Directory.CreateDirectory(options.Folder);
            using var alone = Lock(Path.Combine(options.Folder, ".lock")) ?? throw new DeviceRepoException("Another snapshot or a restore is running.");
            // Another version of the program would not know which contents belong to this library.
            var schema = Convert.ToInt32(Read(Path.Combine(options.Data, "library", Library), "PRAGMA user_version")[0]);
            if (schema > Repository.SchemaVersion) throw new DeviceRepoException("The server is newer than the container that makes the snapshots. Run \"docker compose up -d\" to renew it.");
            if (schema < Repository.SchemaVersion) throw new DeviceRepoException("The server has not started with this version yet, so the library is still the old one.");
            var libraryId = (string)Read(Path.Combine(options.Data, "library", Library), "SELECT value FROM meta WHERE key = 'library_id'")[0];
            var mark = CheckFolder(status, libraryId, newFolder);
            foreach (var part in Directory.EnumerateDirectories(options.Folder, "*.part")) Directory.Delete(part, true);

            // Before the copy, so that contents that turn out to be damaged are fetched again.
            var monthly = status.LastCheck is not { } last || last.UtcDateTime.Month != now.UtcDateTime.Month || last.UtcDateTime.Year != now.UtcDateTime.Year;
            var damaged = monthly ? RemoveDamaged() : 0;

            var name = now.UtcDateTime.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
            if (Directory.Exists(Path.Combine(options.Folder, name))) throw new DeviceRepoException("There is a snapshot of this second already.");
            var info = Copy(name, libraryId, now);
            Prune(now);
            var all = All();
            string? warning = info.Missing > 0 ? $"{info.Missing} files that belong to the library are missing on the server or damaged there, so they are not in the snapshot." : null;
            if (damaged > 0) warning = $"{damaged} files in the snapshot folder were damaged and were removed. Those that the server still has were copied again. Check the disk of the snapshots. {warning}".Trim();
            Save(new SnapshotStatus
            {
                Place = options.Place, Mark = mark, LastGood = now, LastTry = now, LastCheck = monthly ? now : status.LastCheck, Warning = warning,
                Newest = name, Oldest = all[^1].Info.At, Count = all.Count, Files = info.Files, Bytes = info.Bytes,
            });
            if (warning is not null) log(warning);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or DeviceRepoException)
        {
            var text = ex is UnauthorizedAccessException ? $"The server may not write to the snapshot folder. {(status.Mark is not null && status.Place == options.Place ? "It could before, so the disk or network share may not be connected." : "The server guide says how to allow it.")} {ex.Message}" : ex.Message;
            // A place that never worked has no mark yet.
            Save(status with { LastTry = now, Error = text, Place = options.Place, Mark = status.Place == options.Place ? status.Mark : null });
            throw new DeviceRepoException(text);
        }
    }

    private void Save(SnapshotStatus status) => UpdateFiles.Write(StatusFile, status);

    private string CheckFolder(SnapshotStatus status, string libraryId, bool newFolder)
    {
        var file = Path.Combine(options.Folder, MarkFile);
        if (UpdateFiles.Read<Mark>(file) is { } mark)
        {
            if (mark.LibraryId != libraryId) throw new DeviceRepoException("The snapshot folder belongs to another library. Choose an empty folder.");
            return mark.Id;
        }
        if (File.Exists(file) || Names().Count > 0) throw new DeviceRepoException($"The snapshot folder holds snapshots, but its file {MarkFile} cannot be read.");
        if (status.Mark is not null && status.Place == options.Place && !newFolder)
            throw new DeviceRepoException("The snapshot folder is empty, although there were snapshots in it. The disk or network share may not be connected. If the folder is new on purpose, run \"docker compose run --rm snapshots snapshot --new-folder\".");
        mark = new Mark(Identity.New(), libraryId);
        UpdateFiles.Write(file, mark);
        return mark.Id;
    }

    private SnapshotInfo Copy(string name, string libraryId, DateTimeOffset now)
    {
        // Databases are made on this computer first, because SQLite needs locks that network shares often do not have.
        var work = Directory.CreateTempSubdirectory("device-repo-snapshot-").FullName;
        var part = Path.Combine(options.Folder, name + ".part");
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                foreach (var file in Directory.EnumerateFiles(work)) File.Delete(file);
                CopyDatabases(work);
                var library = Path.Combine(work, Library);
                var needed = Contents(library, Repository.NeededContents);
                if (Read(library, "SELECT name FROM sqlite_master WHERE name = 'submissions'").Count > 0) needed.UnionWith(Contents(library, Repository.SubmittedContents));
                // The databases come first and the contents after them. The other way round, the newest contents would be missing.
                var missing = CopyContents(needed);
                // The daily cleaning may have removed something in between. A new copy of the database does not name it any more.
                if (missing.Count > 0 && attempt < 3) { log($"{missing.Count} files were gone or damaged when they were to be copied, so the snapshot starts again."); continue; }

                foreach (var gone in missing) needed.Remove(gone);
                File.WriteAllLines(Path.Combine(work, List), needed.Order(StringComparer.Ordinal));
                var info = new SnapshotInfo(version, libraryId, now, Convert.ToInt32(Read(library, "SELECT COUNT(*) FROM devices WHERE deleted = 0")[0]), needed.Count,
                    needed.Sum(s => new FileInfo(PathOf(Files, s)).Length), missing.Count, new[] { Library, Accounts, List }.ToDictionary(f => f, f => Sha(Path.Combine(work, f))));
                Private(Directory.CreateDirectory(part).FullName);
                foreach (var (file, sha) in info.Checksums)
                {
                    CopyFile(Path.Combine(work, file), Path.Combine(part, file));
                    if (Sha(Path.Combine(part, file)) != sha) throw new IOException($"{file} did not arrive whole in the snapshot folder.");
                }
                UpdateFiles.Write(Path.Combine(part, Info), info);
                Directory.Move(part, Path.Combine(options.Folder, name));
                return info;
            }
        }
        finally { Directory.Delete(work, true); }
    }

    private void CopyDatabases(string to)
    {
        foreach (var (from, file) in new[] { (Path.Combine(options.Data, "library", Library), Library), (Path.Combine(options.Data, Accounts), Accounts) })
        {
            using var db = Open(from);
            Run(db, "VACUUM INTO $to", ("$to", Path.Combine(to, file)));
        }
        using (var library = Open(Path.Combine(to, Library)))
            // The server was running, so its run is in the copy. After a restore the apps would think that this is the same server as
            // before, and never hear of what they have missed. Without any run, all of them notice.
            Run(library, "PRAGMA secure_delete = ON; DELETE FROM meta WHERE key LIKE 'run:%'");
        // Whoever was signed out since then must not be signed in again by a restore.
        using var accounts = Open(Path.Combine(to, Accounts));
        Run(accounts, "PRAGMA secure_delete = ON; DELETE FROM sessions");
        // Snapshots are kept for long, and those who are declined or never finish signing up must not stay in them. An older database does not have these tables yet.
        foreach (var table in new[] { "pending", "waiting" })
            if (HasTable(accounts, table)) Run(accounts, $"PRAGMA secure_delete = ON; DELETE FROM {table}");
    }

    private static bool HasTable(SqliteConnection db, string name)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $n";
        c.Parameters.AddWithValue("$n", name);
        return c.ExecuteScalar() is not null;
    }

    /// <summary>Adds what is not in the folder yet. Returns what the server does not have, or only has damaged.</summary>
    private List<string> CopyContents(HashSet<string> needed)
    {
        var blobs = Path.Combine(options.Data, "library", "blobs");
        var missing = new List<string>();
        var add = new List<FileInfo>();
        foreach (var sha in needed)
        {
            var (from, to) = (new FileInfo(PathOf(blobs, sha)), new FileInfo(PathOf(Files, sha)));
            if (to.Exists && (!from.Exists || from.Length == to.Length)) continue;
            if (from.Exists) add.Add(from); else missing.Add(sha);
        }
        var need = add.Sum(f => f.Length) + 100_000_000;
        if (new DriveInfo(Path.GetFullPath(options.Folder)).AvailableFreeSpace is var free && free < need)
            throw new DeviceRepoException($"There is not enough free space in the snapshot folder. {need / 1_000_000:N0} MB are needed and {free / 1_000_000:N0} MB are free.");
        foreach (var from in add) if (!CopyContent(from.FullName, PathOf(Files, from.Name), from.Name)) missing.Add(from.Name);
        return missing;
    }

    /// <summary>False if the file is gone or is not what its name says.</summary>
    private static bool CopyContent(string from, string to, string sha)
    {
        var part = to + ".part";
        try
        {
            Private(Directory.CreateDirectory(Path.GetDirectoryName(to)!).FullName);
            try { CopyFile(from, part); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
            if (Sha(part) != sha) return false;
            File.Move(part, to, overwrite: true);
            return true;
        }
        finally { File.Delete(part); }
    }

    private int RemoveDamaged()
    {
        if (!Directory.Exists(Files)) return 0;
        var damaged = new DirectoryInfo(Files).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => BlobStore.IsValidName(f.Name) && Sha(f.FullName) != f.Name).ToList();
        foreach (var file in damaged) { log($"{file.Name} is damaged in the snapshot folder."); file.Delete(); }
        return damaged.Count;
    }

    // ---------------------------------------------------------------- removing old ones

    /// <summary>The newest snapshot of each of the last days, weeks and months that have one. Weeks begin on Monday, as day 0 was one.</summary>
    public static HashSet<string> ToKeep(IEnumerable<string> names, int daily, int weekly, int monthly)
    {
        var all = names.OrderDescending(StringComparer.Ordinal).Select(n => (Name: n, Day: DateOnly.ParseExact(n[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture))).ToList();
        IEnumerable<string> Newest(Func<DateOnly, int> group, int count) => all.GroupBy(s => group(s.Day)).Take(count).Select(g => g.First().Name);
        return [.. Newest(d => d.DayNumber, Math.Max(1, daily)), .. Newest(d => d.DayNumber / 7, weekly), .. Newest(d => d.Year * 12 + d.Month, monthly)];
    }

    private void Prune(DateTimeOffset now)
    {
        Directory.CreateDirectory(Files);
        // Without its information it was being removed when that was broken off.
        foreach (var half in Names().Where(n => !File.Exists(Path.Combine(options.Folder, n, Info)))) Directory.Delete(Path.Combine(options.Folder, half), true);
        var names = Names();
        var keep = ToKeep(names, options.Daily, options.Weekly, options.Monthly);
        // One that was made by hand must not take the place of the one from the night before.
        var recent = (now.UtcDateTime - TimeSpan.FromDays(2)).ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        keep.UnionWith(names.Where(n => string.CompareOrdinal(n, recent) > 0));
        // The information goes first, so that a snapshot that is only half removed does not count as one.
        foreach (var old in names.Where(n => !keep.Contains(n))) { File.Delete(Path.Combine(options.Folder, old, Info)); Directory.Delete(Path.Combine(options.Folder, old), true); }
        var used = new HashSet<string>();
        foreach (var name in keep)
        {
            // Without its list nobody knows what a snapshot needs, so nothing is removed.
            var list = Path.Combine(options.Folder, name, List);
            if (UpdateFiles.Read<SnapshotInfo>(Path.Combine(options.Folder, name, Info)) is not { } info || !File.Exists(list) || Sha(list) != info.Checksums[List])
            {
                log($"The snapshot {name} is damaged, so no files are removed from the snapshot folder.");
                return;
            }
            used.UnionWith(File.ReadLines(list));
        }
        foreach (var file in new DirectoryInfo(Files).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => !used.Contains(f.Name)).ToList()) file.Delete();
    }

    // ---------------------------------------------------------------- restoring

    /// <summary>
    /// Puts the library back to a snapshot. The server must not run. The library of before stays beside it. Users and the certificate
    /// stay as they are, unless the users cannot be read or <paramref name="withAccounts"/> is set.
    /// </summary>
    /// <param name="incomplete">Go on although some contents are missing.</param>
    public RestoreReport Restore(string name, DateTimeOffset now, bool withAccounts = false, bool incomplete = false)
    {
        if (name == "latest") name = All() is [var newest, ..] ? newest.Name : throw new DeviceRepoException("There are no snapshots.");
        var folder = Path.Combine(options.Folder, name);
        if (!Pattern().IsMatch(name) || !Directory.Exists(folder)) throw new DeviceRepoException($"There is no snapshot {name}. Run \"restore\" without a name to see them.");
        Directory.CreateDirectory(options.Data);
        using var stopped = HoldData(options.Data) ?? throw new DeviceRepoException("The server is running. Stop it first with \"docker compose stop server\".");
        using var alone = Lock(Path.Combine(options.Folder, ".lock")) ?? throw new DeviceRepoException("A snapshot is being made. Try again when it is finished.");

        log("Checking the snapshot.");
        var info = UpdateFiles.Read<SnapshotInfo>(Path.Combine(folder, Info)) ?? throw new DeviceRepoException("This snapshot is damaged. Choose another one.");
        foreach (var (file, sha) in info.Checksums)
            if (!File.Exists(Path.Combine(folder, file)) || Sha(Path.Combine(folder, file)) != sha) throw new DeviceRepoException($"The file {file} of this snapshot is damaged. Choose another one.");

        var (live, next) = (Path.Combine(options.Data, "library"), Path.Combine(options.Data, Restoring));
        if (Directory.Exists(next)) Directory.Delete(next, true);
        if (new DriveInfo(Path.GetFullPath(options.Data)).AvailableFreeSpace is var free && free < info.Bytes + 100_000_000)
            throw new DeviceRepoException($"There is not enough free space. The snapshot needs {info.Bytes / 1_000_000:N0} MB and {free / 1_000_000:N0} MB are free, as the library of now is kept.");
        log($"Copying {info.Files} files.");
        var gone = 0;
        // Each is checked on the way. The library of now may still have what is damaged in the snapshot.
        foreach (var sha in File.ReadLines(Path.Combine(folder, List)))
            if (!CopyContent(PathOf(Files, sha), PathOf(Path.Combine(next, "blobs"), sha), sha) && !CopyContent(PathOf(Path.Combine(live, "blobs"), sha), PathOf(Path.Combine(next, "blobs"), sha), sha)) gone++;
        if (gone > 0 && !incomplete)
        {
            Directory.Delete(next, true);
            throw new DeviceRepoException($"{gone} files of this snapshot are missing or damaged. Nothing was changed. Choose another snapshot, or add --incomplete to go on without them.");
        }
        Directory.CreateDirectory(next);
        CopyFile(Path.Combine(folder, Library), Path.Combine(next, Library));
        // Opening it upgrades an older database and refuses a newer one, while nothing has been changed yet.
        using (var restored = new Repository(next, isServer: true)) restored.Audit(null, "restored", $"The library, from the snapshot {name}");

        var accounts = Path.Combine(options.Data, Accounts);
        var usersNow = Users(accounts);
        var stamp = now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var takeAccounts = withAccounts || usersNow is null;
        if (takeAccounts)
        {
            var part = accounts + ".restoring";
            CopyFile(Path.Combine(folder, Accounts), part);
            // With an old -wal beside it, SQLite would put the old contents into the new file.
            foreach (var end in new[] { "", "-wal", "-shm" }) if (File.Exists(accounts + end)) File.Move(accounts + end, Path.Combine(options.Data, $"accounts-before-restore-{stamp}.db{end}"));
            File.Move(part, accounts);
        }
        // A whole folder is exchanged, for the same reason.
        string? before = null;
        if (Directory.Exists(live)) Directory.Move(live, Path.Combine(options.Data, before = Before + stamp));
        Directory.Move(next, live);
        return new RestoreReport(name, info, before, takeAccounts, usersNow ?? [], Users(Path.Combine(options.Data, Accounts), Path.Combine(folder, Accounts)), gone);
    }

    /// <summary>Whether a restore was broken off at the moment when there was no library. A server that starts then would make an empty one.</summary>
    public static bool IsHalfRestored(string data) => !Directory.Exists(Path.Combine(data, "library")) && Directory.Exists(Path.Combine(data, Restoring));

    /// <summary>Removes what restores have put aside. Returns the names.</summary>
    public List<string> RemoveOld()
    {
        var old = new DirectoryInfo(options.Data).EnumerateFileSystemInfos().Where(f => f.Name.StartsWith(Before) || f.Name.StartsWith("accounts-before-restore-")).ToList();
        foreach (var item in old) { if (item is DirectoryInfo folder) folder.Delete(true); else item.Delete(); }
        return [.. old.Select(o => o.Name)];
    }

    /// <summary>The names of the users, or null if the file cannot be used: it is missing or damaged, or nobody in it could manage the server.</summary>
    private static List<string>? Users(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            if (Read(file, "PRAGMA integrity_check") is not ["ok"] || Read(file, "SELECT 1 FROM users WHERE is_admin = 1 AND disabled = 0").Count == 0) return null;
            return [.. Read(file, "SELECT name FROM users ORDER BY name").Cast<string>()];
        }
        catch (SqliteException) { return null; }
    }

    /// <summary>The users in a snapshot, read from a copy, because SQLite may write beside a file that it opens.</summary>
    private static List<string> Users(string beside, string inSnapshot)
    {
        var copy = beside + ".reading";
        try { CopyFile(inSnapshot, copy); return Users(copy) ?? []; }
        finally { File.Delete(copy); }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Held by the server while it runs, so that nobody exchanges the library under it. Null if someone else holds it.</summary>
    public static IDisposable? HoldData(string data) => Lock(Path.Combine(data, "server.lock"));

    private static FileStream? Lock(string file)
    {
        try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) when (File.Exists(file)) { return null; }
    }

    private static HashSet<string> Contents(string library, string sql) => [.. Read(library, sql).Cast<string>().Where(BlobStore.IsValidName)];
    private static string PathOf(string root, string sha) => BlobStore.IsValidName(sha) ? Path.Combine(root, sha[..2], sha) : throw new DeviceRepoException("The list of files in this snapshot is damaged.");

    private static SqliteConnection Open(string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 60 }.ToString());
        db.Open();
        return db;
    }

    private static void Run(SqliteConnection db, string sql, params (string, object)[] args)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private static List<object> Read(string file, string sql)
    {
        using var db = Open(file);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<object>();
        while (reader.Read()) values.Add(reader.GetValue(0));
        return values;
    }

    private static string Sha(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void CopyFile(string from, string to)
    {
        using var input = File.OpenRead(from);
        using var output = new FileStream(to, FileMode.Create);
        // It may hold password hashes.
        if (!OperatingSystem.IsWindows()) TrySetMode(to, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    private static void Private(string folder) { if (!OperatingSystem.IsWindows()) TrySetMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void TrySetMode(string path, UnixFileMode mode)
    {
        // Network shares and folders of Windows have no such rights. There the share itself has to be protected.
        try { File.SetUnixFileMode(path, mode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
