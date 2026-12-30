using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Updates;

namespace DeviceRepo.Core.Sync;

public sealed record SignInResult(string Token, string UserName, bool IsAdmin);
public sealed record ServerInfo(string Product, string Version, string LibraryId, string? UserName, bool IsAdmin, string? Run = null, bool KnowsLastRun = true, int Protocol = 1, int MinimumProtocol = 1, int? HttpsPort = null, bool Visitors = false, OwnSettings? Own = null, int OpenRequests = 0, string Mode = ServerModes.Workspace, int WaitingSignUps = 0);
/// <param name="PrivateVersions">How many versions of their private projects the person wants to keep.</param>
/// <param name="MostPrivateVersions">The most that the server allows.</param>
public sealed record OwnSettings(int PrivateVersions, int MostPrivateVersions);
/// <summary>The apps that a server offers for download, all of its own version.</summary>
/// <param name="Manifest">The file release.json as it was signed, if the server has it.</param>
public sealed record AppList(string Version, List<ReleaseFile> Files, byte[]? Manifest = null, byte[]? Signature = null);

/// <param name="Days">How long the server keeps what was deleted.</param>
public sealed record RecycleBin(int Days, List<RecycledItem> Items);

/// <summary>Raised when the server no longer accepts the saved sign-in.</summary>
public sealed class SignInRequiredException() : DeviceRepoException("Your sign-in has ended. Sign in to the server again.");

/// <summary>Raised when the server is too new for this app.</summary>
public sealed class AppTooOldException(string serverVersion) : DeviceRepoException($"This app is too old to sync with the server, which runs version {serverVersion}. Your changes are kept and sent after the update.")
{
    public string ServerVersion => serverVersion;
}

/// <summary>Exchanges changes between the local library and a server.</summary>
public sealed class SyncClient : IDisposable
{
    /// <summary>Raised when an older server would lose something that this app sends.</summary>
    public const int Protocol = 5;
    /// <summary>The oldest app that a server of this version lets sync. Raise it to <see cref="Protocol"/> when an older app would lose something.</summary>
    public const int MinimumProtocol = 2;
    /// <summary>How an app tells the server which exchange it knows.</summary>
    public const string ProtocolHeader = "X-DeviceRepo-Protocol";
    private const int BatchSize = 300;
    private readonly HttpClient _http;
    private readonly CertificateCheck _certificate;
    private readonly ReleaseKey _releaseKey;

