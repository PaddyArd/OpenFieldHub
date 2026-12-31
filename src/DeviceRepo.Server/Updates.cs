using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Sync;
using DeviceRepo.Core.Updates;

namespace DeviceRepo.Server;

public sealed record UpdateStart(string? Version);

/// <summary>Problems with GitHub, in words for an administrator.</summary>
public sealed class ReleaseException(string message) : DeviceRepoException(message);

/// <summary>Reads the releases of the program. The repository is public. Only a private fork needs a token, which is never shown.</summary>
public sealed class Releases : IDisposable
{
    public sealed record Release(ReleaseManifest Manifest, string? Notes, DateTimeOffset? PublishedAt, IReadOnlyDictionary<string, string> Addresses, byte[] Raw, byte[]? Signature);
    private const int Most = 1_000_000;
    private const string Home = "TheLooneyLab/OpenFieldHub";
    /// <summary>Where the releases were before. The settings of servers from that time can name these, and the Update button keeps their settings.</summary>
    private static readonly string[] FormerHomes = ["PaddyArd/GSDRepo", "PaddyArd/OpenFieldHub"];
    private readonly HttpClient _http;
    private readonly string _repository;

    private readonly ReleaseKey _key;
    private AuthenticationHeaderValue? _token;

    public Releases(IConfiguration settings, ReleaseKey key)
    {
        _key = key;
        _repository = settings["UPDATE_REPOSITORY"] is { Length: > 0 } r && !FormerHomes.Contains(r, StringComparer.OrdinalIgnoreCase) ? r : Home;
        Looks = settings["UPDATE_CHECK"]?.Trim().ToLowerInvariant() is not ("off" or "false" or "no" or "0");
        // SendAsync follows redirects, because .NET would drop the token on every one of them.
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) }) { BaseAddress = new Uri((settings["UPDATE_API"] is { Length: > 0 } a ? a : "https://api.github.com").TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("openfieldhub");
        if (settings["UPDATE_TOKEN"]?.Trim() is { Length: > 0 } token) _token = new AuthenticationHeaderValue("Bearer", token);
    }

    /// <summary>Whether the server may ask for new versions at all.</summary>
    public bool Looks { get; }
    public void Dispose() => _http.Dispose();

    /// <summary>The newest release, or the one of a version. Drafts and previews are not found. Returns null if there is none.</summary>
    public async Task<Release?> GetAsync(string? version, CancellationToken ct)
    {
        using var response = await SendAsync($"repos/{_repository}/releases/" + (version is null ? "latest" : "tags/v" + version), "application/vnd.github+json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        JsonElement json;
        try { json = JsonDocument.Parse(await TextAsync(response, ct)).RootElement; } catch (JsonException) { throw new ReleaseException("GitHub sent an answer that could not be read."); }
        var addresses = json.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!, a => a.GetProperty("url").GetString()!);
        if (!addresses.TryGetValue(UpdateFiles.Manifest, out var address)) return null;
        var raw = await BytesAsync(address, ct);
        var signature = addresses.TryGetValue(UpdateFiles.Signature, out var signed) ? await BytesAsync(signed, ct) : null;
        if (_key.IsSet && !_key.HasSigned(raw, signature)) throw new ReleaseException("The release on GitHub is not signed by the publisher, so it is not used.");
        var manifest = UpdateFiles.Parse<ReleaseManifest>(System.Text.Encoding.UTF8.GetString(raw));
        // A signed list of an older version must not pass for this one.
        if (version is not null && manifest?.Version != version) throw new ReleaseException("The release on GitHub is not complete.");
        if (manifest?.Files is null || !UpdateFiles.IsVersion(manifest.Version) || manifest.Files.Any(f => !UpdateFiles.IsFileName(f.Name) || !addresses.ContainsKey(f.Name) || f.Sha256 is not { Length: 64 })) throw new ReleaseException("The release on GitHub is not complete.");
        return new Release(manifest, json.GetProperty("body").GetString(), json.TryGetProperty("published_at", out var at) && at.ValueKind == JsonValueKind.String ? at.GetDateTimeOffset() : null, addresses, raw, signature);
    }

    private async Task<byte[]> BytesAsync(string address, CancellationToken ct)
    {
        using var file = await SendAsync(address, "application/octet-stream", ct);
        file.EnsureSuccessStatusCode();
        if (file.Content.Headers.ContentLength > Most) throw new ReleaseException("GitHub sent an answer that is too long.");
        return await file.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>Saves a file of a release, unless it is there already, and checks that it arrived whole.</summary>
    public async Task DownloadAsync(Release release, ReleaseFile file, string folder, Action<long> progress, CancellationToken ct)
    {
        var target = Path.Combine(folder, file.Name);
        if (new FileInfo(target) is { Exists: true } there && there.Length == file.Size && await HashAsync(target, ct) == file.Sha256.ToLowerInvariant()) { progress(file.Size); return; }
        using var response = await SendAsync(release.Addresses[file.Name], "application/octet-stream", ct);
        if (!response.IsSuccessStatusCode) throw new ReleaseException($"GitHub did not give the file {file.Name} ({(int)response.StatusCode}).");
        var part = target + ".part";
        try
        {
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var output = new FileStream(part, FileMode.Create))
                await using (var input = await response.Content.ReadAsStreamAsync(ct))
                {
                    var buffer = new byte[1 << 17];
                    for (int read; (read = await input.ReadAsync(buffer, ct)) > 0;)
                    {
                        if (output.Length + read > file.Size) throw new ReleaseException($"{file.Name} is not what the release says. Try again.");
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        progress(read);
                    }
                }
                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256.ToLowerInvariant()) throw new ReleaseException($"{file.Name} was damaged on the way. Try again.");
            }
            File.Move(part, target, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException) { throw new ReleaseException("The connection to GitHub broke off. Try again."); }
        finally { File.Delete(part); }
    }

    private static async Task<string> HashAsync(string file, CancellationToken ct)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    /// <summary>
    /// Follows redirects with the token as long as they stay at the API, which answers with one if the repository was renamed or moved.
    /// Every other address, such as the file store, never gets the token.
    /// </summary>
    private async Task<HttpResponseMessage> FollowAsync(Uri address, string accept, CancellationToken ct)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Accept.ParseAdd(accept);
            if (Uri.Compare(address, _http.BaseAddress, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0) request.Headers.Authorization = _token;
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location) return response;
            response.Dispose();
            var next = new Uri(address, location);
            if (redirects == 5 || next.Scheme != Uri.UriSchemeHttps && next.Scheme != address.Scheme) throw new ReleaseException("GitHub sent the server on to an address that it does not follow.");
            address = next;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string address, string accept, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await FollowAsync(new Uri(_http.BaseAddress!, address), accept, ct); }
        catch (HttpRequestException) { throw new ReleaseException("GitHub cannot be reached from the server."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new ReleaseException("GitHub took too long to answer."); }
        var status = (int)response.StatusCode;
        if (status == 401 && _token is { } refused)
        {
            // GitHub refuses a token that has expired even for what everyone may read. Servers from before 3.0 have one.
            _token = null;
            HttpResponseMessage? open = null;
            try { open = await FollowAsync(new Uri(_http.BaseAddress!, address), accept, ct); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
            finally { if (open is not { IsSuccessStatusCode: true }) _token = refused; }
            if (open is { IsSuccessStatusCode: true }) { response.Dispose(); return open; }
            open?.Dispose();
        }
        if (status is 401 or 403 or 429 or >= 500)
        {
            response.Dispose();
            throw new ReleaseException(status switch { 401 => "GitHub does not accept the token. It may have expired. Remove UPDATE_TOKEN from the settings on the server. Only a private copy of the program needs a new one.", 403 or 429 => "GitHub refused the request. There were probably too many from this network, so try again in an hour.", _ => $"GitHub has a problem ({status}). Try again later." });
        }
        return response;
    }

    private static async Task<string> TextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > Most) throw new ReleaseException("GitHub sent an answer that is too long.");
        return await response.Content.ReadAsStringAsync(ct);
    }
}

