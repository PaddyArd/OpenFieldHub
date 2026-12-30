using DeviceRepo.Core.Storage;

namespace DeviceRepo.Core.Sync;

public sealed record SyncBatch
{
    public List<Device> Devices { get; init; } = [];
    public List<Revision> Revisions { get; init; } = [];
    /// <summary>Pictures and documents.</summary>
    public List<Attachment> Pictures { get; init; } = [];
    public List<Project> Projects { get; init; } = [];
    public List<ProjectItem> ProjectItems { get; init; } = [];
    public List<ProjectVersion> ProjectVersions { get; init; } = [];
    /// <summary>Where files come from and what they fit.</summary>
    public List<Mark> Marks { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public int Count => Devices.Count + Revisions.Count + Pictures.Count + Projects.Count + ProjectItems.Count + ProjectVersions.Count + Marks.Count;
}

public sealed record PullResponse(string LibraryId, SyncBatch Changes, long Cursor, bool More);

/// <summary>Records the server refused, with its own copy so that the app can put back what it had.</summary>
public sealed record PushRejection(string Id, string Reason);
public sealed record PushResponse(string LibraryId, List<PushRejection> Rejected, SyncBatch Restore);

public sealed record SyncReport(int Sent, int Received, int FilesSent, int FilesReceived, List<string> Warnings);
