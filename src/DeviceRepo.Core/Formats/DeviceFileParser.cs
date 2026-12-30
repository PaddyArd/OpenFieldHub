using System.IO.Compression;
using DeviceRepo.Core.Storage;
using System.Text.RegularExpressions;

namespace DeviceRepo.Core.Formats;

/// <summary>Works out what a device file is from its contents first and its extension second, then reads its details.</summary>
public static partial class DeviceFileParser
{
    private static readonly string[] CompiledDdExtensions =
        [".fms", ".fm6", ".fm8", ".fma", ".ffo", ".ff5", ".ff6", ".sym", ".sy5", ".cff", ".hhd", ".aldd"];

    public static readonly IReadOnlySet<string> ImageExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".bmp", ".dib", ".ico", ".png", ".jpg", ".jpeg", ".gif", ".webp" };

    /// <summary>Extensions that a folder or zip import picks up. A file chosen by hand is always accepted.</summary>
    public static bool IsKnownDeviceFile(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return GsdExtension().IsMatch(ext) || CompiledDdExtensions.Contains(ext)
            || ext is ".gsdml" or ".gsdx" or ".xml" or ".eds" or ".dcf" or ".xdd" or ".xdc" or ".esi" or ".cspp" or ".csp"
                or ".edd" or ".ddl" or ".dd" or ".fdi" or ".fdix" or ".dtm";
    }

    public static bool IsImage(string fileName) => ImageExtensions.Contains(Path.GetExtension(fileName));

    /// <summary>Manuals and the like, which go with a device instead of making a new one.</summary>
    public static bool IsDocument(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".pdf" or ".md" or ".doc" or ".docx" or ".rtf" or ".odt" or ".xls" or ".xlsx" or ".ods" or ".chm";

    public static ParsedFile Parse(string fileName, byte[] data)
    {
        ParsedFile result;
        try { result = ParseCore(fileName, data); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new ParsedFile { Format = FormatFromExtension(fileName) };
            result.AddWarning($"The file could not be read: {ex.Message}");
        }
        result.IsText = !TextCodec.LooksBinary(data);
        result.Vendor = Clean(result.Vendor);
        result.Model = Clean(result.Model);
        result.VendorRevision = Clean(result.VendorRevision);
        return result;
    }

    private static ParsedFile ParseCore(string fileName, byte[] data)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();

        if (data.Length > 4 && data[0] == 'P' && data[1] == 'K' && data[2] == 3)
            return ParsePackage(fileName, data);
        if (CompiledDdExtensions.Contains(ext)) return CompiledDd(fileName, data);
        if (ext == ".dtm")
        {
            var dtm = new ParsedFile { Format = FormatCodes.Dtm };
            dtm.AddWarning("DTMs are compiled programs, so no details can be read. Enter them by hand.");
            return dtm;
        }
        if (TextCodec.LooksBinary(data))
        {
            var binary = new ParsedFile { Format = FormatFromExtension(fileName) };
            binary.AddWarning("This is a binary file, so no details can be read. Enter them by hand.");
            return binary;
        }

        var text = TextCodec.Decode(data).Text;
        var start = text.AsSpan().TrimStart();
        if (start.StartsWith("<")) return XmlFormats.Parse(fileName, data);
        if (GsdExtension().IsMatch(ext) || text.Contains("#Profibus_DP", StringComparison.OrdinalIgnoreCase))
            return GsdFormat.Parse(fileName, text);
        if (ext is ".eds" or ".dcf" || text.Contains("[DeviceInfo]", StringComparison.OrdinalIgnoreCase))
            return EdsFormat.Parse(text);
        if (ext is ".edd" or ".ddl" or ".dd") return EddFormat.Parse(text);

        var other = new ParsedFile { Format = FormatFromExtension(fileName) };
        other.AddWarning("This file type is not recognised. Enter the details by hand.");
        return other;
    }

    private static ParsedFile ParsePackage(string fileName, byte[] data)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        if (ext == ".gsdx")
        {
            var inner = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                && e.Name.StartsWith("GSDML", StringComparison.OrdinalIgnoreCase));
            if (inner is not null)
            {
                var parsed = XmlFormats.Parse(inner.Name, ZipLimits.Read(inner));
                parsed.Properties["Package"] = "GSDX container";
                return parsed;
            }
        }
        var result = new ParsedFile { Format = ext is ".fdi" or ".fdix" ? FormatCodes.Fdi : FormatFromExtension(fileName) };
        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Take(50))
        {
            try { XmlFormats.ReadCommonFields(ZipLimits.Read(entry), result); }
            catch (System.Xml.XmlException) { }
        }
        result.AddWarning(result.Vendor is null && result.Model is null
            ? "No details were found in this package. Enter them by hand."
            : "Package contents vary between vendors, so check these details.");
        return result;
    }

    private static ParsedFile CompiledDd(string fileName, byte[] data)
    {
        var result = new ParsedFile { Format = FormatCodes.CompiledDd };
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        result.Network = ext is ".ffo" or ".ff5" or ".ff6" or ".sy5" or ".cff" ? "FOUNDATION Fieldbus"
            : ext is ".fms" or ".fm6" or ".fm8" or ".fma" or ".hhd" ? "HART" : null;
        // Both networks name the file after the device revision and DD revision, for example 0201.fm8.
        var name = CompiledDdName().Match(Path.GetFileNameWithoutExtension(fileName));
        if (name.Success)
            result.VendorRevision = $"Device {Convert.ToInt32(name.Groups[1].Value, 16)}, DD {Convert.ToInt32(name.Groups[2].Value, 16)}";
        result.AddWarning("Compiled DD files do not name the vendor or model in readable form. Enter them by hand.");
        return result;
    }

    private static string FormatFromExtension(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".gsdml" or ".gsdx" => FormatCodes.Gsdml,
        ".eds" => FormatCodes.Eds,
        ".dcf" => FormatCodes.CanopenEds,
        ".xdd" or ".xdc" => FormatCodes.Xdd,
        ".esi" => FormatCodes.Esi,
        ".cspp" or ".csp" => FormatCodes.Csp,
        ".edd" or ".ddl" or ".dd" => FormatCodes.Edd,
        ".fdi" or ".fdix" => FormatCodes.Fdi,
        ".dtm" => FormatCodes.Dtm,
        var e when GsdExtension().IsMatch(e) => FormatCodes.Gsd,
        _ => FormatCodes.Other,
    };

    internal static string? Clean(string? value)
    {
        if (value is null) return null;
        var cleaned = Whitespace().Replace(value, " ").Trim();
        return cleaned.Length == 0 ? null : cleaned.Length > 200 ? cleaned[..200] : cleaned;
    }

    /// <summary>Formats 0x8163, 33123 and 8163h style numbers the same way so that they can be matched.</summary>
    internal static string? HexIdent(string? raw, int digits = 4)
    {
        raw = raw?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        long value;
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("#x", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(raw[2..], System.Globalization.NumberStyles.HexNumber, null, out value)) return raw;
        }
        else if (!long.TryParse(raw, out value)) return raw;
        return "0x" + value.ToString("X" + digits);
    }

    [GeneratedRegex(@"^\.gs[a-z]$", RegexOptions.IgnoreCase)] private static partial Regex GsdExtension();
    [GeneratedRegex(@"^([0-9a-f]{2})([0-9a-f]{2})$", RegexOptions.IgnoreCase)] private static partial Regex CompiledDdName();
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
}

