using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>What a server is for.</summary>
public static class ServerModes
{
    /// <summary>Everyone who can sign in works on the library and on projects.</summary>
    public const string Workspace = "workspace";
    /// <summary>Everyone can look at the library, only administrators change it, and there are no projects.</summary>
    public const string Catalogue = "catalogue";
    /// <summary>A catalogue that only people with an account can look at. Only a setting: the server and its clients treat it as a catalogue that is closed to visitors.</summary>
    /// <remarks>A mode and not a setting of its own, because a server or a docker-compose.yml that does not know it must not open the catalogue instead.</remarks>
    public const string PrivateCatalogue = "private-catalogue";

    /// <summary>Everyone can try the library without an account, each on a copy of their own that is deleted again. The devices are made up.</summary>
    public const string Demo = "demo";

    /// <summary>Reads the setting. A typing mistake must not open a workspace or close a catalogue, so it is an error.</summary>
    public static string Read(string? setting) => setting?.Trim().ToLowerInvariant() switch
    {
        null or "" or Workspace => Workspace,
        Catalogue => Catalogue,
        PrivateCatalogue => PrivateCatalogue,
        Demo => Demo,
        _ => throw new DeviceRepoException($"SERVER_MODE is \"{setting}\", but it has to be \"{Workspace}\", \"{Catalogue}\", \"{PrivateCatalogue}\" or \"{Demo}\"."),
    };
}

/// <summary>
/// On the server: the two modes. A catalogue leaves the projects that a workspace made where they are. Nothing about them is shown, and
/// nothing about them runs out, so that all of them are there again once the server is a workspace.
/// </summary>
public sealed partial class Repository
{
    private const string ModeKey = "server_mode";
    /// <summary>What belongs to projects in the table recycled.</summary>
    private const string ProjectKinds = $"('{RecycleKinds.Project}', '{RecycleKinds.Version}')";

    /// <summary>For the queries of the recycle bin: a catalogue neither shows deleted projects nor removes them for good.</summary>
    private string WithoutProjects(string kind = "kind") => IsCatalogue ? $" AND {kind} NOT IN {ProjectKinds}" : "";

    public string Mode { get; private set; } = ServerModes.Workspace;
    public bool IsCatalogue => Mode == ServerModes.Catalogue;
    /// <summary>Has projects, as a workspace does.</summary>
    public bool IsDemo => Mode == ServerModes.Demo;
    private bool _isPrivate;
    /// <summary>Whether people can look at the library without signing in.</summary>
    public bool IsOpenToAnyone => IsCatalogue ? !_isPrivate : AllowsVisitors;

    /// <summary>Sets the mode for this run. To be called before the first request.</summary>
    public void StartAs(string mode)
    {
        var setting = ServerModes.Read(mode);
        _isPrivate = setting == ServerModes.PrivateCatalogue;
        Mode = _isPrivate ? ServerModes.Catalogue : setting;
        Write((db, tx) =>
        {
            var before = Scalar(db, tx, "SELECT value FROM meta WHERE key = $k", ("$k", ModeKey)) as string ?? ServerModes.Workspace;
            if (before == setting) return;
            Execute(db, tx, "INSERT INTO meta VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = $v", ("$k", ModeKey), ("$v", setting));
            // Nobody could restore these meanwhile, so they get their full time again.
            if (!IsCatalogue) Execute(db, tx, $"UPDATE recycled SET deleted_at = $at WHERE purged = 0 AND kind IN {ProjectKinds}", ("$at", Date(DateTimeOffset.UtcNow)));
            Audit(db, tx, null, "changed a setting", null, null, "The server is now a " + (_isPrivate ? "catalogue for people with an account" : Mode));
        });
    }

    /// <summary>Makes a library with the same contents in a folder that is not there yet, and opens it.</summary>
    public Repository CopyTo(string folder)
    {
        Directory.CreateDirectory(folder);
        using (var db = Open()) Execute(db, null, "VACUUM INTO $to", ("$to", Path.Combine(folder, "library.db")));
        var copy = new Repository(folder, _isServer);
        copy.Blobs.KeepFree = Blobs.KeepFree;
        foreach (var sha in Blobs.All()) copy.Blobs.Save(Blobs.Read(sha));
        return copy;
    }
}
