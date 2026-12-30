namespace DeviceRepo.Core.Storage;

public static class Access
{
    /// <summary>Who may use a project besides its owner and the administrators.</summary>
    public const string Private = "private", View = "view", Edit = "edit";
    public static bool IsValid(string? value) => value is Private or View or Edit;
}

/// <summary>A named set of device files for one engineering job.</summary>
public sealed record Project
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Number { get; init; }
    public string? Customer { get; init; }
    /// <summary>Came with schema 3, like <see cref="Area"/> and <see cref="Plc"/>. In the app, null means that nothing is known and empty means that someone cleared it.</summary>
    public string? Site { get; init; }
    /// <summary>The process or the area of the plant.</summary>
    public string? Area { get; init; }
    /// <summary>The name or number of the PLC.</summary>
    public string? Plc { get; init; }
    public string? Description { get; init; }
    /// <summary>Null for projects made in an app that has never signed in.</summary>
    public string? Owner { get; init; }
    public string Access { get; init; } = Storage.Access.Private;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }
    public bool Deleted { get; init; }
    public long Seq { get; init; }
    /// <summary>Only in what the server sends to apps: others could use it at some time, so only an administrator deletes it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool WasShared { get; init; }

    /// <summary>
    /// Takes the details that an app did not send from the server's own copy. Apps before schema 3 do not know them, and an app that
    /// was updated with unsent changes has not heard of them yet. Neither means to clear them. Add details that come later here too.
    /// </summary>
    internal Project WithUnsaidFrom(Project server) => this with { Site = Site ?? server.Site, Area = Area ?? server.Area, Plc = Plc ?? server.Plc };
}

/// <summary>
/// One file in a project. It holds the contents by checksum, so the project keeps giving the same file even when the library moves
/// on or the revision is deleted there. Files made for the project, such as a combined link GSD, have no revision.
/// </summary>
public sealed record ProjectItem
{
    public string Id { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string? DeviceId { get; init; }
    public string? RevisionId { get; init; }
    public string FileName { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long Size { get; init; }
    public string? Note { get; init; }
    /// <summary>The firmware in the device, as it shows it. Came with schema 6. Null means that nothing is known, and empty that someone cleared it.</summary>
    public string? Installed { get; init; }
    /// <summary>The entry this one took the place of, when it was moved to another revision.</summary>
    public string? Replaces { get; init; }
    public DateTimeOffset AddedAt { get; init; }
    public string? AddedBy { get; init; }
    public bool Deleted { get; init; }
    public long Seq { get; init; }
}

/// <summary>The person asking, for the access checks on projects.</summary>
public sealed record Viewer(string? Name, bool IsAdmin)
{
    public bool Owns(Project p) => IsAdmin || p.Owner is null || string.Equals(p.Owner, Name, StringComparison.OrdinalIgnoreCase);
    public bool CanSee(Project p) => Owns(p) || p.Access != Access.Private;
    public bool CanEdit(Project p) => Owns(p) || p.Access == Access.Edit;
}

public sealed record ProjectChanges
{
    public string? Name { get; init; }
    public string? Number { get; init; }
    public string? Customer { get; init; }
    public string? Site { get; init; }
    public string? Area { get; init; }
    public string? Plc { get; init; }
    public string? Description { get; init; }
    public string? Access { get; init; }
}

public sealed record ProjectSummary(Project Project, int FileCount, int NewerCount, int ChoiceCount, bool CanEdit, bool IsOwner, bool Unsynced)
{
    /// <summary>The number of the latest version, or null if none was saved yet.</summary>
    public string? Version { get; init; }
}

/// <param name="Newer">The library's current revision, if it is not the one in the project.</param>
/// <param name="ChoiceGroup">Set when two people moved the same file to different revisions. Entries with the same value are the candidates.</param>
public sealed record ProjectFile(ProjectItem Item, Device? Device, Revision? Revision, Revision? Newer, string? ChoiceGroup)
{
    /// <summary>What the library says about this exact file. Null for a file that was made for the project.</summary>
    public FileTrust? Trust { get; init; }
    /// <summary>Whether it is meant for the installed firmware. Null if none was entered, or for a file that was made for the project.</summary>
    public FirmwareFit? Firmware { get; init; }
}
public sealed record ProjectDetail(Project Project, List<ProjectFile> Files, bool CanEdit, bool IsOwner)
{
    /// <summary>The number of the latest version, or null if none was saved yet.</summary>
    public string? Version { get; init; }
    /// <summary>Whether the project is still as it was in that version.</summary>
    public bool IsSaved { get; init; }
    /// <summary>Whether this person deletes the project directly. Otherwise they ask an administrator.</summary>
    public bool MayDelete { get; init; }
    /// <summary>On the server: a request to delete the project that nobody has decided on yet.</summary>
    public DeletionRequest? Request { get; init; }
}
