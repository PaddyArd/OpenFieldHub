using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

/// <summary>
/// A demo for everyone, with made-up devices. Nobody signs in. Everyone looks at the same library, and whoever changes something gets a copy
/// of it that only they see and that is deleted after a while. So nothing that a visitor writes ever reaches another one.
/// </summary>
public sealed class Demo : BackgroundService
{
    /// <summary>Tells the page when the visitor's copy ends, in milliseconds since 1970, or 0 if there is none.</summary>
    public const string EndsHeader = "X-DeviceRepo-Demo";
    /// <summary>What one request may bring. The made-up files are far smaller, and nothing can be uploaded.</summary>
    public const int MostInRequest = 64 * 1024;
    public const int MostChanges = 200, MostCopies = 200, MostCopiesPerNetwork = 20;
    /// <summary>How much a copy may grow. SQLite's log of recent changes alone takes up to about 4 MB, and it counts too.</summary>
    public const long MostGrowth = 6 * 1024 * 1024;
    /// <summary>A request that is still running may need the copy a little longer.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromMinutes(1);
    /// <summary>Who the changes are from. The same for everyone, because nobody says who they are.</summary>
    public static readonly Account Someone = new("Visitor", false, DateTimeOffset.UnixEpoch, null, false);

    private sealed record Copy(Repository Library, string Network, DateTimeOffset Ends, long Start) { public int Changes; }

    private readonly ConcurrentDictionary<string, Copy> _copies = new();
    private readonly List<(Copy Copy, DateTimeOffset From)> _leaving = [];
    private readonly Lock _making = new();
    private readonly Repository _shared;
    private readonly string _folder;
    private readonly TimeProvider _time;
    private readonly ILogger<Demo> _log;

    public TimeSpan Lasts { get; }

    public Demo(Repository shared, IConfiguration settings, ILogger<Demo> log, TimeProvider? time = null)
    {
        (_shared, _log, _time) = (shared, log, time ?? TimeProvider.System);
        _folder = Path.Combine(Path.GetDirectoryName(shared.Folder)!, "copies");
        Lasts = TimeSpan.FromMinutes(int.TryParse(settings["DEMO_MINUTES"], out var minutes) && minutes is > 0 and <= 24 * 60 ? minutes : 120);
    }

    /// <summary>
    /// Makes the library anew at each start, so that it always fits the program. A demo has a folder of its own in the data, and does not
    /// start beside a real library, which someone would otherwise miss.
    /// </summary>
    public static Repository MakeLibrary(string data)
    {
        if (File.Exists(Path.Combine(data, "library", "library.db"))) throw new DeviceRepoException("There is a real library in this folder. Give the demo a folder or volume of its own.");
        var folder = Path.Combine(data, "demo");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var library = new Repository(Path.Combine(folder, "library"), isServer: true);
        DemoLibrary.Fill(library, Someone.UserName);
        return library;
    }

    public int Count => _copies.Count;

    private static string Cookie(HttpContext http) => Security.IsSecure(http) ? "__Secure-devicerepo-demo" : "devicerepo-demo";

    private Copy? Find(HttpContext http, out string? token)
    {
        token = http.Request.Cookies[Cookie(http)];
        return token is { Length: 64 } && _copies.TryGetValue(token, out var copy) && copy.Ends > _time.GetUtcNow() ? copy : null;
    }

    /// <summary>Gives the request the library that it works on: the visitor's own copy, or the shared one as long as they changed nothing.</summary>
    public void Begin(HttpContext http, bool changes)
    {
        var copy = Find(http, out _);
        if (changes)
        {
            // Checked first, because a full disk stops a change halfway and with a message that helps nobody.
            if (!_shared.Blobs.HasRoom()) throw Busy();
            copy ??= Make(http);
            if (Interlocked.Increment(ref copy.Changes) > MostChanges) throw new Refused(429, $"The demo allows {MostChanges} changes. Choose Start again to get a fresh copy.");
            if (Size(copy.Library.Folder) - copy.Start > MostGrowth) throw new Refused(429, "Your copy of the demo is full. Choose Start again to get a fresh one.");
        }
        http.Response.Headers[EndsHeader] = (copy?.Ends.ToUnixTimeMilliseconds() ?? 0).ToString(CultureInfo.InvariantCulture);
        if (copy is not null) http.RequestServices = new WithLibrary(http.RequestServices, copy.Library);
    }

    private static Refused Busy() => new(503, "Many people are trying the demo at the moment, so you can only look around. Try to change something again later.");

    private static long Size(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Exists ? f.Length : 0);

    private Copy Make(HttpContext http)
    {
        var network = Limits.Network(http.Connection.RemoteIpAddress);
        // One at a time, so that the limits hold.
        lock (_making)
        {
            RemoveEnded();
            if (_copies.Count >= MostCopies || _copies.Values.Count(c => c.Network == network) >= MostCopiesPerNetwork)
                throw Busy();
            var folder = Path.Combine(_folder, Guid.NewGuid().ToString("N"));
            if (!_shared.Blobs.HasRoom(Size(_shared.Folder))) throw Busy();
            var library = _shared.CopyTo(folder);
            library.StartAs(ServerModes.Demo);
            var copy = new Copy(library, network, _time.GetUtcNow() + Lasts, Size(folder));
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            _copies[token] = copy;
            http.Response.Cookies.Append(Cookie(http), token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = Security.IsSecure(http), Path = "/", MaxAge = Lasts });
            return copy;
        }
    }

    /// <summary>Drops the visitor's copy, and with it everything that they changed.</summary>
    public void StartAgain(HttpContext http)
    {
        if (Find(http, out var token) is not null) lock (_making) Drop(token!);
        http.Response.Cookies.Delete(Cookie(http), new CookieOptions { Secure = Security.IsSecure(http), Path = "/" });
        http.Response.Headers[EndsHeader] = "0";
    }

    private void Drop(string token) { if (_copies.TryRemove(token, out var copy)) _leaving.Add((copy, _time.GetUtcNow() + Rest)); }

    /// <summary>Deletes the copies whose time is over.</summary>
    public void RemoveEnded()
    {
        lock (_making)
        {
            var now = _time.GetUtcNow();
            foreach (var (token, copy) in _copies) if (copy.Ends <= now) Drop(token);
            foreach (var entry in _leaving.Where(l => l.From <= now).ToList())
            {
                entry.Copy.Library.Dispose();
                try { Directory.Delete(entry.Copy.Library.Folder, true); _leaving.Remove(entry); }
                catch (DirectoryNotFoundException) { _leaving.Remove(entry); }
                // Still in use, so it is tried again the next time.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning("A copy of the demo could not be deleted yet. {Reason}", ex.Message); }
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                try { RemoveEnded(); }
                catch (Exception ex) { _log.LogError(ex, "Old copies of the demo could not be removed."); }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The services of a request, with another library.</summary>
    private sealed class WithLibrary(IServiceProvider all, Repository library) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(Repository) ? library : all.GetService(type);
    }
}

internal static class DemoEndpoints
{
    public static void MapDemo(this WebApplication app)
    {
        app.MapGet("/api/demo", (Demo demo, SignUpSettings settings) => new { minutes = (int)demo.Lasts.TotalMinutes, privacy = settings.PrivacyUrl }).InDemo();
        app.MapDelete("/api/demo", (HttpContext http, Demo demo) => { demo.StartAgain(http); return Results.NoContent(); }).InDemo(changes: false);
    }
}
