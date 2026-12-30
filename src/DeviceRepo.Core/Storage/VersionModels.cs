namespace DeviceRepo.Core.Storage;

/// <summary>
/// A project as it was when someone saved a version: its details and its files, by checksum. It never changes afterwards, except that
/// the server gives it the next number if someone else saved a version under the same one first.
/// </summary>
public sealed record ProjectVersion
{
    public const int MostInComment = 1000;

    public string Id { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public int Major { get; init; }
    public int Minor { get; init; }
    public string? Comment { get; init; }
    /// <summary>The details of the project, with empty texts for those that were not set. Access is not one of them.</summary>
    public ProjectChanges Details { get; init; } = new();
    public List<ProjectVersionFile> Files { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public string? CreatedBy { get; init; }
    public bool Deleted { get; init; }
    public long Seq { get; init; }

    [System.Text.Json.Serialization.JsonIgnore] public string Number => $"{Major}.{Minor}";
}

/// <param name="Installed">Null in versions from before schema 6 and from older apps, which know nothing about it. Empty if none was entered.</param>
public sealed record ProjectVersionFile(string? DeviceId, string? RevisionId, string FileName, string Sha256, long Size, string? Note, string? Installed = null);

/// <param name="Changes">What is different from the version before it that is still there, in words. Empty for the oldest one.</param>
public sealed record ProjectVersionSummary(string Id, string Number, string? Comment, DateTimeOffset CreatedAt, string? CreatedBy, int FileCount, List<string> Changes);

/// <summary>Someone asks the administrators to delete a shared project that is not their own.</summary>
/// <param name="State">One of <see cref="RequestStates"/>.</param>
public sealed record DeletionRequest(string Id, string ProjectId, string Project, string? Owner, string User, string? Reason, DateTimeOffset At, string State, string? DecidedBy, DateTimeOffset? DecidedAt, string? Answer);

public static class RequestStates
{
    public const string Open = "open", Deleted = "deleted", Refused = "refused";
}
