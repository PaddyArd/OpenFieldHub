namespace DeviceRepo.Core.Storage;

public static class SubmissionStates
{
    public const string Waiting = "waiting", Approved = "approved", Declined = "declined";
}

/// <summary>What someone sends to a catalogue: a file, or a suggestion in words when there is no file name.</summary>
/// <param name="Source">What the person says about the file. One of <see cref="TrustStates"/>, but never that it was verified.</param>
public sealed record NewSubmission(string? FileName, byte[]? Data, string? Source, string? Note, string? Url);

/// <summary>Something that people sent to a catalogue and that an administrator decides on. Until then nobody else sees it.</summary>
public sealed record Submission
{
    public string Id { get; init; } = "";
    public string User { get; init; } = "";
    public DateTimeOffset At { get; init; }
    /// <summary>Null for a suggestion.</summary>
    public string? FileName { get; init; }
    public string? Sha256 { get; init; }
    public long Size { get; init; }
    public string? Format { get; init; }
    public string? Vendor { get; init; }
    public string? Model { get; init; }
    public string? Ident { get; init; }
    public string? VendorRevision { get; init; }
    public string? Warning { get; init; }
    /// <summary>One of <see cref="SignatureMarks"/> with what was found, or null if this kind of file has no signature.</summary>
    public string? Signature { get; init; }
    public string? SignatureText { get; init; }
    public string? Source { get; init; }
    public string? Note { get; init; }
    public string? Url { get; init; }
    public string State { get; init; } = SubmissionStates.Waiting;
    public string? DecidedBy { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public string? Answer { get; init; }
    /// <summary>The device that the file belongs to if that is in the library.</summary>
    public string? DeviceId { get; init; }
}

/// <param name="Average">From 1 to 5, or 0 if nobody has rated the file.</param>
/// <param name="Mine">What the person who asks has given, or null.</param>
public sealed record FileRating(double Average, int Count, int? Mine);
