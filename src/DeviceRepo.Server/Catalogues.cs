using System.Net;
using System.Net.Sockets;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using IPNetwork = System.Net.IPNetwork;

namespace DeviceRepo.Server;

public sealed record CatalogueAddress(string? Url);
public sealed record CatalogueCopy(bool Extras);

/// <summary>
/// Reaches catalogues for the people of a workspace. Someone chooses the address, and the server may be able to reach machines that they
/// cannot. So it only connects to addresses that are on the internet, and to those that CATALOGUE_NETWORKS allows.
/// </summary>
public sealed class Catalogues : IDisposable
{
    private readonly SocketsHttpHandler _handler;
    private readonly List<IPNetwork> _allowed = [];
    private readonly SemaphoreSlim _copying = new(2);

    public Catalogues(IConfiguration settings)
    {
        foreach (var part in (settings["CATALOGUE_NETWORKS"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(part, out var one)) _allowed.Add(new IPNetwork(one, one.GetAddressBytes().Length * 8));
            else if (IPNetwork.TryParse(part, out var many)) _allowed.Add(many);
            else throw new DeviceRepoException($"CATALOGUE_NETWORKS has \"{part}\", which is no address such as 10.0.0.5 or network such as 10.0.0.0/8.");
        }
        // A proxy would look up the name itself, and the check of the address would mean nothing.
        _handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectCallback = Connect };
    }

    public CatalogueClient Open(Catalogue catalogue) => new(catalogue, _handler);

    public async Task<IDisposable> BeginCopy(CancellationToken stop)
    {
        if (!await _copying.WaitAsync(TimeSpan.FromSeconds(60), stop)) throw new Refused(503, "The server is copying for others at the moment. Try again soon.");
        return new Turn(_copying);
    }

    /// <summary>The addresses are looked up once and then used, so that a name cannot mean another machine after the check.</summary>
    private async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken stop)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, stop);
        if (addresses.Where(MayReach).ToArray() is not { Length: > 0 } open)
            throw new DeviceRepoException($"{context.DnsEndPoint.Host} is not on the internet. To allow a catalogue in your own network, set CATALOGUE_NETWORKS on the server.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(open, context.DnsEndPoint.Port, stop); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }

    private bool MayReach(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return _allowed.Any(n => n.Contains(address)) || IsPublic(address);
    }

    private static readonly IPNetwork[] NotPublic = [.. new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        // Inside the part of IPv6 that is public: tunnels, which can carry any IPv4 address, and examples.
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20",
    }.Select(IPNetwork.Parse)];
    private static readonly IPNetwork PublicIPv6 = IPNetwork.Parse("2000::/3");

    /// <summary>Whether an address is one of the internet. What is not known to be one is not.</summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return (address.AddressFamily == AddressFamily.InterNetwork || PublicIPv6.Contains(address)) && !NotPublic.Any(n => n.Contains(address));
    }

    private sealed class Turn(SemaphoreSlim copying) : IDisposable { public void Dispose() => copying.Release(); }
    public void Dispose() { _handler.Dispose(); _copying.Dispose(); }
}

/// <summary>Searching other catalogues from a workspace, and copying from them. Administrators choose which ones.</summary>
internal static class CatalogueEndpoints
{
    public static void MapCatalogues(this WebApplication app)
    {
        var api = app.MapGroup("/api/catalogues").DisableAntiforgery();
        api.MapGet("", (Repository repo) => repo.GetCatalogues().Select(c => new { c.Id, c.Name, c.Url }));
        api.MapPost("", async (CatalogueAddress body, HttpContext http, Repository repo, Catalogues catalogues) =>
        {
            using (var client = catalogues.Open(new Catalogue("", CatalogueClient.Address(body.Url)))) await client.CheckAsync(http.RequestAborted);
            return repo.AddCatalogue(body.Url!, null, http.User().UserName);
        }).ForAdministrators().NotInCatalogue();
        api.MapDelete("/{id}", (string id, HttpContext http, Repository repo) => { repo.RemoveCatalogue(id, http.User().UserName); return Results.NoContent(); }).ForAdministrators().NotInCatalogue();

        api.MapGet("/{id}/devices", async (string id, string? text, int? offset, HttpContext http, Repository repo, Catalogues catalogues) =>
        {
            using var client = catalogues.Open(repo.GetCatalogue(id));
            var page = await client.SearchAsync(text, offset ?? 0, ct: http.RequestAborted);
            var here = repo.HasDevices(page.Items.Select(d => d.Id));
            return new { page.Total, items = page.Items.Select(d => new { d.Id, d.Format, d.Vendor, d.Model, d.Ident, d.Trust, d.UpdatedAt, here = here.Contains(d.Id) }) };
        });
        api.MapPost("/{id}/devices/{device}/copy", async (string id, string device, CatalogueCopy body, HttpContext http, Repository repo, Catalogues catalogues) =>
        {
            using var client = catalogues.Open(repo.GetCatalogue(id));
            using var turn = await catalogues.BeginCopy(http.RequestAborted);
            return await client.CopyAsync(repo, device, body.Extras, http.User().UserName, http.User().IsAdmin, http.RequestAborted);
        });
    }
}
