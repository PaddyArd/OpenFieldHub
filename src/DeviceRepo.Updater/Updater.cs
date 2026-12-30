using System.Text.Json.Nodes;
using DeviceRepo.Core.Updates;

namespace DeviceRepo.Updater;

public sealed record UpdaterOptions
{
    public string Data { get; init; } = "/data";
    public string Downloads { get; init; } = "/downloads";
    public string Backups { get; init; } = "/backups";
    public int Keep { get; init; } = 3;
    /// <summary>How long a new version may take until it is ready, with the upgrade of a large database.</summary>
    public TimeSpan ReadyWithin { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Whose releases may be installed.</summary>
    public ReleaseKey Key { get; init; } = ReleaseKey.Own;
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>Written before each step that changes something, so that a break in the middle can be put right.</summary>
/// <param name="Again">Describes the old container, in case someone removes it meanwhile. "docker compose up" does.</param>
public sealed record Journal(UpdateRequest Request, string OldId, string Name, string OldImage, string ImageName, string? Backup, bool MayHaveStarted, bool Accepted, JsonObject Again);

/// <summary>
/// Replaces the server's container by one with a newer image, and goes back if that does not work. It can do nothing else:
/// the container, its rights and its name come from what is there, and the request only says which file to take.
/// </summary>
public sealed class Updater(IDocker docker, UpdaterOptions options, string self, Action<string> log)
{
    private const string Old = "-before-update";
    /// <summary>Holds on to the old image during an update. After a good one it becomes "previous", which a failed one leaves alone.</summary>
    private const string Undo = "undo";
    private readonly Lock _statusLock = new();
    private string StatusFile => Path.Combine(options.Backups, UpdateFiles.Status);
    private string JournalFile => Path.Combine(options.Backups, "update-in-progress.json");
    public UpdaterStatus Status { get; private set; } = new();

    /// <summary>Puts right what a break in the middle of an update left behind. To be called first.</summary>
    public async Task StartAsync()
    {
        Status = UpdateFiles.Read<UpdaterStatus>(StatusFile) ?? new();
        if (UpdateFiles.Read<Journal>(JournalFile) is { } journal)
        {
            log("The last update was interrupted.");
            if (journal.Accepted) await FinishAsync(journal);
            else await GoBackAsync(journal, "The update was interrupted.");
        }
        else if (Status.Busy) End(UpdateStep.Failed, "The update was interrupted before anything was changed.");
        Seen();
    }

    /// <summary>Tells the server that the helper is there.</summary>
    public void Seen() { lock (_statusLock) Save(Status); }

    /// <summary>Carries out a new request, if there is one.</summary>
    public async Task CheckAsync()
    {
        if (UpdateFiles.Read<JsonObject>(Path.Combine(options.Downloads, UpdateFiles.Request)) is not { } raw || UpdateFiles.Parse<UpdateRequest>(raw.ToJsonString()) is not { } request) return;
        if (request.Id is not { Length: > 0 and <= 64 } || request.Id == Status.Request?.Id) return;
        // An old request must not start an update when the helper is turned on days later.
        if (DateTimeOffset.UtcNow - request.At is var age && (age > TimeSpan.FromMinutes(5) || age < TimeSpan.FromMinutes(-5))) return;
        await UpdateAsync(request with { By = new string([.. (request.By ?? "").Where(c => !char.IsControl(c)).Take(60)]) });
    }

    private async Task UpdateAsync(UpdateRequest request)
    {
        Journal? journal = null;
        // Busy from the first moment, or the server would take the request for finished.
        lock (_statusLock) Save(new UpdaterStatus { Request = request, Step = UpdateStep.Checking });
        try
        {
            if (!UpdateFiles.IsVersion(request.Version) || !UpdateFiles.IsVersion(request.From) || !UpdateFiles.IsFileName(request.File)) throw new InvalidDataException("The request is not valid.");
            CheckSignature(request);
            log($"{request.By} asks for an update from {request.From} to {request.Version}.");
            Set(UpdateStep.Checking);
            var project = (string?)(await docker.ContainerAsync(self))?["Config"]?["Labels"]?["com.docker.compose.project"] ?? throw new InvalidDataException("The update helper was not started with docker compose.");
            if (await docker.FindAsync(project, "server") is not [var oldId]) throw new InvalidDataException("There is not exactly one container of the server.");
            var old = (await docker.ContainerAsync(oldId))!;
            var oldImage = await docker.ImageAsync((string)old["Image"]!) ?? throw new InvalidDataException("The image of the running server is gone, so there would be no way back. Start the server again with docker compose up -d.");
            var imageName = ((string)old["Config"]!["Image"]!).Split('@')[0] is var n && n.LastIndexOf(':') is var colon && colon > n.LastIndexOf('/') ? n[..colon] : n;

            var need = Backup.SizeOf(options.Data);
            var free = new DriveInfo(Path.GetFullPath(options.Backups)).AvailableFreeSpace;
            if (free < need + need / 20 + 1_500_000_000) throw new InvalidDataException($"There is not enough free space for the backup. The library has {need / 1_000_000:N0} MB, and {free / 1_000_000:N0} MB are free. 1,500 MB have to stay free.");

            var image = Path.Combine(options.Backups, "server-image.tar");
            try
            {
                await Task.Run(() => ServerImage.Prepare(Path.Combine(options.Downloads, request.File), request.Sha256, image, imageName, request.Version, (string)oldImage["Architecture"]!));
                await docker.LoadAsync(image);
            }
            finally { File.Delete(image); }
            var newImage = await docker.ImageAsync($"{imageName}:{request.Version}") ?? throw new InvalidDataException("Docker did not take over the new image.");

            Save(journal = new Journal(request, oldId, ((string)old["Name"]!).TrimStart('/'), (string)old["Image"]!, imageName, null, false, false, ContainerCopy.Make(old, oldImage, oldImage, imageName)));
            Set(UpdateStep.Stopping);
            await docker.StopAsync(oldId);

            Set(UpdateStep.BackingUp);
            var backup = Backup.NameFor(request.Version);
            await Task.Run(() => Backup.Make(options.Data, Path.Combine(options.Backups, backup)));
            Save(journal = journal with { Backup = backup });
            lock (_statusLock) Save(Status with { Backup = backup });

            Set(UpdateStep.Installing);
            await docker.TagAsync(journal.OldImage, imageName, Undo);
            await docker.TagAsync((string)newImage["Id"]!, imageName, "latest");
            await docker.RenameAsync(oldId, journal.Name + Old);
            var created = await docker.CreateAsync(journal.Name, ContainerCopy.Make(old, oldImage, newImage, imageName));

            Set(UpdateStep.Starting);
            Save(journal = journal with { MayHaveStarted = true });
            await docker.StartAsync(created);
            await ReadyAsync(created);
            Save(journal = journal with { Accepted = true });
            await FinishAsync(journal);
        }
        catch (Exception ex) when (ex is DockerException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log(ex.ToString());
            // Once the new version is accepted there is no way back, because people may be working with it.
            if (journal is { Accepted: true }) End(UpdateStep.Done, "The new version runs, but not everything could be tidied up. " + ex.Message);
            else if (journal is null) End(UpdateStep.Failed, ex.Message + " Nothing was changed.");
            else await GoBackAsync(journal, ex.Message);
        }
    }

    /// <summary>The server may have been broken into, so a file is only taken if the publisher signed its checksum as the server of this version.</summary>
    private void CheckSignature(UpdateRequest request)
    {
        if (!options.Key.IsSet) return;
        var manifest = UpdateFiles.ReadBytes(Path.Combine(options.Downloads, UpdateFiles.Manifest));
        if (!options.Key.HasSigned(manifest, UpdateFiles.ReadBytes(Path.Combine(options.Downloads, UpdateFiles.Signature)))
            || UpdateFiles.Parse<ReleaseManifest>(System.Text.Encoding.UTF8.GetString(manifest!)) is not { Files: { } files } release || release.Version != request.Version
            || !files.Any(f => f.Kind == ReleaseKinds.Server && string.Equals(f.Sha256, request.Sha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The new version is not signed by the publisher.");
        if (UpdateFiles.IsNewer(OwnVersion, request.Version)) throw new InvalidDataException($"Version {request.Version} is older than the update helper, so it is not installed.");
    }

    private static readonly string OwnVersion = typeof(Updater).Assembly.GetName().Version!.ToString(3);

    private async Task ReadyAsync(string id)
    {
        var until = DateTimeOffset.UtcNow + options.ReadyWithin;
        while (true)
        {
            var container = await docker.ContainerAsync(id) ?? throw new InvalidDataException("The container is gone.");
            var state = container["State"]!;
            var health = (string?)state["Health"]?["Status"];
            if ((bool)state["Running"]! && health == "healthy") return;
            var failed = (int?)container["RestartCount"] >= 3 || (string?)state["Status"] is "exited" or "dead";
            if (failed || DateTimeOffset.UtcNow > until)
            {
                log("The last lines of the server that did not start:\n" + await docker.LogsAsync(id));
                throw new InvalidDataException(failed ? "The server stopped again right after its start." : "The server did not get ready in time.");
            }
            await Task.Delay(options.Poll);
        }
    }

    private async Task FinishAsync(Journal journal)
    {
        if (await docker.ContainerAsync(journal.OldId) is not null) await docker.RemoveAsync(journal.OldId);
        await docker.TagAsync(journal.OldImage, journal.ImageName, "previous");
        await TryRemoveImage($"{journal.ImageName}:{Undo}");
        await TryRemoveImage($"{journal.ImageName}:{journal.Request.Version}");
        Backup.Prune(options.Backups, options.Keep);
        File.Delete(JournalFile);
        End(UpdateStep.Done, null);
    }

    /// <summary>Every step here can be done twice, because this may be broken off as well.</summary>
    private async Task GoBackAsync(Journal journal, string reason)
    {
        try
        {
            log("Going back to the version before.");
            Set(UpdateStep.GoingBack, reason);
            if (await docker.ContainerAsync(journal.Name) is { } there && (string)there["Id"]! != journal.OldId) await docker.RemoveAsync((string)there["Id"]!);
            if (journal is { MayHaveStarted: true, Backup: { } backup }) await Task.Run(() => Backup.Restore(Path.Combine(options.Backups, backup), options.Data));
            await docker.TagAsync(journal.OldImage, journal.ImageName, "latest");
            var id = journal.OldId;
            if (await docker.ContainerAsync(id) is not { } old) id = await docker.CreateAsync(journal.Name, journal.Again);
            else if (((string)old["Name"]!).TrimStart('/') != journal.Name) await docker.RenameAsync(id, journal.Name);
            await docker.StartAsync(id);
            await ReadyAsync(id);
            await TryRemoveImage($"{journal.ImageName}:{Undo}");
            await TryRemoveImage($"{journal.ImageName}:{journal.Request.Version}");
            File.Delete(JournalFile);
            End(UpdateStep.Failed, $"{reason} Version {journal.Request.From} runs again" + (journal.MayHaveStarted ? ", with the library from before the update." : ". The library was not touched."));
        }
        catch (Exception ex) when (ex is DockerException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log(ex.ToString());
            // The journal stays, so that the next start of the helper tries again.
            End(UpdateStep.Failed, $"{reason} Going back did not work either: {ex.Message} Run \"docker compose restart updater\" to try again." + (journal.Backup is null ? "" : $" The backup is {journal.Backup}."));
        }
    }

    private async Task TryRemoveImage(string name)
    {
        try { await docker.RemoveImageAsync(name); }
        catch (DockerException ex) { log(ex.Message); }
    }

    private void Save(Journal journal) => UpdateFiles.Write(JournalFile, journal);
    private void Set(UpdateStep step, string? message = null) { log(step.ToString()); lock (_statusLock) Save(Status with { Step = step, Message = message }); }
    private void End(UpdateStep step, string? message) { log($"{step}. {message}"); lock (_statusLock) Save(Status with { Step = step, Message = message, FinishedAt = DateTimeOffset.UtcNow }); }
    private void Save(UpdaterStatus status)
    {
        Status = status with { SeenAt = DateTimeOffset.UtcNow, Protocol = UpdateFiles.Protocol };
        UpdateFiles.Write(StatusFile, Status);
    }
}
