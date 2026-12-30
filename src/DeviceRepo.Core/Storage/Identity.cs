using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Storage;

/// <summary>
/// Works out record IDs from content, so that two people who add the same file while offline create the same record
/// and it does not appear twice after syncing.
/// </summary>
public static partial class Identity
{
    public static string DeviceId(ParsedFile file, string fileName)
    {
        var vendor = VendorKey(file.Vendor);
        // An ident number alone is not enough: unrelated vendors reuse numbers in the 0x1000 range.
        // Generic files, such as POWERLINK templates, carry a number of zero.
        var key = file.Ident is { Length: > 0 } ident && ident.AsSpan().Trim("0x").Length > 0
            ? $"{file.Format}|{(file.Format == FormatCodes.Gsd ? vendor : file.VendorId ?? vendor)}|{ident}"
            : file.Vendor is not null || file.Model is not null
                ? $"{file.Format}|{vendor}|{Normalise(file.Model)}|{Normalise(file.Model is null || file.Format == FormatCodes.Xdd ? VariantName(fileName) : null)}"
                : $"{file.Format}|file|{Normalise(VariantName(fileName))}";
        return Hash("device|" + key.ToLowerInvariant());
    }

    /// <summary>The same file added twice gets the same ID.</summary>
    public static string ImportedRevisionId(string deviceId, string variant, string language, string sha256) =>
        Hash($"revision|{deviceId}|{variant.ToLowerInvariant()}|{language}|{sha256}");

    public static string PictureId(string deviceId, string sha256OrUrl) => Hash($"picture|{deviceId}|{sha256OrUrl}");

    public static string DocumentId(string deviceId, string sha256OrUrl) => Hash($"document|{deviceId}|{sha256OrUrl}");

    /// <summary>
    /// Notes that were too long to be joined and became a document. They start with "notes" in hexadecimal, so that they can be told from
    /// manuals: visitors do not see notes.
    /// </summary>
    public static string NotesId(string deviceId, string sha256) => NotesPrefix + Hash($"notes|{deviceId}|{sha256}")[NotesPrefix.Length..];
    public static bool IsNotes(string attachmentId) => attachmentId.StartsWith(NotesPrefix, StringComparison.Ordinal);
    internal const string NotesPrefix = "6e6f746573";

    public static string New() => Guid.NewGuid().ToString("N");

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>
    /// The file name without its version and date, so that successive vendor releases fall into one history while
    /// alternatives such as ABB0959 and ABB10959 stay apart.
    /// </summary>
    public static string VariantName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        var gsdml = XmlFormats.MatchName(name);
        if (gsdml.Success) return gsdml.Groups["name"].Value;
        var stem = Path.GetFileNameWithoutExtension(name);
        if (name.Length > 255) return stem;
        if (name.EndsWith(".eds", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dcf", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            var trimmed = TrailingVersion().Replace(IoddSuffix().Replace(stem, ""), "");
            if (trimmed.Length >= 2) return trimmed;
        }
        return stem;
    }

    /// <summary>Vendors write their own names inconsistently, so only the first word counts.</summary>
    private static string VendorKey(string? vendor) =>
        vendor is null ? "" : FirstWord().Match(vendor.ToLowerInvariant()).Value;

    private static string Normalise(string? value) => value is null ? "" : NonWord().Replace(value.ToLowerInvariant(), "");
    internal static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];

    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex FirstWord();
    [GeneratedRegex(@"[^\p{L}\p{N}]+")] private static partial Regex NonWord();
    [GeneratedRegex(@"(?:[-_. ]+v?\d[\d.]*)+$", RegexOptions.IgnoreCase)] private static partial Regex TrailingVersion();
    [GeneratedRegex(@"-IODD[\d.]*(?:-[a-z]{2})?$", RegexOptions.IgnoreCase)] private static partial Regex IoddSuffix();
}
