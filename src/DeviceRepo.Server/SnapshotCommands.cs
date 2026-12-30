using System.Globalization;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Updates;

namespace DeviceRepo.Server;

/// <summary>
/// What the container "snapshots" does. It has the same image as the server but is apart from it, so that the server cannot change the
/// snapshots, and a network share that is away does not keep the server from starting.
/// </summary>
internal static class SnapshotCommands
{
    /// <summary>Returns the exit code, or null if this is not one of the commands.</summary>
    public static int? Run(string[] args, IConfiguration settings, string data)
    {
        if (args is not [("snapshots" or "snapshot" or "restore" or "delete-old-library") and var command, .. var rest]) return null;
        // The log of a container is read later, so every line has its time.
        static void Log(string text) => Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}");
        static int Fail(string text) { Console.Error.WriteLine(text); return 1; }
        if (Keep(settings["SNAPSHOT_KEEP"]) is not var (daily, weekly, monthly)) return Fail("SNAPSHOT_KEEP needs three numbers for days, weeks and months, such as 14,8,12. At least one day has to be kept.");
        if (!TimeOnly.TryParseExact(settings["SNAPSHOT_TIME"] is { Length: > 0 } t ? t : "02:00", "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return Fail("SNAPSHOT_TIME needs a time such as 02:00.");
        var folder = Path.GetFullPath(settings["SNAPSHOTS_DIR"] is { Length: > 0 } f ? f : Path.Combine(data, "snapshots"));
        var snapshots = new Snapshots(new SnapshotOptions(data, folder, settings["SNAPSHOT_FOLDER"] ?? "", daily, weekly, monthly), Security.Version, Log);
        try
        {
            switch (command)
            {
                case "snapshots":
                    Log($"Snapshots are made every day at {at:HH\\:mm} ({TimeZoneInfo.Local.Id}).");
                    var retry = TimeSpan.FromMinutes(int.TryParse(settings["SNAPSHOT_RETRY_MINUTES"], out var minutes) && minutes > 0 ? minutes : 60);
                    for (var failed = false; ;)
                    {
                        // First, so that a new server has made its library.
                        Thread.Sleep(TimeSpan.FromSeconds(20));
                        if (!snapshots.HasLibrary || !Snapshots.IsDue(snapshots.Status, DateTimeOffset.Now, at, retry) || IsUpdating(settings)) continue;
                        // A container does not see a disk or share that is connected after its start. Docker starts it again, and then it does.
                        if (failed) return Fail("Starting again, in case the snapshot folder was connected meanwhile.");
                        try { Made(snapshots.Make(DateTimeOffset.Now)); }
                        // Whatever it is, the next night has to be tried again.
                        catch (Exception ex) { failed = true; Log("The snapshot failed. " + (ex is DeviceRepoException ? ex.Message : ex.ToString())); }
                    }
                case "snapshot" when rest is [] or ["--new-folder"]:
                    if (IsUpdating(settings)) return Fail("The server is being updated. Try again when that is finished.");
                    Made(snapshots.Make(DateTimeOffset.Now, rest is ["--new-folder"]));
                    return 0;
                case "restore" when rest is []:
                    foreach (var (name, info) in snapshots.All()) Console.WriteLine($"{name}  {info.Devices} devices, {info.Files} files, {info.Bytes / 1_000_000:N0} MB, version {info.Version}{(info.Missing > 0 ? $", {info.Missing} files missing" : "")}");
                    Console.WriteLine("The names are times in UTC. Add a name, or \"latest\", to restore that snapshot.");
                    return 0;
                case "restore" when !rest[0].StartsWith("--") && rest[1..].All(o => o is "--with-users" or "--incomplete"):
                    if (IsUpdating(settings)) return Fail("The server is being updated. Try again when that is finished.");
                    Restored(snapshots.Restore(rest[0], DateTimeOffset.Now, rest.Contains("--with-users"), rest.Contains("--incomplete")));
                    return 0;
                case "delete-old-library" when rest is []:
                    var gone = snapshots.RemoveOld();
                    Console.WriteLine(gone.Count == 0 ? "There is nothing from before a restore." : "Deleted " + string.Join(", ", gone) + ".");
                    return 0;
                default: return Fail("The commands are: snapshot [--new-folder], restore [<name>|latest] [--with-users] [--incomplete], delete-old-library");
            }
        }
        catch (Exception ex) when (ex is DeviceRepoException or IOException or UnauthorizedAccessException) { return Fail(ex.Message); }

        void Made(string name)
        {
            var status = snapshots.Status;
            Log($"Made the snapshot {name}. Files: {status.Files}, {status.Bytes / 1_000_000:N0} MB. Snapshots kept: {status.Count}.");
        }

        void Restored(RestoreReport r)
        {
            Console.WriteLine($"The library is back to the snapshot {r.Name}. Devices in it: {r.Info.Devices}.");
            if (r.Incomplete > 0) Console.WriteLine($"{r.Incomplete} files are missing. An app that still has them sends them at its next sync.");
            if (r.Before is not null) Console.WriteLine($"The library from before is in {r.Before} in the volume. Once you do not need it, run \"docker compose run --rm snapshots delete-old-library\".");
            Console.WriteLine(r.AccountsRestored ? $"The users come from the snapshot: {string.Join(", ", r.UsersInSnapshot)}. Everyone has to sign in again. Check under Users that nobody is there who should not be."
                : $"The users were left as they are: {string.Join(", ", r.UsersNow)}.");
            if (!r.AccountsRestored && !r.UsersNow.SequenceEqual(r.UsersInSnapshot)) Console.WriteLine($"The snapshot has others: {string.Join(", ", r.UsersInSnapshot)}. To take those, run the same command with --with-users.");
            Console.WriteLine("Start the server with \"docker compose start server\".");
        }
    }

    /// <summary>During an update, the helper copies or exchanges the data folder.</summary>
    private static bool IsUpdating(IConfiguration settings) => settings["BACKUPS_DIR"] is { Length: > 0 } folder
        && UpdateFiles.Read<UpdaterStatus>(Path.Combine(folder, UpdateFiles.Status)) is { Busy: true } status && DateTimeOffset.UtcNow - status.SeenAt < TimeSpan.FromMinutes(5);

    private static (int, int, int)? Keep(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (14, 8, 12);
        var numbers = value.Split(',').Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= 1000 ? number : -1).ToList();
        return numbers is [> 0, >= 0, >= 0] ? (numbers[0], numbers[1], numbers[2]) : null;
    }

    public static void MapSnapshots(this WebApplication app, string data) => app.MapGet("/api/snapshots", () =>
    {
        var status = UpdateFiles.Read<SnapshotStatus>(Snapshots.StatusIn(data));
        // Two nights in a row. One can go wrong because a computer was off.
        var late = status is not null && (status.LastGood ?? DateTimeOffset.MinValue) < DateTimeOffset.UtcNow.AddHours(-50);
        return new { on = status is not null, late, sameDisk = status?.Place is "", status?.LastGood, status?.LastTry, status?.Error, status?.Warning, status?.Newest, status?.Oldest, status?.Count, status?.Files, status?.Bytes };
    }).ForAdministrators();
}
