using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using Microsoft.AspNetCore.HttpOverrides;

namespace DeviceRepo.Server;

/// <summary>
/// Keeps a catalogue usable when it is open to the internet: how much one address may ask for, and how large a single piece of work may be.
/// Administrators have no limits, and a workspace has none of these, because its people often share one address.
/// </summary>
public sealed class Limits : IDisposable
{
    /// <summary>A larger file can only be downloaded. Showing or comparing it would take the server too much memory.</summary>
    public const long MostToShow = 8 << 20, MostToCompare = 2 << 20;
    /// <summary>Each check of a password takes a processor for a while on purpose.</summary>
    private const int PasswordsAtOnce = 4;
    private readonly PartitionedRateLimiter<string> _requests, _heavy;
    private readonly SemaphoreSlim _passwords = new(PasswordsAtOnce);
    private readonly long _exportBytes;
    private readonly int _exportDevices;
    private readonly Repository _library;

    public Limits(IConfiguration settings, Repository library)
    {
        _library = library;
        int Number(string key, int normal) => int.TryParse(settings[key], out var n) && n > 0 ? n : normal;
        // A page of the list can show 200 pictures, so a short burst is normal.
        var perMinute = Number("VISITOR_REQUESTS", 300);
        _requests = Buckets(perMinute * 2, perMinute);
        _heavy = Buckets(Number("VISITOR_DOWNLOADS", 10) * 2, Number("VISITOR_DOWNLOADS", 10));
        _exportDevices = Number("VISITOR_EXPORT_DEVICES", 500);
        _exportBytes = Number("VISITOR_EXPORT_MB", 500) * 1024L * 1024;
    }

    private static PartitionedRateLimiter<string> Buckets(int most, int perMinute) => PartitionedRateLimiter.Create<string, string>(from => RateLimitPartition.GetTokenBucketLimiter(from,
        _ => new TokenBucketRateLimiterOptions { TokenLimit = most, TokensPerPeriod = Math.Max(1, perMinute / 6), ReplenishmentPeriod = TimeSpan.FromSeconds(10), QueueLimit = 0 }));

    private bool Applies(HttpContext http) => _library.IsDemo || _library.IsCatalogue && http.IsVisitor();

    public void CountRequest(HttpContext http) => Count(http, _requests);
    /// <summary>For zips and comparisons, which cost far more than other requests.</summary>
    public void CountHeavy(HttpContext http) => Count(http, _heavy);

    private void Count(HttpContext http, PartitionedRateLimiter<string> limiter)
    {
        if (!Applies(http)) return;
        using var lease = limiter.AttemptAcquire(Network(http.Connection.RemoteIpAddress));
        if (lease.IsAcquired) return;
        http.Response.Headers.RetryAfter = "10";
        throw new Refused(429, "Too many requests from your address. Wait a moment, then try again.");
    }

    public void CheckSize(HttpContext http, long most, params IEnumerable<string?> contents)
    {
        if (Applies(http) && contents.OfType<string>().Any(sha => _library.Blobs.Length(sha) > most)) throw new DeviceRepoException($"This file is larger than {most >> 20} MB, so it can only be downloaded.");
    }

    public void CheckExport(HttpContext http, List<string> devices, ExportOptions options)
    {
        if (!Applies(http)) return;
        if (devices.Count > _exportDevices) throw new DeviceRepoException($"One download can have up to {_exportDevices} devices, and this has {devices.Count}. Narrow the search or select fewer.");
        var needed = _library.NeededForExport(devices, options);
        if (needed.Files.Concat(needed.Supporting).Sum(_library.Blobs.Length) > _exportBytes) throw new DeviceRepoException($"One download can have up to {_exportBytes >> 20} MB. Select fewer devices, or leave out the manuals.");
    }

    /// <summary>
    /// Lets only a few strangers at a time have a password checked, however many addresses they come from. Who has signed in from this
    /// address before does not have to wait for them.
    /// </summary>
    public IDisposable? BeginPassword(bool known)
    {
        if (!_library.IsCatalogue || known) return null;
        if (!_passwords.Wait(0)) throw new Refused(503, "Too many people are signing in at the moment. Try again in a few seconds.");
        return new Turn(_passwords);
    }

    private sealed class Turn(SemaphoreSlim passwords) : IDisposable { public void Dispose() => passwords.Release(); }

    public void Dispose() { _requests.Dispose(); _heavy.Dispose(); _passwords.Dispose(); }

    /// <summary>What counts as one address. With IPv6 everyone has a whole network of them, the first 64 bits.</summary>
    public static string Network(IPAddress? address)
    {
        if (address is null) return "";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>
    /// Reads TRUSTED_PROXY: the addresses of reverse proxies in front of the server. Only they may say who is behind them, because anyone can
    /// send the header.
    /// </summary>
    public static ForwardedHeadersOptions? Proxies(string? setting)
    {
        var parts = (setting ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = null };
        options.KnownProxies.Clear(); options.KnownIPNetworks.Clear();
        foreach (var part in parts)
        {
            if (IPAddress.TryParse(part, out var one)) options.KnownProxies.Add(one);
            else if (System.Net.IPNetwork.TryParse(part, out var many)) options.KnownIPNetworks.Add(many);
            else throw new DeviceRepoException($"TRUSTED_PROXY has \"{part}\", which is no address such as 172.18.0.5 or network such as 172.18.0.0/16.");
        }
        return options;
    }
}
