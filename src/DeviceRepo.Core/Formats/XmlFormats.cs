using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DeviceRepo.Core.Formats;

/// <summary>GSDML, ESI, IODD, CANopen/POWERLINK XDD and CSP+. The root element decides which one it is.</summary>
public static partial class XmlFormats
{
    public static XDocument Load(byte[] data)
    {
        // Device files come from the internet: no DTDs, no external entities.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 200_000_000 };
        using var reader = XmlReader.Create(new MemoryStream(data), settings);
        return XDocument.Load(reader);
    }

    public static ParsedFile Parse(string fileName, byte[] data)
    {
        var root = Load(data).Root ?? throw new DeviceRepoException("The XML file is empty.");
        var ns = root.Name.NamespaceName;
        return root.Name.LocalName switch
        {
            "ISO15745Profile" when First(root, "DeviceIdentity")?.Attribute("VendorID") is not null || ns.Contains("GSDML") => Gsdml(fileName, root),
            "ISO15745ProfileContainer" or "ISO15745Profile" => Xdd(root),
            "EtherCATInfo" or "EtherCATInfoList" => Esi(root),
            "IODevice" => Iodd(fileName, root),
            "ExternalTextDocument" when ns.Contains("io-link", StringComparison.OrdinalIgnoreCase) => IoddLanguage(fileName, root),
            _ => Generic(fileName, root),
        };
    }

    private static ParsedFile Gsdml(string fileName, XElement root)
    {
        var result = new ParsedFile { Format = FormatCodes.Gsdml, Network = "PROFINET" };
        var texts = PrimaryTexts(root, "PrimaryLanguage", "Text", "TextId", "Value");
        string? TextOf(XElement? e) => e?.Attribute("TextId")?.Value is { } id ? texts.GetValueOrDefault(id) : null;

        var identity = First(root, "DeviceIdentity");
        result.VendorId = DeviceFileParser.HexIdent(identity?.Attribute("VendorID")?.Value);
        result.Ident = DeviceFileParser.HexIdent(identity?.Attribute("DeviceID")?.Value);
        result.Vendor = First(identity, "VendorName")?.Attribute("Value")?.Value;
        if (TextOf(First(identity, "InfoText")) is { Length: > 0 } info) result.Properties["Description"] = Shorten(info);

        var family = First(root, "Family");
        result.Category = family?.Attribute("MainFamily")?.Value;
        var product = family?.Attribute("ProductFamily")?.Value;
        if (!string.IsNullOrWhiteSpace(product)) result.Properties["Product family"] = product;

        var heads = Descendants(root, "DeviceAccessPointItem").ToList();
        var names = heads.Select(h => TextOf(First(First(h, "ModuleInfo") ?? h, "Name"))).OfType<string>().Where(n => n.Length > 0).Distinct().ToList();
        // One file can describe a whole family. Then the family name describes it better than its first member.
        result.Model = names.Count == 1 ? names[0] : !string.IsNullOrWhiteSpace(product) ? product : names.FirstOrDefault();
        if (heads.Count > 1) result.Properties["Device variants in file"] = heads.Count.ToString();
        var moduleInfo = heads.Select(h => First(h, "ModuleInfo")).OfType<XElement>().ToList();
        Join(result, "Order number", moduleInfo.Select(m => First(m, "OrderNumber")?.Attribute("Value")?.Value));
        Join(result, "Hardware release", moduleInfo.Select(m => First(m, "HardwareRelease")?.Attribute("Value")?.Value));
        Join(result, "Software release", moduleInfo.Select(m => First(m, "SoftwareRelease")?.Attribute("Value")?.Value));

        foreach (var image in Descendants(root, "GraphicItem").Select(g => g.Attribute("GraphicFile")?.Value).OfType<string>().Distinct().Take(100))
            result.Images.Add(image);

        var name = MatchName(Path.GetFileName(fileName));
        var schema = SchemaVersion().Match(root.Attributes().FirstOrDefault(a => a.Name.LocalName == "schemaLocation")?.Value ?? "");
        var version = name.Success ? name.Groups["v"].Value : schema.Success ? schema.Groups[1].Value : null;
        if (name.Success) result.FileDate = IsoDate(name.Groups["d"].Value);
        result.VendorRevision = version is null ? result.FileDate : $"V{version}" + (result.FileDate is null ? "" : $" ({result.FileDate})");
        if (version is not null) result.Properties["GSDML version"] = "V" + version;
        if (identity is null) result.AddWarning("The file has no DeviceIdentity element.");
        if (!name.Success)
            result.AddWarning("The file name does not follow the GSDML naming rule, so engineering tools may refuse it.");
        return result;
    }

