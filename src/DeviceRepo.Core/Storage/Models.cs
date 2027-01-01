namespace DeviceRepo.Core.Storage;

/// <summary>One device in the library. Its files are held as revisions, grouped into lines by variant and language.</summary>
public sealed record Device
{
    public string Id { get; init; } = "";
    public string Format { get; init; } = "";
    public string? Vendor { get; init; }
    public string? VendorId { get; init; }
    public string? Model { get; init; }
    public string? Ident { get; init; }
    public string? Network { get; init; }
    public string? Category { get; init; }
    /// <summary>Markdown, up to <see cref="DeviceNotes.MaxBytes"/>.</summary>
    public string? Notes { get; init; }
    /// <summary>Only sent by an app that changed the notes: the fingerprint of the notes that it changed.</summary>
    public string? NotesBase { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string? CreatedBy { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }
    public bool Deleted { get; init; }
    /// <summary>Server change number. Zero until the server has seen the record.</summary>
    public long Seq { get; init; }
}

/// <summary>One stored file. Revisions are never changed after they are saved, only added or marked deleted.</summary>
public sealed record Revision
{
    public string Id { get; init; } = "";
    public string DeviceId { get; init; } = "";
    /// <summary>Separates files that are alternatives to each other, such as DPV0 and DPV1.</summary>
    public string Variant { get; init; } = "";
    /// <summary>"default" or a two letter language code.</summary>
    public string Language { get; init; } = "default";
    public string FileName { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long Size { get; init; }
    /// <summary>"vendor" for files as supplied, "modified" for edited ones.</summary>
    public string Origin { get; init; } = Origins.Vendor;
    public string? Notes { get; init; }
    public string? Author { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string? ParentId { get; init; }
    /// <summary>Other revisions that this one replaces after a conflict was resolved.</summary>
    public List<string> MergedIds { get; init; } = [];
    public string? Model { get; init; }
    public string? VendorRevision { get; init; }
    /// <summary>The number that an edited file gets here, beside the vendor's own. Zero for files as supplied.</summary>
    public int CommunityMajor { get; init; }
    public int CommunityMinor { get; init; }
    /// <summary>The <see cref="SourceVersion"/> of the vendor's file that an edited one was made from. Each has a count of its own.</summary>
    public string? CommunityBase { get; init; }
    public string? CommunityVersion => CommunityMajor > 0 ? $"{CommunityMajor}.{CommunityMinor}" : null;
    /// <summary>What edits of this file are counted under: the vendor's version, or a date if the file states none.</summary>
    public string? SourceVersion => Origin == Origins.Modified ? CommunityBase : VendorRevision is null ? FileDate ?? $"{Repository.DateLabel}{CreatedAt.UtcDateTime:yyyy-MM-dd}" : VendorRevision[..Math.Min(VendorRevision.Length, 100)];
    public string? FileDate { get; init; }
    /// <summary>An older vendor release that was added after a newer one, so it never becomes the current file.</summary>
    public bool Historical { get; init; }
    public bool IsText { get; init; }
    public string? Warning { get; init; }
    public Dictionary<string, string> Properties { get; init; } = [];
    public List<string> ImageNames { get; init; } = [];
    public bool Deleted { get; init; }
    public long Seq { get; init; }
}

public static class AttachmentKinds
{
    public const string Picture = "picture", Document = "document";
}

/// <summary>A picture of the device, or a document such as its manual. Either a stored file or a web link.</summary>
public sealed record Attachment
{
    public string Id { get; init; } = "";
    public string DeviceId { get; init; } = "";
    public string Kind { get; init; } = AttachmentKinds.Picture;
    public string FileName { get; init; } = "";
    public string? Sha256 { get; init; }
    /// <summary>Zero for web links.</summary>
    public long Size { get; init; }
    public string? Url { get; init; }
    public string? Caption { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string? CreatedBy { get; init; }
    public bool Deleted { get; init; }
    public long Seq { get; init; }
}

public static class Origins
{
    public const string Vendor = "vendor", Modified = "modified";
}

/// <param name="Trust">The states of the current files, the least trusted first.</param>
public sealed record DeviceSummary(string Id, string Format, string? Vendor, string? Model, string? Ident, string? Network, string? Category,
    int RevisionCount, List<string> Languages, List<string> Variants, bool Modified, bool Conflict, string? PictureSha, string? PictureName,
    DateTimeOffset UpdatedAt, bool Deleted, bool Unsynced, int DocumentCount, bool Offline, List<string> Trust);

public sealed record DeviceQuery
{
    public string? Text { get; init; }
    /// <summary>Several values of one filter widen the result. Different filters narrow it.</summary>
    public List<string> Formats { get; init; } = [];
    public List<string> Vendors { get; init; } = [];
    public List<string> Networks { get; init; } = [];
    /// <summary>Device types, such as drives or I/O, as the files state them.</summary>
    public List<string> Categories { get; init; } = [];
    public List<string> Languages { get; init; } = [];
    /// <summary>Where the current files come from, as codes of <see cref="TrustStates"/>.</summary>
    public List<string> Trust { get; init; } = [];
    public bool WithPicture { get; init; }
    public bool WithDocument { get; init; }
    /// <summary>Only in the app: devices that are kept on this computer.</summary>
    public bool OfflineOnly { get; init; }
    public bool ModifiedOnly { get; init; }
    public bool ConflictsOnly { get; init; }
    public bool DeletedOnly { get; init; }
    /// <summary>Leaves the notes out of the search. The server sets it for visitors, who may not read them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool WithoutNotes { get; init; }
    public string Sort { get; init; } = "vendor";
    public int Offset { get; init; }
    public int Limit { get; init; } = 100;
}

public sealed record DevicePage(List<DeviceSummary> Items, int Total);
public sealed record Facet(string Value, int Count);
/// <summary>The values to filter by, each with the number of devices left if it is chosen.</summary>
public sealed record Facets(List<Facet> Formats, List<Facet> Vendors, List<Facet> Networks, List<Facet> Categories, List<Facet> Languages, int Total, int Conflicts, int Modified, int WithPicture, int WithDocument, int Offline, List<Facet> Trust);

/// <summary>
/// The files of one variant in one language, with the latest version of the vendor first. Each version has the vendor's own file first and
/// then its community variants, the newest first.
/// </summary>
/// <param name="CurrentId">The vendor's file of the latest version, or the latest edit if there is no file of the vendor.</param>
/// <param name="HeadIds">In a conflict, the edits to choose from. Otherwise the current file.</param>
public sealed record RevisionLine(string Variant, string Language, string CurrentId, bool Conflict, List<string> HeadIds, List<Revision> Revisions)
{
    /// <summary>The latest edit for each version of the vendor.</summary>
    public List<string> EndIds { get; init; } = [];
}
public sealed record DeviceDetail(Device Device, List<RevisionLine> Lines, List<Attachment> Pictures, List<Attachment> Documents)
{
    /// <summary>Where each file comes from and what it fits, by the ID of its revision.</summary>
    public Dictionary<string, FileTrust> Trust { get; init; } = [];
    /// <summary>What people think of the files, by the ID of the revision. Only a catalogue has ratings.</summary>
    public Dictionary<string, FileRating> Ratings { get; init; } = [];
}

public enum ImportStatus { Added, NewRevision, NewVariant, Duplicate, Picture, Document, Skipped, Failed }
public sealed record ImportResult(string FileName, ImportStatus Status, string? DeviceId, string? RevisionId, string? Message);

public sealed record ImportOptions
{
    public string? Author { get; init; }
    public string? Notes { get; init; }
    /// <summary>Adds the files to this device instead of matching them automatically.</summary>
    public string? DeviceId { get; init; }
    public string? Variant { get; init; }
    public string? Vendor { get; init; }
    public string? Model { get; init; }
    public string? Ident { get; init; }
    public string? VendorRevision { get; init; }
    public bool Modified { get; init; }
    /// <summary>For a modified file: whether its community number goes up by a major one.</summary>
    public bool Major { get; init; }
    /// <summary>For a modified file that has a community number elsewhere. It keeps that one if it is free here.</summary>
    public (int Major, int Minor, string? Base)? Community { get; init; }
    /// <summary>Whether a file may bring back a device or a revision that was deleted. On a server only administrators may, apart from what the author deleted.</summary>
    public bool MayPutBack { get; init; } = true;
}

public sealed record DeviceChanges
{
    public string? Vendor { get; init; }
    public string? Model { get; init; }
    public string? Ident { get; init; }
    public string? Network { get; init; }
    public string? Category { get; init; }
    public string? Notes { get; init; }
    /// <summary>The notes that the person started from. If they are different by now, the change is refused.</summary>
    public string? NotesFrom { get; init; }
}
