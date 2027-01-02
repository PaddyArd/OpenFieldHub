using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Core.Updates;

namespace DeviceRepo.Desktop.Services;

public sealed record Settings
{
    public string? Server { get; init; }
    /// <summary>The fingerprint of the server's certificate, if the person confirmed one that the system does not trust.</summary>
    public string? Certificate { get; init; }
    public string? UserName { get; init; }
    public bool IsAdmin { get; init; }
    public bool AutoSync { get; init; } = true;
    public string Theme { get; init; } = "dark";
    public bool SlimMenu { get; init; }
    public bool HideFilters { get; init; }
    /// <summary>Open documents in the programs of the system, even if the built-in readers are installed.</summary>
    public bool SystemReaders { get; init; }
    /// <summary>A newer version that the person does not want to hear about again.</summary>
    public string? SkippedVersion { get; init; }
    /// <summary>Copies of the offline files in ordinary folders. Off until someone turns it on.</summary>
    public MirrorOptions Mirror { get; init; } = new();
    /// <summary>The devices in the export basket, each with the files that were chosen, or null for the current ones.</summary>
    public Dictionary<string, List<string>?> Basket { get; init; } = [];
}

public enum SyncState { NotConnected, Idle, Running, Offline, SignInNeeded, UpdateNeeded, CertificateProblem }

/// <summary>The local library with its settings and its connection to the server. Everything works without a server.</summary>
public sealed class AppState : IDisposable
{
    private readonly string _folder;
    private readonly ReleaseKey _releaseKey;
    private readonly SemaphoreSlim _oneSync = new(1);
    private Timer? _timer;
    private bool _syncing;
    private readonly Lock _clientLock = new();
    private (string Server, string Token, string? Certificate, SyncClient Client)? _client;
    private readonly Mirror _mirror;
    private readonly Timer _mirrorTimer;
    private readonly SemaphoreSlim _oneMirror = new(1);
    private readonly CancellationTokenSource _closing = new();

    public Repository Repository { get; }
    public Settings Settings { get; private set; }
    public SyncState State { get; private set; }
    public string? StateText { get; private set; }
    /// <summary>The certificate that stopped the last sync.</summary>
    public UntrustedCertificateException? CertificateProblem { get; private set; }
    public List<string> Warnings { get; private set; } = [];
    public int Unsent { get; private set; }
    /// <summary>A newer app that the server has, or null.</summary>
    public AppUpdate? Update { get; private set; }
    /// <summary>Requests to delete a shared project, as of the last sync: all open ones for an administrator, and this person's own.</summary>
    public List<DeletionRequest> Requests { get; private set; } = [];
    public DateTimeOffset? LastSync => DateTimeOffset.TryParse(Repository.GetSetting("last_sync"), out var t) ? t : null;

