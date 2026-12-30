using System.Text.Json;
using DeviceRepo.Core.Sync;

namespace DeviceRepo.Core.Storage;

/// <summary>The catalogues that this library copies from. Each app and each server has its own list, and none of it is synced.</summary>
public sealed partial class Repository
{
    private const string CataloguesKey = "catalogues";
    private const int MostCatalogues = 20;
    private readonly Lock _listing = new();

    public List<Catalogue> GetCatalogues() => GetSetting(CataloguesKey) is { } json ? JsonSerializer.Deserialize<List<Catalogue>>(json)! : [];
    public Catalogue GetCatalogue(string id) => GetCatalogues().FirstOrDefault(c => c.Id == id) ?? throw new NotFoundException("That catalogue is not in the list any more.");

    public Catalogue AddCatalogue(string url, string? certificate, string? author)
    {
        lock (_listing)
        {
            var (all, address) = (GetCatalogues(), CatalogueClient.Address(url));
            var before = all.FirstOrDefault(c => c.Url == address);
            if (before is not null && before.Certificate == certificate) return before;
            if (before is null && all.Count >= MostCatalogues) throw new DeviceRepoException($"The list can have {MostCatalogues} catalogues.");
            var made = new Catalogue(before?.Id ?? Identity.New(), address, certificate);
            SetSetting(CataloguesKey, JsonSerializer.Serialize<List<Catalogue>>([.. all.Where(c => c.Id != made.Id), made]));
            if (_isServer) Audit(author, "changed a setting", $"The catalogue {made.Name} was added");
            return made;
        }
    }

    public void RemoveCatalogue(string id, string? author)
    {
        lock (_listing)
        {
            var gone = GetCatalogue(id);
            SetSetting(CataloguesKey, JsonSerializer.Serialize<List<Catalogue>>([.. GetCatalogues().Where(c => c.Id != id)]));
            if (_isServer) Audit(author, "changed a setting", $"The catalogue {gone.Name} was removed");
        }
    }

    /// <summary>Which of these devices the library has.</summary>
    public HashSet<string> HasDevices(IEnumerable<string> ids)
    {
        using var db = Open();
        return [.. Query(db, null, "SELECT id FROM devices WHERE deleted = 0 AND id IN (SELECT value FROM json_each($ids))", r => r.GetString(0), ("$ids", JsonSerializer.Serialize(ids)))];
    }
}
