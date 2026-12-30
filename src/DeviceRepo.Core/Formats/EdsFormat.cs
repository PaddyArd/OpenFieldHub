using System.Globalization;
using System.Text;

namespace DeviceRepo.Core.Formats;

/// <summary>
/// Two unrelated formats share the .eds extension. ODVA EDS (EtherNet/IP, DeviceNet, ControlNet) ends statements with ';'
/// and comments with '$'. CANopen EDS and DCF (CiA 306) are INI files.
/// </summary>
public static class EdsFormat
{
    private static readonly Dictionary<string, string> NetworkSections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TCP/IP Interface Class"] = "EtherNet/IP", ["Ethernet Link Class"] = "EtherNet/IP", ["DLR Class"] = "EtherNet/IP",
        ["DeviceNet Class"] = "DeviceNet", ["IO_Info"] = "DeviceNet", ["ControlNet Class"] = "ControlNet",
        ["ControlNet Physical Layer"] = "ControlNet",
    };

    public static ParsedFile Parse(string text)
    {
        var ini = ReadIni(text);
        return ini.ContainsKey("DeviceInfo") ? Canopen(ini) : Odva(ReadOdva(text));
    }

    private static ParsedFile Odva(Dictionary<string, Dictionary<string, string>> sections)
    {
        var result = new ParsedFile { Format = FormatCodes.Eds };
        var device = sections.GetValueOrDefault("Device") ?? [];
        string? Get(string key) => device.TryGetValue(key, out var v) ? FirstField(v) : null;

        result.Vendor = Get("VendName");
        result.VendorId = Get("VendCode");
        result.Model = Get("ProdName");
        result.Category = Get("ProdTypeStr");
        // The product code is unique only within a vendor and product type, so show both.
        var code = Get("ProdCode");
        var type = Get("ProdType");
        result.Ident = code is null ? null : type is null ? code : $"{type}:{code}";
        if (Get("MajRev") is { } major) result.VendorRevision = $"{major}.{Get("MinRev") ?? "0"}";
        if (Get("Catalog") is { Length: > 0 } catalog) result.Properties["Catalogue number"] = catalog;
        if (code is not null) result.Properties["Product code"] = code;
        if (type is not null) result.Properties["Product type"] = type;
        if (Get("Icon") is { Length: > 0 } icon) result.Images.Add(Path.GetFileNameWithoutExtension(icon));

        if (sections.TryGetValue("File", out var file))
        {
            if (file.TryGetValue("Revision", out var fileRevision)) result.Properties["EDS file revision"] = FirstField(fileRevision);
            if (file.TryGetValue("ModDate", out var date) || file.TryGetValue("CreateDate", out date))
                result.FileDate = OdvaDate(FirstField(date));
        }

        var networks = new List<string>();
        if (sections.TryGetValue("Device Classification", out var classes))
            foreach (var value in classes.OrderBy(c => c.Key).Select(c => FirstField(c.Value)))
            {
                var name = value.ToLowerInvariant() switch
                {
                    "ethernetip" => "EtherNet/IP", "devicenet" => "DeviceNet", "controlnet" => "ControlNet",
                    "componet" => "CompoNet", "modbustcp" => "Modbus TCP", _ => null,
                };
                if (name is not null && !networks.Contains(name)) networks.Add(name);
            }
        if (networks.Count == 0)
            networks.AddRange(sections.Keys.Select(k => NetworkSections.GetValueOrDefault(k)).OfType<string>().Distinct());
        result.Network = networks.Count == 0 ? null : string.Join(", ", networks);
        if (result.Vendor is null && result.Model is null)
            result.AddWarning("The [Device] section does not name a vendor or product.");
        return result;
    }

    private static ParsedFile Canopen(Dictionary<string, Dictionary<string, string>> ini)
    {
        var result = new ParsedFile { Format = FormatCodes.CanopenEds, Network = "CANopen" };
        var info = ini["DeviceInfo"];
        result.Vendor = info.GetValueOrDefault("VendorName");
        result.VendorId = DeviceFileParser.HexIdent(info.GetValueOrDefault("VendorNumber"), 8);
        result.Model = info.GetValueOrDefault("ProductName");
        result.Ident = DeviceFileParser.HexIdent(info.GetValueOrDefault("ProductNumber"), 8);
        result.VendorRevision = info.GetValueOrDefault("RevisionNumber");
        if (info.GetValueOrDefault("OrderCode") is { Length: > 0 } order) result.Properties["Order number"] = order;
        if (ini.ContainsKey("DeviceComissioning") || ini.ContainsKey("DeviceCommissioning"))
            result.Properties["File kind"] = "DCF (configured device)";
        if (ini.TryGetValue("FileInfo", out var file))
        {
            if (file.TryGetValue("FileVersion", out var version))
                result.Properties["EDS file revision"] = version + (file.TryGetValue("FileRevision", out var r) ? "." + r : "");
            if (file.TryGetValue("ModificationDate", out var date) || file.TryGetValue("CreationDate", out date))
                result.FileDate = OdvaDate(date);
        }
        if (result.Vendor is null && result.Model is null)
            result.AddWarning("The [DeviceInfo] section does not name a vendor or product.");
        return result;
    }

    /// <summary>Both formats write dates as mm-dd-yyyy, and older files use two digit years.</summary>
    private static string? OdvaDate(string value) =>
        DateTime.TryParseExact(value.Trim(), ["MM-dd-yyyy", "M-d-yyyy", "MM-dd-yy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd") : null;

    private static string FirstField(string value)
    {
        value = value.Trim();
        if (value.StartsWith('"'))
        {
            var end = value.IndexOf('"', 1);
            return end > 0 ? value[1..end].Trim() : value.Trim('"');
        }
        var comma = value.IndexOf(',');
        return (comma >= 0 ? value[..comma] : value).Trim();
    }

    private static Dictionary<string, Dictionary<string, string>> ReadOdva(string text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var current = Section(sections, "");
        var statement = new StringBuilder();
        bool quoted = false, comment = false, lineStart = true;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n') { comment = false; quoted = false; lineStart = true; statement.Append(' '); continue; }
            if (comment) continue;
            if (c == '"') quoted = !quoted;
            if (!quoted && c == '$') { comment = true; continue; }
            if (lineStart && c == '[' && string.IsNullOrWhiteSpace(statement.ToString()))
            {
                var end = text.IndexOf(']', i);
                var newline = text.IndexOf('\n', i);
                if (end > i && (newline < 0 || end < newline))
                {
                    current = Section(sections, text[(i + 1)..end].Trim());
                    statement.Clear();
                    i = end;
                    continue;
                }
            }
            if (!char.IsWhiteSpace(c)) lineStart = false;
            if (!quoted && c == ';')
            {
                var full = statement.ToString();
                var equals = full.IndexOf('=');
                if (equals > 0) current.TryAdd(full[..equals].Trim(), full[(equals + 1)..].Trim());
                statement.Clear();
                continue;
            }
            statement.Append(c);
        }
        return sections;
    }

    private static Dictionary<string, Dictionary<string, string>> ReadIni(string text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var current = Section(sections, "");
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '$') continue;
            if (line[0] == '[' && line.IndexOf(']') is > 0 and var end) current = Section(sections, line[1..end].Trim());
            else if (line.IndexOf('=') is > 0 and var equals) current.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
        }
        return sections;
    }

    private static Dictionary<string, string> Section(Dictionary<string, Dictionary<string, string>> sections, string name)
    {
        if (!sections.TryGetValue(name, out var section))
            sections[name] = section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return section;
    }
}