    public Viewer Viewer => new(Settings.UserName, Settings.IsAdmin);
    public string Author => Settings.UserName ?? Environment.UserName;
    /// <summary>Whether to offer everything that was deleted in the library. Others find what they deleted in the recycle bin.</summary>
    public bool RestoresAnything => Settings.Server is null || Settings.IsAdmin;
    /// <summary>Whether to offer Internal Verified. The server decides again at the next sync.</summary>
    public bool MayVerify => Settings.Server is null || Settings.IsAdmin;
    /// <summary>Whether to offer to put this deleted device back. The server decides again at the next sync.</summary>
    public bool CanPutBack(Device d) => RestoresAnything || string.Equals(d.UpdatedBy, Settings.UserName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Raised on any thread when the sync state or the count of unsent changes moves.</summary>
    public event Action? StateChanged;
    /// <summary>What the last update of the mirror did, or null if there was none since the start.</summary>
    public MirrorReport? MirrorReport { get; private set; }
    /// <summary>Raised on any thread after an update of the mirror, with the problems that the one before did not have.</summary>
    public event Action<List<string>>? MirrorUpdated;
    /// <summary>Raised on any thread after a sync brought something new.</summary>
    public event Action? LibraryUpdated;

    private AppState(string folder, ReleaseKey releaseKey)
    {
        (_folder, _releaseKey) = (folder, releaseKey);
        ClearOpened();
        Repository = new Repository(Path.Combine(folder, "library"), isServer: false);
        Settings = Read<Settings>(SettingsFile) ?? new Settings();
        State = Settings.Server is null ? SyncState.NotConnected : LoadToken() is null ? SyncState.SignInNeeded : SyncState.Idle;
        Unsent = Repository.CountUnsent();
        _mirror = new Mirror(Repository, Path.Combine(folder, "mirror.json"));
        _mirrorTimer = new Timer(_ => _ = UpdateMirrorAsync());
        Repository.Changed += () =>
        {
            UpdateMirrorSoon();
            if (_syncing) return;
            Unsent = Repository.CountUnsent();
            StateChanged?.Invoke();
            // Soon after a change, but not for each one of a series.
            if (Settings.AutoSync && State is SyncState.Idle or SyncState.Offline or SyncState.UpdateNeeded) _timer?.Change(TimeSpan.FromSeconds(8), TimeSpan.FromMinutes(5));
        };
    }

    /// <param name="releaseKey">Whose installers the app takes. Only tests give another one.</param>
    public static AppState Open(string folder, ReleaseKey? releaseKey = null)
    {
        Directory.CreateDirectory(folder);
        return new AppState(folder, releaseKey ?? ReleaseKey.Own);
    }

    public void StartAutoSync()
    {
        UpdateMirrorSoon();
        _timer = new Timer(_ => { if (Settings.AutoSync && State is SyncState.Idle or SyncState.Offline or SyncState.UpdateNeeded) _ = SyncAsync(); }, null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
    }

    public void Save(Settings settings)
    {
        Settings = settings;
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        StateChanged?.Invoke();
    }

    /// <param name="certificate">The fingerprint that the person has just confirmed. Without it, the one confirmed earlier for this server counts.</param>
    public async Task SignInAsync(string server, string userName, string password, string? certificate = null)
    {
        server = SyncClient.NormaliseUrl(server);
        certificate ??= server == Settings.Server ? Settings.Certificate : null;
        using var client = new SyncClient(server, null, certificate: certificate);
        var result = await client.SignInAsync(userName, password, Environment.MachineName);
        SaveToken(result.Token);
        Save(Settings with { Server = server, Certificate = certificate, UserName = result.UserName, IsAdmin = result.IsAdmin });
        Set(SyncState.Idle, null);
    }

    /// <summary>Accepts the certificate that stopped the last sync, instead of the one before.</summary>
    public void TrustCertificate(string fingerprint)
    {
        Save(Settings with { Certificate = fingerprint });
        Set(SyncState.Idle, null);
    }

    /// <summary>Stops syncing. The library stays on this computer.</summary>
    public void Disconnect()
    {
        File.Delete(TokenFile);
        Update = null;
        Requests = [];
        Save(Settings with { Server = null, Certificate = null, UserName = null, IsAdmin = false });
        Set(SyncState.NotConnected, null);
    }

    public async Task<SyncReport?> SyncAsync()
    {
        if (Settings.Server is null || LoadToken() is not { } token) return null;
        await _oneSync.WaitAsync();
        _syncing = true;
        try
        {
            Set(SyncState.Running, "Connecting");
            using var client = new SyncClient(Settings.Server, token, certificate: Settings.Certificate, releaseKey: _releaseKey);
            var info = await client.GetInfoAsync();
            if (info.UserName is not null && (info.IsAdmin != Settings.IsAdmin || info.UserName != Settings.UserName)) Save(Settings with { UserName = info.UserName, IsAdmin = info.IsAdmin });
            await LookForUpdateAsync(client, info);
            var report = await Task.Run(() => client.SyncAsync(Repository, new Report(t => Set(SyncState.Running, t))));
            Warnings = report.Warnings;
            var asked = Requests;
            Requests = await client.GetDeletionRequestsAsync();
            Unsent = Repository.CountUnsent();
            Set(SyncState.Idle, null);
            if (report.Received + report.FilesReceived + report.Warnings.Count > 0 || !asked.SequenceEqual(Requests)) LibraryUpdated?.Invoke();
            return report;
        }
        catch (SignInRequiredException ex) { Set(SyncState.SignInNeeded, ex.Message); return null; }
        catch (AppTooOldException ex) { Set(SyncState.UpdateNeeded, ex.Message); return null; }
        catch (UntrustedCertificateException ex) { CertificateProblem = ex; Set(SyncState.CertificateProblem, ex.Message); return null; }
        catch (DeviceRepoException ex) { Set(SyncState.Offline, ex.Message); return null; }
        finally { _syncing = false; _oneSync.Release(); UpdateMirrorSoon(); }
    }

    // ---------------------------------------------------------------- newer versions of the app

    private async Task LookForUpdateAsync(SyncClient client, ServerInfo info)
    {
        var required = info.MinimumProtocol > SyncClient.Protocol;
        if (!required && !UpdateFiles.IsNewer(info.Version, AppUpdate.OwnVersion)) { Update = null; return; }
        List<ReleaseFile> files = [];
        string? problem = null;
        // The notice is no reason to stop a sync.
        try { if (info.UserName is not null && await client.GetAppsAsync() is { } apps) files = AppUpdate.Matching(apps.Files, AppContext.BaseDirectory, OperatingSystem.IsWindows(), PdfDocument.IsInstalled); }
        catch (DeviceRepoException ex) { problem = ex.Message; }
        Update = new AppUpdate(info.Version, required, files, problem);
    }

    /// <summary>Fetches the newer app from the server. Returns what was saved.</summary>
    public async Task<List<string>> DownloadUpdateAsync(AppUpdate update, string folder, IProgress<string>? progress = null)
    {
        if (Client() is not { } client) throw new DeviceRepoException("Sign in to the server first.");
        var saved = new List<string>();
        foreach (var file in update.Files) saved.Add(await Task.Run(() => client.DownloadAppAsync(file, folder, progress)));
        return saved;
    }

    // ---------------------------------------------------------------- mirror

    /// <summary>Saves the settings of the mirror and brings it up to date.</summary>
    public Task<MirrorReport?> SetMirrorAsync(MirrorOptions options)
    {
        var own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_folder)) + Path.DirectorySeparatorChar;
        if (options.Folders.Values.Any(f => (Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)) + Path.DirectorySeparatorChar).StartsWith(own, StringComparison.OrdinalIgnoreCase)))
            throw new DeviceRepoException("Choose a folder outside the one where the app keeps its library.");
        Save(Settings with { Mirror = options });
        return UpdateMirrorAsync();
    }

    /// <summary>Waits a moment, so that a series of changes gives one update.</summary>
    private void UpdateMirrorSoon()
    {
        if (!Settings.Mirror.Enabled || _closing.IsCancellationRequested) return;
        try { _mirrorTimer.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { /* The app is closing. */ }
    }

    /// <summary>Copies what is new to the mirror and removes what no longer belongs there. Returns null if the mirror is off.</summary>
    public async Task<MirrorReport?> UpdateMirrorAsync()
    {
        if (!Settings.Mirror.Enabled) return null;
        List<string> before;
        MirrorReport report;
        try { await _oneMirror.WaitAsync(_closing.Token); }
        catch (OperationCanceledException) { return null; }
        try
        {
            // It may have been turned off while this waited.
            if (!Settings.Mirror.Enabled) return null;
            before = MirrorReport?.Problems ?? [];
            try { report = await Task.Run(() => _mirror.Update(Settings.Mirror, _closing.Token)); }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeviceRepoException) { report = new MirrorReport(0, 0, 0, [ex.Message]); }
            MirrorReport = report;
        }
        finally { _oneMirror.Release(); }
        MirrorUpdated?.Invoke([.. report.Problems.Except(before)]);
        return report;
    }

    // ---------------------------------------------------------------- files that are on the server

    public bool HasServer => Settings.Server is not null;
    /// <summary>Whether there is a choice to make for single devices and projects.</summary>
    public bool ChoosesOffline => HasServer && Repository.OfflineMode == OfflineMode.Chosen;

    /// <summary>Fetches what is not on this computer yet, or says why it cannot.</summary>
    public async Task FetchAsync(IEnumerable<string> contents)
    {
        var missing = contents.Distinct().Where(s => !Repository.Blobs.Exists(s)).ToList();
        if (missing.Count == 0) return;
        var what = missing.Count == 1 ? "This file is" : $"{missing.Count} of these files are";
        if (Client() is not { } client) throw new DeviceRepoException($"{what} not on this computer. Connect to the server in Settings to fetch it.");
        int failed;
        try { (_, failed) = await Task.Run(() => client.DownloadAsync(Repository, missing)); }
        catch (DeviceRepoException ex) { throw new DeviceRepoException($"{what} not on this computer. {ex.Message}"); }
        if (failed > 0) throw new DeviceRepoException($"The server does not have {(failed == 1 ? "a file" : $"{failed} files")} that this needs. It returns when the computer that added it syncs again.");
    }

    /// <summary>Fetches supporting files as far as that works. Returns how many are missing.</summary>
    public async Task<int> TryFetchAsync(IReadOnlyCollection<string> contents)
    {
        try { await FetchAsync(contents); return 0; }
        catch (DeviceRepoException) { return contents.Count(s => !Repository.Blobs.Exists(s)); }
    }

    /// <summary>What this person can restore on the server, or null if the server is too old to have a recycle bin.</summary>
    /// <param name="sendFirst">Whether to send what was deleted here a moment ago, so that it is in the list.</param>
    public async Task<RecycleBin?> GetRecycledAsync(bool sendFirst = true)
    {
        if (Client() is not { } client) throw new DeviceRepoException("Sign in to the server again to see the recycle bin.");
        if (sendFirst && Unsent > 0) await SyncAsync();
        return await Task.Run(() => client.GetRecycledAsync());
    }

    /// <summary>Restores something on the server and fetches it.</summary>
    public async Task RestoreAsync(string id)
    {
        if (Client() is not { } client) throw new DeviceRepoException("Sign in to the server again to restore this.");
        await Task.Run(() => client.RestoreAsync(id));
        await SyncAsync();
    }

    // ---------------------------------------------------------------- requests to delete a shared project

    public async Task RequestDeletionAsync(string projectId, string? reason)
    {
        // The project may have been shared a moment ago.
        if (Unsent > 0) await SyncAsync();
        await Ask(client => client.RequestDeletionAsync(projectId, reason));
    }

    /// <summary>Deletes the project for everyone, or refuses to.</summary>
    public async Task DecideDeletionAsync(string requestId, bool delete, string? answer)
    {
        await Ask(client => client.DecideDeletionAsync(requestId, delete, answer));
        if (delete) await SyncAsync();
    }

    public Task DismissRequestAsync(string requestId) => Ask(client => client.DismissRequestAsync(requestId));

    private async Task Ask(Func<SyncClient, Task> action)
    {
        if (Client() is not { } client) throw new DeviceRepoException("Sign in to the server first.");
        await Task.Run(() => action(client));
        Requests = await Task.Run(() => client.GetDeletionRequestsAsync());
        StateChanged?.Invoke();
    }

    /// <summary>How many versions of each private project are kept. The choice goes with the user to other computers.</summary>
    public void SetPrivateVersions(int count)
    {
        Repository.SetPrivateVersions(null, count);
        Repository.HasUnsentSettings = HasServer;
        _ = SyncAsync();
    }

    private SyncClient? Client()
    {
        lock (_clientLock)
        {
            if (Settings.Server is not { } server || LoadToken() is not { } token) return null;
            // The earlier one is left to finish what it is doing.
            if (_client is not { } c || c.Server != server || c.Token != token || c.Certificate != Settings.Certificate) _client = c = (server, token, Settings.Certificate, new SyncClient(server, token, certificate: Settings.Certificate, releaseKey: _releaseKey));
            return c.Client;
        }
    }

    /// <summary>
    /// Writes a copy for a program of the system. It cannot be written to, because changes to it would not reach the library.
    /// </summary>
    public string CopyToOpen(Attachment a)
    {
        var folder = Path.Combine(_folder, "opened", a.Sha256![..16]);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Repository.Safe(a.FileName));
        if (File.Exists(file)) return file;
        File.WriteAllBytes(file, Repository.Blobs.Read(a.Sha256));
        MarkAsForeign(file);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        return file;
    }

    /// <summary>Tells Windows that the file comes from someone else, as a browser does, so that Office opens it in Protected View.</summary>
    internal static void MarkAsForeign(string file)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { /* Some disks cannot hold the mark. */ }
    }

    private void ClearOpened()
    {
        var folder = new DirectoryInfo(Path.Combine(_folder, "opened"));
        if (!folder.Exists) return;
        foreach (var file in folder.EnumerateFiles("*", SearchOption.AllDirectories).ToList())
            try { file.Attributes = FileAttributes.Normal; file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Still open in another program. */ }
    }

    private void Set(SyncState state, string? text)
    {
        (State, StateText) = (state, text);
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _closing.Cancel();
        _mirrorTimer.Dispose();
        // Lets the file that is being written be finished.
        _oneMirror.Wait(TimeSpan.FromSeconds(5));
        _client?.Client.Dispose();
        Repository.Dispose();
    }

    private sealed class Report(Action<string> action) : IProgress<string> { void IProgress<string>.Report(string value) => action(value); }

    // ---------------------------------------------------------------- files

    private string SettingsFile => Path.Combine(_folder, "settings.json");
    private string TokenFile => Path.Combine(_folder, "sign-in");

    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>The sign-in is encrypted for the Windows user. On Linux only the user may read the file.</summary>
    private void SaveToken(string token)
    {
        var data = Encoding.UTF8.GetBytes(token);
        if (OperatingSystem.IsWindows()) { File.WriteAllBytes(TokenFile, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)); return; }
        File.Delete(TokenFile);
        using var file = new FileStream(TokenFile, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        file.Write(data);
    }

    private string? LoadToken()
    {
        if (!File.Exists(TokenFile)) return null;
        var data = File.ReadAllBytes(TokenFile);
        if (!OperatingSystem.IsWindows()) return Encoding.UTF8.GetString(data);
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { return null; }
    }
}
