using System.Net;
using System.Text.Json;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Core.Sync;

/// <summary>A catalogue that device files are copied from.</summary>
/// <param name="Certificate">The fingerprint of a certificate that a person confirmed although the system does not trust it.</param>
public sealed record Catalogue(string Id, string Url, string? Certificate = null)
{
    /// <summary>The address and not a name that the catalogue gives itself, because anyone can choose any name.</summary>
    public string Name => new Uri(Url) is var uri ? (uri.Authority + uri.AbsolutePath).TrimEnd('/') : Url;
}

/// <param name="Problems">What was left out, in sentences for people.</param>
public sealed record CopyReport(string DeviceId, List<ImportResult> Files, int Extras, List<string> Problems);

/// <summary>
/// Reads another server that is a catalogue, without signing in. Everything that comes from there is treated as a file from a stranger:
/// it has a largest size, is checked against its checksum, and goes the same way as a file that someone adds by hand.
/// </summary>
public sealed class CatalogueClient : IDisposable
{
    private const int MostText = 20 << 20, MostFiles = 200, MostExtras = 50;
    private const long MostExtraBytes = 200L << 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);
    private readonly HttpClient _http;
    private readonly CertificateCheck _certificate;
    private readonly Catalogue _catalogue;

    /// <param name="handler">Decides which addresses may be reached. Without one, all that this computer can.</param>
    public CatalogueClient(Catalogue catalogue, HttpMessageHandler? handler = null)
    {
        _catalogue = catalogue;
        _certificate = new CertificateCheck(catalogue.Certificate);
        // It never follows to another address. That one could be a machine that only this computer can reach.
        _http = handler is null ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8), SslOptions = { RemoteCertificateValidationCallback = _certificate.Accept } }) : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri(catalogue.Url);
        _http.Timeout = TimeSpan.FromSeconds(60);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The address in the form in which it is kept.</summary>
    public static string Address(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 300) throw new DeviceRepoException("Enter the address of the catalogue, for example https://example.com/repo.");
        var address = SyncClient.NormaliseUrl(url);
        if (new Uri(address).UserInfo.Length > 0) throw new DeviceRepoException("The address must not have a user name in it.");
        if (!SyncClient.IsProtected(address)) throw new DeviceRepoException("The address has to start with https://, so that nobody can change the files on the way.");
        return address;
    }

    public async Task CheckAsync(CancellationToken ct = default)
    {
        var info = await GetAsync<ServerInfo>("api/info", ct);
        if (info.Mode != ServerModes.Catalogue) throw new DeviceRepoException($"{_catalogue.Name} is not a catalogue. If it is a workspace, connect the app to it instead.");
        if (!info.Visitors) throw new DeviceRepoException($"{_catalogue.Name} is only open to people with an account, so nothing can be copied from it here. Sign in to it in a browser.");
    }

    public async Task<DevicePage> SearchAsync(string? text, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        var page = await GetAsync<DevicePage>($"api/devices?text={Uri.EscapeDataString(text ?? "")}&offset={Math.Max(0, offset)}&limit={Math.Clamp(limit, 1, 100)}", ct);
        return page.Items is null || page.Items.Any(d => d?.Id is null || d.Format is null || d.Trust is null || d.Languages is null || d.Variants is null) ? throw NoCatalogue() : page;
    }

    public async Task<DeviceDetail> GetDeviceAsync(string id, CancellationToken ct = default)
    {
        var d = await GetAsync<DeviceDetail>("api/devices/" + Uri.EscapeDataString(id), ct);
        if (d.Device?.Id is null || d.Lines is null || d.Pictures is null || d.Documents is null || d.Trust is null || d.Trust.Values.Any(t => t?.State is null)
            || d.Lines.Any(l => l?.Revisions is null || l.CurrentId is null || l.Revisions.Any(r => r?.Id is null || r.FileName is null || !BlobStore.IsValidName(r.Sha256))) || d.Pictures.Concat(d.Documents).Any(a => a?.FileName is null)) throw NoCatalogue();
        return d;
    }

    /// <summary>
    /// Copies the current files of a device, each with its latest community variant. The library checks each one itself, and nothing comes over as Internal Verified, because that
    /// is a word of the administrators there. What was said there is kept as a note.
    /// </summary>
    /// <param name="extras">Whether to copy pictures and manuals as well.</param>
    public async Task<CopyReport> CopyAsync(Repository library, string id, bool extras, string author, bool mayPutBack, CancellationToken ct = default)
    {
        var there = await GetDeviceAsync(id, ct);
        // The current file, and the latest community variant of the same version.
        var files = there.Lines.SelectMany(l => l.Revisions.Where(r => r.Id == l.CurrentId)
            .SelectMany(c => l.Revisions.Where(r => r.Id != c.Id && r.Origin == Origins.Modified && r.SourceVersion == c.SourceVersion && l.EndIds?.Contains(r.Id) == true).Take(1).Prepend(c)).Select(r => (Line: l, Revision: (Revision?)r))).ToList();
        if (files.Count is 0 or > MostFiles) throw new DeviceRepoException("This device has no files that can be copied.");
        var (results, problems) = (new List<ImportResult>(), new List<string>());
        foreach (var (line, r) in files)
        {
            var name = SafeName(r!.FileName);
            // An archive would be unpacked, and then its contents would not be what the checksum stands for.
            if (name is null || !DeviceFileParser.IsKnownDeviceFile(name) && DeviceFileParser.IsDocument(name) | DeviceFileParser.IsImage(name) | name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { problems.Add("A file was left out because its name is not one of a device file."); continue; }
            var data = await FileAsync($"api/revisions/{Uri.EscapeDataString(r.Id)}/file", r.Sha256, name, ZipLimits.MaxEntryBytes, ct);
            var state = there.Trust.GetValueOrDefault(r.Id)?.State ?? TrustStates.Unverified;
            var edited = r.Origin == Origins.Modified;
            var result = library.Import([new InputFile(name, data)], new ImportOptions
            {
                Author = author, MayPutBack = mayPutBack, Variant = line.Variant, Modified = edited, Community = r.CommunityMajor > 0 ? (r.CommunityMajor, r.CommunityMinor, r.CommunityBase) : null, Vendor = there.Device.Vendor, Model = there.Device.Model, Ident = there.Device.Ident,
                Notes = $"Copied from {_catalogue.Url} on {DateTimeOffset.UtcNow:yyyy-MM-dd}, where it was {TrustStates.Label(state)}. SHA-256 {r.Sha256}",
            }).Single();
            results.Add(result);
            if (result.RevisionId is null) { problems.Add($"{name}: {result.Message}"); continue; }
            if (result.Status != ImportStatus.Duplicate) TakeState(library, result, state, edited, author);
        }
        var device = results.FirstOrDefault(r => r.DeviceId is not null)?.DeviceId ?? throw new DeviceRepoException(problems.FirstOrDefault() ?? "Nothing could be copied.");
        return new CopyReport(device, results, extras ? await CopyExtrasAsync(library, there, device, author, mayPutBack, problems, ct) : 0, problems);
    }

    private void TakeState(Repository library, ImportResult copied, string state, bool edited, string author)
    {
        // What someone here has said about this exact file before counts more.
        if (library.GetDevice(copied.DeviceId!).Trust.GetValueOrDefault(copied.RevisionId!) is not { SetBy: null } here || here.State == TrustStates.Verified) return;
        var (mine, note) = state switch
        {
            TrustStates.Verified => (TrustStates.Unverified, $"Internal Verified on {_catalogue.Name}, not checked here"),
            TrustStates.Vendor when !edited => (TrustStates.Vendor, $"Copied from {_catalogue.Name}"),
            TrustStates.Draft => (TrustStates.Draft, $"Copied from {_catalogue.Name}"),
            _ => (TrustStates.Unverified, $"Copied from {_catalogue.Name}"),
        };
        library.SetTrust([copied.RevisionId!], mine, note.Length > Mark.MostInText ? note[..Mark.MostInText] : note, author, mayVerify: false);
    }

    private async Task<int> CopyExtrasAsync(Repository library, DeviceDetail there, string device, string author, bool mayPutBack, List<string> problems, CancellationToken ct)
    {
        var here = library.GetDevice(device);
        var known = here.Pictures.Concat(here.Documents).Select(a => a.Sha256 ?? a.Url).ToHashSet();
        var (count, left) = (0, MostExtraBytes);
        var wanted = there.Pictures.Select(a => (Attachment: a, IsPicture: true)).Concat(there.Documents.Select(a => (Attachment: a, IsPicture: false))).Where(a => !known.Contains(a.Attachment.Sha256 ?? a.Attachment.Url)).ToList();
        if (wanted.Count > MostExtras) problems.Add($"Only the first {MostExtras} pictures and manuals were copied.");
        foreach (var (a, isPicture) in wanted.Take(MostExtras))
        {
            try
            {
                if (a.Sha256 is null)
                {
                    if (isPicture) library.LinkPicture(device, a.Url ?? "", a.Caption, author, mayPutBack); else library.LinkDocument(device, a.Url ?? "", a.Caption, author, mayPutBack);
                }
                else
                {
                    var name = SafeName(a.FileName);
                    if (name is null || !BlobStore.IsValidName(a.Sha256) || !(isPicture ? DeviceFileParser.IsImage(name) : DeviceFileParser.IsDocument(name))) throw new DeviceRepoException("It is not a picture or a manual.");
                    var data = await FileAsync("api/blobs/" + a.Sha256, a.Sha256, name, Math.Min(left, ZipLimits.MaxEntryBytes), ct);
                    left -= data.LongLength;
                    if (isPicture) library.AddPicture(device, name, data, a.Caption, author, mayPutBack); else library.AddDocument(device, name, data, a.Caption, author, mayPutBack);
                }
                count++;
            }
            catch (DeviceRepoException ex) { problems.Add($"{SafeName(a.FileName) ?? "A picture or manual"} was left out. {ex.Message}"); }
        }
        return count;
    }

    private static string? SafeName(string name)
    {
        name = Path.GetFileName(name.Replace('\\', '/')).Trim();
        return name.Length is 0 or > 255 || name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ? null : name;
    }

    // ---------------------------------------------------------------- the connection

    private async Task<byte[]> FileAsync(string path, string sha, string name, long most, CancellationToken ct)
    {
        var data = await ReadAsync(path, most, name, ct);
        return Identity.Sha256(data) == sha ? data : throw new DeviceRepoException($"{name} did not arrive as the catalogue describes it. Try again.");
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        var data = await ReadAsync(path, MostText, "The answer", ct);
        try { return JsonSerializer.Deserialize<T>(data, Json) ?? throw NoCatalogue(); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { throw NoCatalogue(); }
    }

    private DeviceRepoException NoCatalogue() => new($"{_catalogue.Name} answered, but not as an OpenFieldHub catalogue. Check the address.");

    private async Task<byte[]> ReadAsync(string path, long most, string what, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Longest);
        try
        {
            using var response = await _http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if ((int)response.StatusCode is >= 300 and < 400) throw new DeviceRepoException($"{_catalogue.Name} leads on to another address. Enter that one.");
            if (response.StatusCode == HttpStatusCode.NotFound) throw new NotFoundException($"{_catalogue.Name} does not have this, or is not a catalogue.");
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new DeviceRepoException($"{_catalogue.Name} asks to wait a moment. Try again in a minute.");
            if (!response.IsSuccessStatusCode) throw new DeviceRepoException($"{_catalogue.Name} answered with an error ({(int)response.StatusCode}).");
            if (response.Content.Headers.ContentLength > most) throw TooLarge();
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
            using var all = new MemoryStream();
            var buffer = new byte[1 << 16];
            for (int read; (read = await body.ReadAsync(buffer, limit.Token)) > 0;)
            {
                // The size that was announced may be missing or wrong.
                if (all.Length + read > most) throw TooLarge();
                all.Write(buffer, 0, read);
            }
            return all.ToArray();
        }
        catch (HttpRequestException) when (_certificate.Refused is { } refused) { throw refused; }
        catch (HttpRequestException ex) when (ex.InnerException is DeviceRepoException reason) { throw new DeviceRepoException(reason.Message); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { throw new DeviceRepoException($"{_catalogue.Name} cannot be reached at the moment. Check the address and the network."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new DeviceRepoException($"{_catalogue.Name} took too long to answer."); }
        DeviceRepoException TooLarge() => new($"{what} is larger than {Math.Max(1, most >> 20)} MB.");
    }
}