/// <summary>Limits that stop a hostile archive from filling memory.</summary>
public static class ZipLimits
{
    public const long MaxEntryBytes = 64L * 1024 * 1024;
    public const long MaxTotalBytes = 1024L * 1024 * 1024;
    public const int MaxEntries = 20_000;

    /// <summary>Unpacks one file and stops at the limit, whatever the zip says about its size.</summary>
    public static byte[] Read(ZipArchiveEntry entry, long limit = MaxEntryBytes)
    {
        try { return ReadAll(entry, limit); }
        catch (InvalidDataException) { throw new DeviceRepoException($"'{entry.Name}' in the zip is damaged."); }
    }

    /// <summary>Unpacks several files that have to be in memory together.</summary>
    public static IEnumerable<InputFile> ReadTogether(IEnumerable<ZipArchiveEntry> entries, long limit)
    {
        long total = 0;
        foreach (var entry in entries)
        {
            var data = Read(entry, Math.Min(MaxEntryBytes, limit));
            if ((total += data.Length) > limit) throw new DeviceRepoException($"The device files in the zip are larger than {limit >> 20} MB together.");
            yield return new InputFile(entry.Name, data);
        }
    }

    private static byte[] ReadAll(ZipArchiveEntry entry, long limit)
    {
        using var source = entry.Open();
        using var target = new MemoryStream((int)Math.Min(entry.Length, limit));
        var buffer = new byte[81920];
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            if (target.Length + read > limit) throw new DeviceRepoException(limit < 1 << 20 ? $"'{entry.Name}' in the zip is damaged." : $"'{entry.Name}' in the zip is larger than {limit >> 20} MB.");
            target.Write(buffer, 0, read);
        }
        return target.Length == target.Capacity ? target.GetBuffer() : target.ToArray();
    }
}
