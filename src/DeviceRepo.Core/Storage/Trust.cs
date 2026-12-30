using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Storage;

/// <summary>Where a device file comes from, and how sure that is. A file has exactly one of these. Its compatibility is a separate matter.</summary>
public static class TrustStates
{
    public const string
        /// <summary>An administrator has checked this exact file and released it for use.</summary>
        Verified = "verified",
        /// <summary>Worked out: the package has a signature that covers all of it, is intact, and was made by a signer that an administrator trusts.</summary>
        Signed = "signed",
        /// <summary>Someone says that it came from the vendor. Nothing proves it.</summary>
        Vendor = "vendor",
        /// <summary>Changed or written by someone other than the vendor, and not checked. Files that were edited here start with this.</summary>
        Draft = "draft",
        /// <summary>Nobody has said where it comes from.</summary>
        Unverified = "unverified",
        /// <summary>Worked out: the package has a signature, but the contents do not match it. Nobody can overrule this.</summary>
        Broken = "broken";

    /// <summary>All states with the name that people see, the least trusted first.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> All =
        [(Broken, "Signature Broken"), (Unverified, "Unverified"), (Draft, "Community Draft"), (Vendor, "Vendor, Unsigned"), (Signed, "Vendor Signed"), (Verified, "Internal Verified")];

    public static string Label(string state) => All.FirstOrDefault(s => s.Code == state).Label ?? state;
    /// <summary>The ones that a person can choose. The others follow from the file.</summary>
    public static bool CanBeSet(string? state) => state is Verified or Vendor or Draft or Unverified;
    /// <summary>Files that someone should look at before a machine depends on them.</summary>
    public static bool NeedsCheck(string state) => state is Broken or Unverified or Draft;
    public static int Rank(string state) => All.Select(s => s.Code).ToList().IndexOf(state);
}

public static class MarkKinds
{
    /// <summary>Signature is only ever written by the library that checked the file, and never taken from an app.</summary>
    public const string Trust = "trust", Bus = "bus", Firmware = "firmware", Signature = "signature";
}

/// <summary>
/// Something that is said about one exact file of a device. It is tied to the checksum, so an edited file starts without any, and going back
/// to an earlier revision brings its marks back.
/// </summary>
public sealed record Mark
{
    public const int MostInText = 200;

    public string Id { get; init; } = "";
    public string DeviceId { get; init; } = "";
    public string Sha256 { get; init; } = "";
    /// <summary>One of <see cref="MarkKinds"/>.</summary>
    public string Kind { get; init; } = "";
    /// <summary>A state, a <see cref="SignatureMarks">finding</see>, or the text of a compatibility. Empty after it was cleared.</summary>
    public string Value { get; init; } = "";
    /// <summary>For a state, the reason or the source. For a signature, what was found.</summary>
    public string? Note { get; init; }
    /// <summary>For a signature, the fingerprint of the certificate.</summary>
    public string? Signer { get; init; }
    public string? SetBy { get; init; }
    public DateTimeOffset SetAt { get; init; }
    public long Seq { get; init; }
}

/// <summary>What the check of a signature came to.</summary>
public static class SignatureMarks
{
    /// <summary><see cref="Unknown"/>: intact, but nobody has said yet that this signer counts.</summary>
    public const string None = "none", Trusted = "trusted", Unknown = "unknown", Partial = "partial", Broken = "broken";
}

/// <param name="Stated">What the file itself says, or null.</param>
/// <param name="Typed">What a person added, or null.</param>
public sealed record Compatibility(string? Stated, string? Typed, string? TypedBy);

/// <summary>What is known about one exact file.</summary>
/// <param name="State">One of <see cref="TrustStates"/>.</param>
/// <param name="Signature">One of <see cref="SignatureMarks"/>, or null if this kind of file has none.</param>
/// <param name="Signer">The fingerprint of the certificate that signed it.</param>
public sealed record FileTrust(string State, string? SetBy, DateTimeOffset? SetAt, string? Note, string? Signature, string? SignatureText, string? Signer, Compatibility Bus, Compatibility Firmware)
{
    public string Label => TrustStates.Label(State);
}

/// <summary>A certificate that an administrator accepts as one of a vendor.</summary>
public sealed record TrustedSigner(string Fingerprint, string Name, string? AddedBy, DateTimeOffset AddedAt);

/// <summary>Null leaves something alone and an empty text clears it.</summary>
public sealed record CompatibilityChanges(string? Bus, string? Firmware);

internal static class StatedCompatibility
{
    public static string? Bus(string format, Revision r) => format switch
    {
        FormatCodes.Gsd => Join(r.Properties.GetValueOrDefault("DP version"), Named("GSD revision", r.Properties.GetValueOrDefault("GSD revision"))),
        FormatCodes.Gsdml => Named("GSDML", r.Properties.GetValueOrDefault("GSDML version")),
        FormatCodes.Iodd => Named("IO-Link", r.Properties.GetValueOrDefault("IO-Link revision")),
        _ => null,
    };

    /// <summary>Only formats whose revision is the one of the device. In others, such as IODD, it is the revision of the file.</summary>
    public static string? Firmware(string format, Revision r) => format switch
    {
        FormatCodes.Gsd or FormatCodes.Gsdml => r.Properties.GetValueOrDefault("Software release"),
        FormatCodes.Eds or FormatCodes.CanopenEds or FormatCodes.Esi or FormatCodes.Edd => Named("Device revision", r.VendorRevision),
        FormatCodes.CompiledDd or FormatCodes.Xdd => r.VendorRevision,
        _ => null,
    };

    private static string? Named(string name, string? value) => string.IsNullOrEmpty(value) ? null : $"{name} {value}";
    private static string? Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : null;
}