/// <summary>
/// Looks for new versions, offers the apps that belong to this server, and hands an update to the helper when an administrator
/// asks for it. It never starts an update by itself.
/// </summary>
public sealed class Updates(Releases releases, IConfiguration settings, ILogger<Updates> log) : BackgroundService
{
    private sealed record Work(string Version, string By, long Done, long Total, string? Error, UpdateRequest? Request);
    private readonly string _downloads = Path.GetFullPath(settings["DOWNLOADS_DIR"] ?? Path.Combine(settings["DATA_DIR"] ?? "data", "downloads"));
    private readonly string _backups = Path.GetFullPath(settings["BACKUPS_DIR"] ?? Path.Combine(settings["DATA_DIR"] ?? "data", "backups"));
    private readonly SemaphoreSlim _checking = new(1), _fetching = new(1);
    private readonly Lock _lock = new();
    private Releases.Release? _latest;
    private Work? _work;
    private DateTimeOffset? _checkedAt;
    private string? _problem, _appsProblem;
    private CancellationToken _stopping;

    /// <summary>The oldest app that may sync. A setting raises it, to try out what people see then.</summary>
    public int MinimumProtocol { get; } = int.TryParse(settings["MINIMUM_APP_PROTOCOL"], out var least) ? Math.Max(least, SyncClient.MinimumProtocol) : SyncClient.MinimumProtocol;

