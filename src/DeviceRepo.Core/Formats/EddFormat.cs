using System.Text.RegularExpressions;

namespace DeviceRepo.Core.Formats;

/// <summary>EDD source text. Only the identification header is standardised enough to read.</summary>
public static partial class EddFormat
{
    public static ParsedFile Parse(string text)
    {
        var result = new ParsedFile { Format = FormatCodes.Edd };
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Header().Matches(text)) found.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim('"'));
        if (found.Count == 0)
        {
            result.AddWarning(text.StartsWith("SIMATIC PDM - Encrypted", StringComparison.Ordinal)
                ? "This EDD is encrypted for SIMATIC PDM, so no details can be read. Enter them by hand."
                : "This EDD has no identification header. Enter the details by hand.");
            return result;
        }
        result.VendorId = found.GetValueOrDefault("MANUFACTURER");
        result.Ident = found.GetValueOrDefault("DEVICE_TYPE");
        result.VendorRevision = found.GetValueOrDefault("DEVICE_REVISION");
        if (found.TryGetValue("DD_REVISION", out var dd)) result.Properties["DD revision"] = dd;
        // The header holds registered numbers or symbols, not readable names.
        result.Vendor = result.VendorId is { } v && v.Any(char.IsLetter) && !v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? v : null;
        result.AddWarning("EDD headers hold codes rather than names, so check these details.");
        return result;
    }

    [GeneratedRegex(@"\b(MANUFACTURER|DEVICE_TYPE|DEVICE_REVISION|DD_REVISION)\s+([^\s,;]+)")]
    private static partial Regex Header();
}
