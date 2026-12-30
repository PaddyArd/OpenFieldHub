using System.Text;
using System.Text.RegularExpressions;

namespace DeviceRepo.Core.Formats;

/// <summary>PROFIBUS GSD: "Keyword = value" lines, ';' comments and '\' line continuation.</summary>
public static partial class GsdFormat
{
    private static readonly Dictionary<char, string> Languages = new()
    {
        ['d'] = "default", ['e'] = "en", ['g'] = "de", ['f'] = "fr", ['i'] = "it", ['p'] = "pt", ['s'] = "es",
    };

    private static readonly string[] Families =
    [
        "General", "Drives", "Switching devices", "I/O", "Valves", "Controllers", "HMI", "Encoders", "NC/RC", "Gateway",
        "PLCs", "Ident systems", "PA devices",
    ];

    public static string LanguageOf(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext.Length == 4 && ext.StartsWith(".gs") && Languages.TryGetValue(ext[3], out var language) ? language : "default";
    }

    /// <summary>Joins continued lines, so that each result is one logical line.</summary>
    public static IEnumerable<string> LogicalLines(string text, bool keepBreaks = false)
    {
        var pending = new StringBuilder();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var trimmed = raw.TrimEnd();
            if (trimmed.EndsWith('\\')) { pending.Append(trimmed, 0, trimmed.Length - 1).Append(keepBreaks ? "\\\n" : ""); continue; }
            yield return pending.Append(raw).ToString();
            pending.Clear();
        }
        if (pending.Length > 0) yield return pending.ToString();
    }

    /// <summary>Removes a ';' comment, leaving any ';' that is inside quotes.</summary>
    public static string WithoutComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ';' && !quoted) return line[..i];
        }
        return line;
    }

    /// <summary>Keyword values that apply to the whole device, ignoring those inside modules and other blocks.</summary>
    public static Dictionary<string, string> DeviceKeywords(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inModule = false;
        foreach (var line in LogicalLines(text))
        {
            var content = WithoutComment(line).Trim();
            if (content.StartsWith("EndModule", StringComparison.OrdinalIgnoreCase)) { inModule = false; continue; }
            var match = Assignment().Match(content);
            if (!match.Success) continue;
            var key = match.Groups[1].Value;
            if (key.Equals("Module", StringComparison.OrdinalIgnoreCase)) { inModule = true; continue; }
            if (!inModule) values.TryAdd(key, Unquote(match.Groups[2].Value));
        }
        return values;
    }

    public static string Unquote(string value)
    {
        value = value.Trim();
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Trim() : value.Trim('"').Trim();
    }

    public static ParsedFile Parse(string fileName, string text)
    {
        var result = new ParsedFile { Format = FormatCodes.Gsd, Language = LanguageOf(fileName) };
        var values = DeviceKeywords(text);
        result.Vendor = values.GetValueOrDefault("Vendor_Name");
        result.Model = values.GetValueOrDefault("Model_Name");
        result.Ident = DeviceFileParser.HexIdent(values.GetValueOrDefault("Ident_Number"));
        result.VendorRevision = values.GetValueOrDefault("Revision");

        foreach (var (key, label) in new[]
        {
            ("GSD_Revision", "GSD revision"), ("Hardware_Release", "Hardware release"), ("Software_Release", "Software release"),
            ("OrderNumber", "Order number"), ("Max_Module", "Maximum modules"), ("Max_Input_Len", "Maximum input bytes"),
            ("Max_Output_Len", "Maximum output bytes"), ("Implementation_Type", "Implementation"),
        })
            if (values.TryGetValue(key, out var value) && value.Length > 0) result.Properties[label] = value;

        if (values.GetValueOrDefault("DPV1_Slave") == "1") result.Properties["DP version"] = "DPV1";
        else if (values.Count > 0) result.Properties["DP version"] = "DPV0";

        var speeds = values.Where(v => v.Key.EndsWith("_supp", StringComparison.OrdinalIgnoreCase) && Speed().IsMatch(v.Key) && v.Value == "1")
            .Select(v => v.Key[..^5]).ToList();
        if (speeds.Count > 0) result.Properties["Baud rates"] = string.Join(", ", speeds);

        var family = values.GetValueOrDefault("Slave_Family")?.Split('@');
        if (family is { Length: > 0 } && int.TryParse(family[0], out var number) && number >= 0 && number < Families.Length)
            result.Category = Families[number];

        // PA devices often state 45.45 or 93.75 kbit/s for use behind older couplers. Only faster ones make a device a DP device too.
        var pa = values.GetValueOrDefault("31.25_supp") == "1";
        var dp = !pa || new[] { "187.5", "500", "1.5M", "3M", "6M", "12M" }.Any(s => values.GetValueOrDefault(s + "_supp") == "1");
        result.Network = pa && dp ? "PROFIBUS DP, PROFIBUS PA" : pa ? "PROFIBUS PA" : "PROFIBUS DP";
        foreach (var key in new[] { "Bitmap_Device", "Bitmap_SF", "Bitmap_Diag" })
            if (values.TryGetValue(key, out var image) && image.Length > 0) result.Images.Add(image);

        if (result.Vendor is null && result.Model is null && result.Ident is null)
        {
            result.Network = null;
            result.AddWarning("No GSD keywords were found, so this may not be a valid GSD file.");
        }
        else if (result.Ident is null) result.AddWarning("The file has no Ident_Number.");
        return result;
    }


    [GeneratedRegex(@"^([A-Za-z0-9_][\w.]*(?:\([^)]*\))?)\s*=\s*(.*)$")] private static partial Regex Assignment();
    [GeneratedRegex(@"^[\d.]+M?_supp$", RegexOptions.IgnoreCase)] private static partial Regex Speed();
}