    private static ParsedFile Esi(XElement root)
    {
        var result = new ParsedFile { Format = FormatCodes.Esi, Network = "EtherCAT" };
        var vendor = First(root, "Vendor");
        result.Vendor = Localised(vendor, "Name");
        result.VendorId = DeviceFileParser.HexIdent(ChildValue(vendor, "Id"), 8);
        var devices = Descendants(root, "Device").Where(d => Child(d, "Type") is not null).ToList();
        var first = devices.FirstOrDefault();
        var type = Child(first, "Type");
        result.Model = devices.Count > 1 && Localised(First(root, "Group"), "Name") is { Length: > 0 } group ? group
            : Localised(first, "Name") ?? type?.Value;
        result.Ident = DeviceFileParser.HexIdent(type?.Attribute("ProductCode")?.Value, 8);
        result.VendorRevision = DeviceFileParser.HexIdent(type?.Attribute("RevisionNo")?.Value, 8);
        if (devices.Count > 1) result.Properties["Device variants in file"] = devices.Count.ToString();
        Join(result, "Order number", devices.Select(d => Child(d, "Type")?.Value.Trim()));
        if (first is null) result.AddWarning("The file does not describe any devices.");
        return result;
    }

    private static ParsedFile Iodd(string fileName, XElement root)
    {
        var result = new ParsedFile { Format = FormatCodes.Iodd, Network = "IO-Link" };
        var texts = PrimaryTexts(root, "PrimaryLanguage", "Text", "id", "value");
        string? TextOf(XElement? e) => e?.Attribute("textId")?.Value is { } id ? texts.GetValueOrDefault(id) : null;
        var identity = First(root, "DeviceIdentity");
        result.Vendor = identity?.Attribute("vendorName")?.Value;
        result.VendorId = DeviceFileParser.HexIdent(identity?.Attribute("vendorId")?.Value);
        result.Ident = DeviceFileParser.HexIdent(identity?.Attribute("deviceId")?.Value, 6);
        var variants = Descendants(root, "DeviceVariant").ToList();
        result.Model = TextOf(First(identity, "DeviceName")) ?? variants.FirstOrDefault()?.Attribute("productId")?.Value;
        result.Category = TextOf(First(identity, "DeviceFamily"));
        Join(result, "Order number", variants.Select(v => v.Attribute("productId")?.Value));
        foreach (var picture in variants.SelectMany(v => new[] { v.Attribute("deviceSymbol")?.Value, v.Attribute("deviceIcon")?.Value })
                     .Append(First(identity, "VendorLogo")?.Attribute("name")?.Value).OfType<string>().Distinct())
            result.Images.Add(Path.GetFileNameWithoutExtension(picture));
        if (First(root, "CommNetworkProfile")?.Attribute("iolinkRevision")?.Value is { Length: > 0 } link) result.Properties["IO-Link revision"] = link;
        var document = First(root, "DocumentInfo");
        result.VendorRevision = document?.Attribute("version")?.Value;
        result.FileDate = document?.Attribute("releaseDate")?.Value is { Length: >= 10 } date ? date[..10] : null;
        if (identity is null) result.AddWarning("The file has no DeviceIdentity element.");
        if (!Path.GetFileName(fileName).Contains("IODD", StringComparison.OrdinalIgnoreCase))
            result.AddWarning("The file name does not follow the IODD naming rule, so IO-Link tools may refuse it.");
        return result;
    }