    /// <param name="certificate">The fingerprint of a certificate that the person confirmed although the system does not trust it.</param>
    public SyncClient(string serverUrl, string? token, HttpMessageHandler? handler = null, string? certificate = null, ReleaseKey? releaseKey = null)
    {
        _releaseKey = releaseKey ?? ReleaseKey.Own;
        _certificate = new CertificateCheck(certificate);
        _http = handler is null ? new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8), SslOptions = { RemoteCertificateValidationCallback = _certificate.Accept } }) : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri(NormaliseUrl(serverUrl));
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.Add(ProtocolHeader, Protocol.ToString());
        if (token is not null) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Whether others on the network can neither read nor change what goes to this address and back.</summary>
    public static bool IsProtected(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.IsLoopback);

    /// <summary>Without "http" or "https" in front, an address means https.</summary>
    public static string NormaliseUrl(string url)
    {
        url = url.Trim();
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new DeviceRepoException("Enter the server address, for example https://server:18443.");
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
    }

    public async Task<SignInResult> SignInAsync(string userName, string password, string computerName, CancellationToken ct = default) =>
        await SendAsync<SignInResult>(() => new HttpRequestMessage(HttpMethod.Post, "api/auth/token") { Content = JsonContent.Create(new { userName, password, computerName }) }, ct);

    /// <param name="lastRun">The run of the server at the last sync, to ask whether the server still knows it.</param>
    public Task<ServerInfo> GetInfoAsync(string? lastRun = null, CancellationToken ct = default) =>
        SendAsync<ServerInfo>(() => new HttpRequestMessage(HttpMethod.Get, "api/info" + (lastRun is null ? "" : "?lastRun=" + Uri.EscapeDataString(lastRun))), ct);

    /// <summary>What this person can restore on the server, or null if the server is older than the recycle bin.</summary>
    public async Task<RecycleBin?> GetRecycledAsync(CancellationToken ct = default)
    {
        using var response = await RawAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/recycled"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<RecycleBin>(ct);
    }

    public Task RestoreAsync(string id, CancellationToken ct = default) => SendAsync<object?>(() => new HttpRequestMessage(HttpMethod.Post, $"api/recycled/{Uri.EscapeDataString(id)}/restore"), ct);

    public Task<List<DeletionRequest>> GetDeletionRequestsAsync(CancellationToken ct = default) => SendAsync<List<DeletionRequest>>(() => new HttpRequestMessage(HttpMethod.Get, "api/deletion-requests"), ct);

    public Task RequestDeletionAsync(string projectId, string? reason, CancellationToken ct = default) =>
        SendAsync<object?>(() => new HttpRequestMessage(HttpMethod.Post, $"api/projects/{Uri.EscapeDataString(projectId)}/deletion-request") { Content = JsonContent.Create(new { reason }) }, ct);

    public Task DecideDeletionAsync(string requestId, bool delete, string? answer, CancellationToken ct = default) =>
        SendAsync<object?>(() => new HttpRequestMessage(HttpMethod.Post, $"api/deletion-requests/{Uri.EscapeDataString(requestId)}/decide") { Content = JsonContent.Create(new { delete, answer }) }, ct);

    public Task DismissRequestAsync(string requestId, CancellationToken ct = default) => SendAsync<object?>(() => new HttpRequestMessage(HttpMethod.Delete, $"api/deletion-requests/{Uri.EscapeDataString(requestId)}"), ct);

    /// <summary>The person's own settings are the same in every app and on the web page. A choice made here goes first.</summary>
    private async Task ShareSettingsAsync(Repository local, OwnSettings? own, CancellationToken ct)
    {
        if (own is null) return;
        local.MostPrivateVersions = own.MostPrivateVersions;
        if (!local.HasUnsentSettings) { local.SetPrivateVersions(null, own.PrivateVersions); return; }
        var wanted = local.GetPrivateVersions(null);
        await SendAsync<object?>(() => new HttpRequestMessage(HttpMethod.Patch, "api/me/settings") { Content = JsonContent.Create(new { privateVersions = wanted }) }, ct);
        local.SetPrivateVersions(null, wanted);
        local.HasUnsentSettings = false;
    }

    public async Task<SyncReport> SyncAsync(Repository local, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("Connecting");
        var info = await GetInfoAsync(local.GetSetting("sync_run"), ct);
        if (info.UserName is null) throw new SignInRequiredException();
        if (info.Protocol < Protocol) throw new DeviceRepoException($"The server runs version {info.Version}, which is too old for this app. Update the server, then sync again. Nothing is lost until then.");
        if (info.MinimumProtocol > Protocol) throw new AppTooOldException(info.Version);
        if (local.GetSetting("sync_library") != info.LibraryId) local.ResetSync(info.LibraryId);
        else if (!info.KnowsLastRun) local.ResyncAfterRestore(info.UserName);
        // Before the first change goes out: a sync that breaks off half way goes on where it stopped.
        if (info.Run is not null) local.SetSetting("sync_run", info.Run);
        if (local.GetSetting("sync_user") is var last && last != info.UserName)
        {
            if (last is not null) local.ForgetOthersProjects(info.UserName);
            local.SetSetting("sync_user", info.UserName);
        }

        await ShareSettingsAsync(local, info.Own, ct);
        var warnings = new List<string>();
        var (sent, filesSent) = await PushAsync(local, warnings, progress, ct);
        var received = await PullAsync(local, progress, ct);
        var (filesReceived, failed) = await DownloadAsync(local, local.GetMissingBlobs(), progress, ct);
        if (failed > 0) warnings.Add($"{failed} files could not be downloaded. The next sync will try again.");
        local.SetSetting("last_sync", DateTimeOffset.UtcNow.ToString("O"));
        return new SyncReport(sent, received, filesSent, filesReceived, warnings);
    }

    private async Task<(int Records, int Files)> PushAsync(Repository local, List<string> warnings, IProgress<string>? progress, CancellationToken ct)
    {
        int records = 0, files = 0;
        var refused = new HashSet<string>();
        // Lets the server see that these requests belong together, for one entry in its audit trail.
        var name = Identity.New();
        // The limit only guards against an endless loop if records keep changing during the sync.
        for (var round = 0; round < 10_000; round++)
        {
            var (batch, marks) = local.GetUnsent(BatchSize);
            var ids = batch.Devices.Select(d => d.Id).Concat(batch.Revisions.Select(r => r.Id)).Concat(batch.Pictures.Select(p => p.Id))
                .Concat(batch.Projects.Select(p => p.Id)).Concat(batch.ProjectItems.Select(i => i.Id)).Concat(batch.ProjectVersions.Select(v => v.Id)).Concat(batch.Marks.Select(m => m.Id));
            if (ids.All(refused.Contains)) break;
            progress?.Report($"Sending {batch.Count} changes");
            var hashes = batch.Revisions.Select(r => r.Sha256).Concat(batch.Pictures.Select(p => p.Sha256).OfType<string>())
                .Concat(batch.ProjectItems.Select(i => i.Sha256)).Concat(batch.ProjectVersions.SelectMany(v => v.Files).Select(f => f.Sha256)).Distinct().Where(local.Blobs.Exists).ToList();
            if (hashes.Count > 0)
            {
                var missing = await SendAsync<List<string>>(() => new HttpRequestMessage(HttpMethod.Post, "api/sync/missing") { Content = JsonContent.Create(hashes) }, ct);
                foreach (var sha in missing.Intersect(hashes))
                {
                    await SendAsync<object?>(() => new HttpRequestMessage(HttpMethod.Put, "api/blobs/" + sha) { Content = new ByteArrayContent(local.Blobs.Read(sha)) }, ct);
                    files++;
                }
            }
            var response = await SendAsync<PushResponse>(() => new HttpRequestMessage(HttpMethod.Post, "api/sync/push") { Content = JsonContent.Create(batch), Headers = { { Repository.BatchHeader, name } } }, ct);
            warnings.AddRange(response.Rejected.Select(r => r.Reason).Distinct());
            // A refused record stays unsent, so that it is tried again next time, unless the server's own copy replaces it.
            var restored = response.Restore.Devices.Select(d => d.Id).Concat(response.Restore.Revisions.Select(r => r.Id)).Concat(response.Restore.Pictures.Select(p => p.Id))
                .Concat(response.Restore.Projects.Select(p => p.Id)).Concat(response.Restore.ProjectItems.Select(i => i.Id)).Concat(response.Restore.ProjectVersions.Select(v => v.Id)).Concat(response.Restore.Marks.Select(m => m.Id)).ToHashSet();
            var keep = response.Rejected.Select(r => r.Id).Where(id => !restored.Contains(id)).ToHashSet();
            refused.UnionWith(keep);
            local.MarkSent(marks, keep);
            if (response.Restore.Count > 0) local.ApplyPull(response.Restore, null, force: true);
            records += batch.Count;
        }
        return (records, files);
    }

    private async Task<int> PullAsync(Repository local, IProgress<string>? progress, CancellationToken ct)
    {
        var received = 0;
        for (var more = true; more;)
        {
            var cursor = long.TryParse(local.GetSetting("sync_cursor"), out var c) ? c : 0;
            var response = await SendAsync<PullResponse>(() => new HttpRequestMessage(HttpMethod.Get, $"api/sync/changes?cursor={cursor}"), ct);
            if (response.Changes.Count > 0 || response.Cursor != cursor) local.ApplyPull(response.Changes, response.Cursor);
            received += response.Changes.Count;
            more = response.More && response.Cursor > cursor;
            if (received > 0) progress?.Report($"Received {received} changes");
        }
        return received;
    }

    /// <summary>Fetches contents, and says how many the server could not give.</summary>
    public async Task<(int Done, int Failed)> DownloadAsync(Repository local, IReadOnlyCollection<string> missing, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        int done = 0, failed = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (sha, token) =>
        {
            using var response = await RawAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/blobs/" + sha), token);
            if (response.StatusCode == HttpStatusCode.NotFound) { Interlocked.Increment(ref failed); return; }
            await EnsureAsync(response, token);
            var data = await response.Content.ReadAsByteArrayAsync(token);
            if (Identity.Sha256(data) != sha) { Interlocked.Increment(ref failed); return; }
            local.Blobs.Save(data);
            var count = Interlocked.Increment(ref done);
            if (count % 10 == 0 || count == missing.Count) progress?.Report($"Downloading files: {count} of {missing.Count}");
        });
        return (done, failed);
    }

    /// <summary>
    /// The apps that the server offers. Servers before 2.3 offer none. If this app knows the key of the publisher, the list has to be
    /// signed, and then it does not matter which way the installers come.
    /// </summary>
    public async Task<AppList?> GetAppsAsync(CancellationToken ct = default)
    {
        using var response = await RawAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/apps"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, ct);
        AppList? apps;
        try { apps = await response.Content.ReadFromJsonAsync<AppList>(ct); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return null; }
        if (apps is null || apps.Files.Count == 0 || !_releaseKey.IsSet) return apps;
        if (!_releaseKey.HasSigned(apps.Manifest, apps.Signature) || UpdateFiles.Parse<ReleaseManifest>(System.Text.Encoding.UTF8.GetString(apps.Manifest!)) is not { } signed || signed.Version != apps.Version)
            throw new DeviceRepoException("The installers on the server are not signed by the publisher of this app, so they are not used.");
        // The names and checksums come from what was signed, not from what the server says.
        return apps with { Files = [.. signed.Files.Where(f => apps.Files.Any(o => o.Name == f.Name))] };
    }

    /// <summary>Saves the installer of an app in a folder and checks that it arrived whole. Returns its path.</summary>
    public async Task<string> DownloadAppAsync(ReleaseFile file, string folder, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!UpdateFiles.IsFileName(file.Name)) throw new DeviceRepoException("The server sent a file name that is not allowed.");
        if (!_releaseKey.IsSet && !IsProtected(_http.BaseAddress!.AbsoluteUri))
            throw new DeviceRepoException("The connection to the server is not encrypted, so someone could exchange the installer on the way. Open the web page of the server with its https address and choose Get the app, or connect this app with that address.");
        using var response = await RawAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/apps/" + file.Name), ct, HttpCompletionOption.ResponseHeadersRead);
        await EnsureAsync(response, ct);
        var target = Path.Combine(folder, file.Name);
        var part = target + ".part";
        try
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(part, FileMode.Create))
            {
                var buffer = new byte[1 << 17];
                long done = 0;
                for (int read, shown = -1; (read = await input.ReadAsync(buffer, ct)) > 0;)
                {
                    if ((done += read) > file.Size) break;
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    var percent = (int)(done * 100 / file.Size);
                    if (percent != shown) progress?.Report($"Downloading {percent}%");
                    shown = percent;
                }
            }
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256.ToLowerInvariant()) throw new DeviceRepoException("The download was damaged on the way. Try again.");
            File.Move(part, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException) { throw new DeviceRepoException("The download broke off. Try again."); }
        finally { File.Delete(part); }
    }

    private async Task<T> SendAsync<T>(Func<HttpRequestMessage> request, CancellationToken ct)
    {
        using var response = await RawAsync(request, ct);
        await EnsureAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return default!;
        try { return (await response.Content.ReadFromJsonAsync<T>(ct))!; }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new DeviceRepoException("That address answered, but it is not an OpenFieldHub server.");
        }
    }

    private async Task<HttpResponseMessage> RawAsync(Func<HttpRequestMessage> request, CancellationToken ct, HttpCompletionOption until = HttpCompletionOption.ResponseContentRead)
    {
        using var message = request();
        try { return await _http.SendAsync(message, until, ct); }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError && _certificate.Refused is { } refused) { throw refused; }
        catch (HttpRequestException ex) { throw new DeviceRepoException(Explain(ex.HttpRequestError)); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new DeviceRepoException("The server took too long to answer."); }
    }

    private string Explain(HttpRequestError error)
    {
        var host = _http.BaseAddress!.Authority;
        return error switch
        {
            HttpRequestError.NameResolutionError => $"No computer named {_http.BaseAddress.Host} was found. Check the server address and the network.",
            HttpRequestError.SecureConnectionError => $"A secure connection to {host} could not be made. Check that the address and the port are the ones for HTTPS, which usually has port 18443.",
            HttpRequestError.ResponseEnded or HttpRequestError.InvalidResponse => $"{host} answered, but not as an OpenFieldHub server. Check the address and port.",
            _ => $"The server at {host} does not answer. It may be off, or out of reach from this network{(_http.BaseAddress.Scheme == "http" ? ", or accept only https" : "")}.",
        };
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string? message = null;
        try { message = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("error").GetString(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or NotSupportedException or InvalidOperationException) { }
        if (response.StatusCode == HttpStatusCode.Unauthorized && message is null) throw new SignInRequiredException();
        throw new DeviceRepoException(message ?? $"The server answered with an error ({(int)response.StatusCode}).");
    }
}