    private string AppsFolder(string version) => Path.Combine(_downloads, "apps", version);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        await Task.Yield();
        TidyUp();
        if (!releases.Looks) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            await CheckAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromHours(12), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Asks GitHub for the newest version, and fetches the apps of this one if they are missing.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        if (!releases.Looks) throw new DeviceRepoException("Looking for new versions is turned off on this server.");
        await _checking.WaitAsync(ct);
        try
        {
            _latest = await releases.GetAsync(null, ct);
            _problem = _latest is null ? "There is no release yet." : null;
            _checkedAt = DateTimeOffset.UtcNow;
        }
        catch (ReleaseException ex) { _problem = ex.Message; log.LogWarning("Looking for a new version failed. {Reason}", ex.Message); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or HttpRequestException or ArgumentException) { _problem = "GitHub sent an answer that could not be read."; log.LogWarning(ex, "Looking for a new version failed."); }
        catch (OperationCanceledException) { return; }
        finally { _checking.Release(); }
        if (Apps().Count == 0) _ = FetchOwnAppsAsync();
    }

    private async Task FetchOwnAppsAsync()
    {
        try
        {
            var own = await releases.GetAsync(Security.Version, _stopping);
            if (own is null) { _appsProblem = $"There is no release of version {Security.Version}, so the apps for it cannot be offered."; return; }
            await FetchAppsAsync(own, _ => { }, _stopping);
            _appsProblem = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _appsProblem = ex is DeviceRepoException or IOException ? ex.Message : "The apps could not be downloaded."; log.LogWarning(ex, "The apps could not be downloaded."); }
    }

    private async Task FetchAppsAsync(Releases.Release release, Action<long> progress, CancellationToken ct)
    {
        await _fetching.WaitAsync(ct);
        try
        {
            // Two checks close together both ask for the apps of this version. The second must not write files again that are being offered.
            if (release.Manifest.Version == Security.Version && Apps().Count > 0) return;
            var folder = Directory.CreateDirectory(AppsFolder(release.Manifest.Version)).FullName;
            var apps = release.Manifest.Files.Where(f => f.Kind != ReleaseKinds.Server).ToList();
            foreach (var file in apps) await releases.DownloadAsync(release, file, folder, progress, ct);
            WriteSigned(release, folder, SignedManifest);
            // Written last, so the apps are only offered once all of them are there.
            UpdateFiles.Write(Path.Combine(folder, "release.json"), release.Manifest with { Files = apps });
        }
        finally { _fetching.Release(); }
    }

    /// <summary>Beside the list of the apps, which is release.json as well.</summary>
    private const string SignedManifest = "signed.json";

    private static void WriteSigned(Releases.Release release, string folder, string name)
    {
        File.WriteAllBytes(Path.Combine(folder, name), release.Raw);
        if (release.Signature is null) File.Delete(Path.Combine(folder, UpdateFiles.Signature));
        else File.WriteAllBytes(Path.Combine(folder, UpdateFiles.Signature), release.Signature);
    }

    /// <summary>The apps with what an app needs to check them by itself.</summary>
    public AppList AppList() => new(Security.Version, Apps(), UpdateFiles.ReadBytes(Path.Combine(AppsFolder(Security.Version), SignedManifest)), UpdateFiles.ReadBytes(Path.Combine(AppsFolder(Security.Version), UpdateFiles.Signature)));

    /// <summary>The apps that match this server.</summary>
    public List<ReleaseFile> Apps() => Directory.Exists(AppsFolder(Security.Version)) && UpdateFiles.Read<ReleaseManifest>(Path.Combine(AppsFolder(Security.Version), "release.json")) is { Files: { } files }
        ? [.. files.Where(f => UpdateFiles.IsFileName(f.Name) && File.Exists(Path.Combine(AppsFolder(Security.Version), f.Name)))] : [];

    public string AppFile(string name) => Apps().Any(f => f.Name == name) ? Path.Combine(AppsFolder(Security.Version), name) : throw new NotFoundException("The server does not have this file.");

    private UpdaterStatus? Helper() => UpdateFiles.Read<UpdaterStatus>(Path.Combine(_backups, UpdateFiles.Status));
    private static bool IsThere(UpdaterStatus? helper) => helper is not null && DateTimeOffset.UtcNow - helper.SeenAt < TimeSpan.FromMinutes(1);

    public object Describe()
    {
        var (helper, latest, work) = (Helper(), _latest, _work);
        var newer = latest is not null && UpdateFiles.IsNewer(latest.Manifest.Version, Security.Version);
        // The helper takes over once it has seen the request.
        var taken = work?.Request is not null && helper?.Request?.Id == work.Request.Id;
        return new
        {
            version = Security.Version, looks = releases.Looks, checkedAt = _checkedAt, problem = _problem,
            helper = IsThere(helper),
            latest = latest is null ? null : new { version = latest.Manifest.Version, notes = latest.Notes, publishedAt = latest.PublishedAt, newer, byHand = ByHand(latest.Manifest, helper), appsStop = latest.Manifest.MinimumProtocol > SyncClient.Protocol },
            work = work is null || taken ? null : new { version = work.Version, percent = work.Total == 0 ? 0 : (int)(work.Done * 100 / work.Total), error = work.Error, waiting = work.Request is not null },
            last = helper?.Request is null ? null : new { helper.Request.Version, helper.Request.From, helper.Request.By, helper.Request.At, helper.Step, helper.Busy, helper.Message, helper.Backup, helper.FinishedAt },
            apps = Apps().Count, appsProblem = Apps().Count > 0 ? null : _appsProblem,
        };
    }

    private static bool ByHand(ReleaseManifest latest, UpdaterStatus? helper) => latest.Updater > (IsThere(helper) ? helper!.Protocol : UpdateFiles.Protocol) || !latest.Files.Any(f => f.Kind == ReleaseKinds.Server);

    /// <summary>Downloads the version that the administrator saw, and then asks the helper to install it.</summary>
    public void Start(string? version, string by)
    {
        lock (_lock)
        {
            var helper = Helper();
            if (_latest is not { } release || release.Manifest.Version != version) throw new DeviceRepoException("That is not the newest version. Look again before you update.");
            if (!UpdateFiles.IsNewer(version, Security.Version)) throw new DeviceRepoException("The server already runs this version.");
            if (!IsThere(helper)) throw new DeviceRepoException("The update helper is not running. The server guide says how to turn it on.");
            if (ByHand(release.Manifest, helper)) throw new DeviceRepoException("This version has to be installed by hand. The server guide says how.");
            if (helper!.Busy || _work is { Error: null }) throw new DeviceRepoException("An update is already running.");
            var server = release.Manifest.Files.First(f => f.Kind == ReleaseKinds.Server);
            _work = new Work(release.Manifest.Version, by, 0, release.Manifest.Files.Sum(f => f.Size), null, null);
            log.LogInformation("{User} started the update from {From} to {Version}.", by, Security.Version, version);
            _ = Task.Run(() => RunAsync(release, server));
        }
    }

    private async Task RunAsync(Releases.Release release, ReleaseFile server)
    {
        try
        {
            Directory.CreateDirectory(_downloads);
            var free = new DriveInfo(_downloads).AvailableFreeSpace;
            if (free < _work!.Total + 500_000_000) throw new ReleaseException($"There is not enough free space for the download. It needs {_work.Total / 1_000_000 + 500:N0} MB, and {free / 1_000_000:N0} MB are free.");
            void Progress(long bytes) { lock (_lock) _work = _work! with { Done = _work.Done + bytes }; }
            // The apps first, so that people can get them as soon as the new server runs.
            await FetchAppsAsync(release, Progress, _stopping);
            await releases.DownloadAsync(release, server, _downloads, Progress, _stopping);
            // The helper checks the signature itself, and does not take this server's word for it.
            WriteSigned(release, _downloads, UpdateFiles.Manifest);
            var request = new UpdateRequest(Guid.NewGuid().ToString("N"), Security.Version, release.Manifest.Version, server.Name, server.Sha256, _work!.By, DateTimeOffset.UtcNow);
            UpdateFiles.Write(Path.Combine(_downloads, UpdateFiles.Request), request);
            lock (_lock) _work = _work with { Request = request };
            // Until the helper stops this server, or gives up before that.
            var until = DateTimeOffset.UtcNow.AddMinutes(2);
            while (Helper() is var helper && (helper?.Request?.Id != request.Id || helper.Busy))
            {
                if (helper?.Request?.Id != request.Id && DateTimeOffset.UtcNow > until) { File.Delete(Path.Combine(_downloads, UpdateFiles.Request)); throw new ReleaseException("The update helper did not answer. Look at \"docker compose logs updater\" on the server."); }
                await Task.Delay(1000, _stopping);
            }
            lock (_lock) _work = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.LogError(ex, "The update could not be prepared.");
            lock (_lock) _work = _work! with { Error = ex is DeviceRepoException or IOException ? ex.Message : "The update could not be prepared. The server's log says why." };
        }
    }

    /// <summary>Removes the image of an update that is over, and apps that belong to another version.</summary>
    private void TidyUp()
    {
        try
        {
            if (Helper() is { Busy: true } || !Directory.Exists(_downloads)) return;
            foreach (var file in Directory.EnumerateFiles(_downloads)) File.Delete(file);
            if (Directory.Exists(Path.Combine(_downloads, "apps")))
                foreach (var folder in Directory.EnumerateDirectories(Path.Combine(_downloads, "apps")).Where(f => Path.GetFileName(f) != Security.Version)) Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogWarning("Old downloads could not be removed. {Reason}", ex.Message); }
    }
}

