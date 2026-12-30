using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeviceRepo.Core.Updates;

/// <summary>What a file of a release is for.</summary>
public static class ReleaseKinds
{
    public const string Server = "server", WindowsSetup = "windows-setup", WindowsPortable = "windows-portable", LinuxDeb = "linux-deb", LinuxReaders = "linux-readers", LinuxTar = "linux-tar";
}

public sealed record ReleaseFile(string Name, string Kind, long Size, string Sha256);

/// <summary>The file release.json of a release, made by packaging/release-manifest.sh.</summary>
/// <param name="Updater">The <see cref="UpdateFiles.Protocol"/> that the update helper has to know. A higher one means an update by hand.</param>
/// <param name="MinimumProtocol">The oldest app that can sync with this version.</param>
public sealed record ReleaseManifest(string Version, int Updater, int MinimumProtocol, List<ReleaseFile> Files);

/// <summary>What the server asks of the update helper. The helper trusts nothing in it.</summary>
public sealed record UpdateRequest(string Id, string From, string Version, string File, string Sha256, string By, DateTimeOffset At);

public enum UpdateStep { Idle, Checking, Stopping, BackingUp, Installing, Starting, GoingBack, Done, Failed }

/// <summary>What the update helper is doing, or how the last update ended.</summary>
public sealed record UpdaterStatus
{
    public int Protocol { get; init; } = UpdateFiles.Protocol;
    public DateTimeOffset SeenAt { get; init; }
    public UpdateStep Step { get; init; }
    public UpdateRequest? Request { get; init; }
    public string? Message { get; init; }
    public string? Backup { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool Busy => Step is not (UpdateStep.Idle or UpdateStep.Done or UpdateStep.Failed);
}

/// <summary>
/// The server and the update helper have no network between them. They exchange small files: the server writes a request to
/// the downloads folder, which the helper can only read, and the helper writes its status to the backups folder, which the
/// server can only read.
/// </summary>
public static partial class UpdateFiles
{
    /// <summary>Raised when a release needs something that an older update helper cannot do.</summary>
    public const int Protocol = 1;
    public const string Request = "request.json", Status = "status.json", Manifest = "release.json", Signature = "release.json.sig";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    [GeneratedRegex(@"\A\d{1,5}\.\d{1,5}\.\d{1,5}\z")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,150}\z")] private static partial Regex NamePattern();
    public static bool IsVersion(string? value) => value is not null && VersionPattern().IsMatch(value);
    public static bool IsFileName(string? value) => value is not null && NamePattern().IsMatch(value);
    public static bool IsNewer(string? version, string than) => IsVersion(version) && IsVersion(than) && Version.Parse(version!) > Version.Parse(than);

    public static T? Parse<T>(string text) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch (JsonException) { return null; }
    }

    public static T? Read<T>(string file) where T : class
    {
        try { return new FileInfo(file) is { Exists: true, LinkTarget: null, Length: < 1_000_000 } ? Parse<T>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Reads a small file that is really there and not a link. Null if it is not.</summary>
    public static byte[]? ReadBytes(string file)
    {
        try { return new FileInfo(file) is { Exists: true, LinkTarget: null, Length: < 1_000_000 } ? File.ReadAllBytes(file) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Replaces the file in one go, so that the other side never reads half of it.</summary>
    public static void Write<T>(string file, T value)
    {
        var next = file + ".new";
        File.Delete(next);
        using (var stream = new FileStream(next, FileMode.CreateNew)) { JsonSerializer.Serialize(stream, value, Json); stream.Flush(flushToDisk: true); }
        File.Move(next, file, overwrite: true);
    }
}