    private static ParsedFile IoddLanguage(string fileName, XElement root)
    {
        var language = First(root, "Language")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "lang")?.Value;
        var result = new ParsedFile { Format = FormatCodes.Iodd, Network = "IO-Link" };
        if (language is { Length: >= 2 }) result.Language = language[..2].ToLowerInvariant();
        result.VendorRevision = First(root, "DocumentInfo")?.Attribute("version")?.Value;
        result.Properties["File kind"] = "IODD language file";
        result.AddWarning("This is the translation part of an IODD. Keep it together with the main file.");
        return result;
    }

    private static ParsedFile Xdd(XElement root)
    {
        var result = new ParsedFile { Format = FormatCodes.Xdd };
        var identity = First(root, "DeviceIdentity");
        result.Vendor = First(identity, "vendorName")?.Value;
        result.VendorId = First(identity, "vendorID")?.Value.Trim();
        result.Model = First(identity, "productName")?.Value;
        result.Ident = First(identity, "productID")?.Value.Trim();
        result.VendorRevision = Descendants(identity, "version").FirstOrDefault(v => v.Attribute("versionType")?.Value is "SW" or "FW")?.Value.Trim();
        Join(result, "Order number", Descendants(identity, "orderNumber").Select(o => o.Value));
        // openCONFIGURATOR writes files without an identity. The numbers are then still in the identity object, 1018.
        var numbers = root.Descendants().FirstOrDefault(e => e.Attribute("index")?.Value == "1018");
        string? Number(string sub) => numbers?.Elements().FirstOrDefault(e => e.Attribute("subIndex")?.Value == sub)?.Attribute("defaultValue")?.Value;
        result.Model ??= root.Descendants().FirstOrDefault(e => e.Attribute("index")?.Value == "1008")?.Attribute("defaultValue")?.Value;
        result.VendorId ??= Number("01");
        result.Ident ??= Number("02");
        var all = root.ToString(SaveOptions.DisableFormatting);
        result.Network = all.Contains("Powerlink", StringComparison.OrdinalIgnoreCase) || all.Contains("NMT_EPL", StringComparison.Ordinal) ? "POWERLINK"
            : all.Contains("CANopen", StringComparison.OrdinalIgnoreCase) ? "CANopen" : null;
        if (result.Vendor is null && result.Model is null) result.AddWarning("The file does not name a vendor or product.");
        return result;
    }

    private static ParsedFile Generic(string fileName, XElement root)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var csp = ext is ".cspp" or ".csp" || root.Name.LocalName.Contains("CSP", StringComparison.OrdinalIgnoreCase)
            || root.Name.NamespaceName.Contains("cc-link", StringComparison.OrdinalIgnoreCase);
        var result = new ParsedFile { Format = csp ? FormatCodes.Csp : FormatCodes.Other, Network = csp ? "CC-Link" : null };
        ReadCommonFields(root, result);
        result.AddWarning(csp ? "CSP+ details are read on a best effort basis, so check them."
            : $"This XML file (<{root.Name.LocalName}>) is not a device description that is recognised. Check the details.");
        return result;
    }

    public static void ReadCommonFields(byte[] xml, ParsedFile result)
    {
        if (Load(xml).Root is { } root) ReadCommonFields(root, result);
    }

    /// <summary>Looks for the names vendors commonly use, as elements or attributes.</summary>
    private static void ReadCommonFields(XElement root, ParsedFile result)
    {
        string? Find(params string[] names)
        {
            foreach (var name in names)
                foreach (var e in root.DescendantsAndSelf())
                {
                    if (e.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value is { Length: > 0 } a) return a;
                    if (!e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    var value = e.Attributes().FirstOrDefault(x => x.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase))?.Value
                        ?? (e.HasElements ? null : e.Value);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            return null;
        }
        result.Vendor ??= Find("VendorName", "Vendor_Name", "ManufacturerName", "Manufacturer");
        result.Model ??= Find("ModelName", "Model_Name", "DeviceModel", "ProductName", "DeviceName");
        result.VendorId ??= Find("VendorID", "VendorCode", "ManufacturerId");
        result.Ident ??= Find("ProductID", "ModelCode", "DeviceType", "DeviceId");
        result.VendorRevision ??= Find("DeviceRevision", "Version", "ItemRevision");
    }

    private static Dictionary<string, string> PrimaryTexts(XElement root, string container, string item, string idName, string valueName)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var scope = First(root, container) ?? First(root, "ExternalTextList") ?? root;
        foreach (var text in Descendants(scope, item))
            if (text.Attribute(idName)?.Value is { } id && text.Attribute(valueName)?.Value is { } value) texts.TryAdd(id, value.Trim());
        return texts;
    }

    /// <summary>ESI repeats names per language with a Windows language ID. 1033 is English.</summary>
    private static string? Localised(XElement? parent, string name)
    {
        var options = parent?.Elements().Where(e => e.Name.LocalName == name).ToList();
        return (options?.FirstOrDefault(e => e.Attribute("LcId")?.Value == "1033") ?? options?.FirstOrDefault())?.Value.Trim();
    }

    private static void Join(ParsedFile result, string label, IEnumerable<string?> values)
    {
        var distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct().ToList();
        if (distinct.Count == 0) return;
        result.Properties[label] = string.Join(", ", distinct.Take(12)) + (distinct.Count > 12 ? $" and {distinct.Count - 12} more" : "");
    }

    private static string Shorten(string text) => text.Length > 300 ? text[..297] + "..." : text;
    private static string? IsoDate(string d) => d.Length == 8 ? $"{d[..4]}-{d[4..6]}-{d[6..]}" : null;
    private static IEnumerable<XElement> Descendants(XElement? e, string name) => e?.DescendantsAndSelf().Where(x => x.Name.LocalName == name) ?? [];
    private static XElement? First(XElement? e, string name) => Descendants(e, name).FirstOrDefault();
    private static XElement? Child(XElement? e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
    private static string? ChildValue(XElement? e, string name) => Child(e, name)?.Value.Trim();

    /// <summary>A longer name is never right, and the pattern would take very long for it.</summary>
    internal static Match MatchName(string name) => name.Length > 255 ? Match.Empty : GsdmlName().Match(name);

    [GeneratedRegex(@"^GSDML-V(?<v>[\d.]+)-(?<vendor>.+?)-(?<name>.+)-(?<d>\d{8})(?:-\d{6})?(?:[-_ (].*)?\.(?:xml|gsdml|gsdx)$", RegexOptions.IgnoreCase)]
    private static partial Regex GsdmlName();
    [GeneratedRegex(@"V([\d.]+)\.xsd", RegexOptions.IgnoreCase)] private static partial Regex SchemaVersion();
}