/// <summary>
/// Tells Docker that the server is well, by renewing a file while it listens and can read its library. Unlike a request to a port,
/// this does not depend on the addresses and certificates that are set. A demo has no accounts, so it is well without them.
/// </summary>
public sealed class Ready(Core.Storage.Repository repository, Accounts accounts, IHostApplicationLifetime life, ILogger<Ready> log) : BackgroundService
{
    public static readonly string Mark = Path.Combine(Path.GetTempPath(), "device-repo-ready");
    public static bool Wanted => Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
    /// <summary>A container that starts again still has the file of the last time.</summary>
    public static void Clear() { if (Wanted) File.Delete(Mark); }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource();
        await using var _ = life.ApplicationStarted.Register(started.SetResult);
        await started.Task.WaitAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { repository.GetSetting("library_id"); if (accounts.Any || repository.IsDemo) File.WriteAllText(Mark, ""); }
            catch (Exception ex) { log.LogError(ex, "The library cannot be read."); }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        Clear();
    }
}

internal static class UpdateEndpoints
{
    /// <summary>Apps from before 2.3 do not say what they understand. All of them that sync at all understand 2.</summary>
    private const int Unsaid = 2;

    public static void MapUpdates(this WebApplication app)
    {
        app.MapGet("/api/updates", (Updates updates) => updates.Describe()).ForAdministrators();
        app.MapPost("/api/updates/check", async (HttpContext http, Updates updates) => { await updates.CheckAsync(http.RequestAborted); return updates.Describe(); }).ForAdministrators();
        app.MapPost("/api/updates/start", (UpdateStart body, HttpContext http, Updates updates) => { updates.Start(body.Version, http.User().UserName); return updates.Describe(); }).ForAdministrators();

        app.MapGet("/api/apps", (Updates updates) => updates.AppList());
        app.MapGet("/api/apps/{name}", (string name, HttpContext http, Updates updates) =>
        {
            // The apps check what they get. A browser cannot, so it has to come over a connection on which nobody can exchange the file.
            if (!Security.IsSecure(http) && !http.Request.Headers.ContainsKey(SyncClient.ProtocolHeader) && http.Connection.RemoteIpAddress is { } from && !System.Net.IPAddress.IsLoopback(from) && http.RequestServices.GetRequiredService<Https>().Port is { } port)
                throw new Refused(400, $"Installers are only given out over HTTPS. Open https://{new HostString(http.Request.Host.Host, port)} and choose Get the app.");
            return Results.File(updates.AppFile(name), "application/octet-stream", name, enableRangeProcessing: true);
        });
    }

    /// <summary>Keeps out apps that would lose something. They show the text of the error to the person.</summary>
    public static ValueTask<object?> RefuseOldApps(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var protocol = int.TryParse(http.Request.Headers[SyncClient.ProtocolHeader], out var p) ? p : Unsaid;
        if (protocol < http.RequestServices.GetRequiredService<Updates>().MinimumProtocol)
            throw new Refused(StatusCodes.Status426UpgradeRequired, $"This app is too old to sync with the server, which runs version {Security.Version}. Open the web page of the server and choose Get the app. Your changes are kept and sent after the update.");
        return next(context);
    }
}
