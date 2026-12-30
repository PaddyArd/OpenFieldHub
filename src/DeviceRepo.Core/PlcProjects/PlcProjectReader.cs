using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Core.PlcProjects;

/// <summary>What a PLC project says about the device file of a device. Devices with the same description use the same file.</summary>
public sealed record PlcDeviceType
{
    /// <summary>GSD, which covers GSDML too, or EDS.</summary>
    public string Format { get; init; } = FormatCodes.Gsd;
    public string? FileName { get; init; }
    public string? Vendor { get; init; }
    public string? VendorId { get; init; }
    /// <summary>Written as the library writes it: 0x0ABC for PROFIBUS, "type:code" for EDS.</summary>
    public string? Ident { get; init; }
    public string? Model { get; init; }
    public string? Revision { get; init; }
    /// <summary>Why the project does not say which device file this is.</summary>
    public string? Problem { get; init; }
}

/// <param name="Use">Null for a device file that the project carries without saying where it is used.</param>
public sealed record PlcDevice(PlcDeviceType Type, string? Use);

/// <param name="Files">Device files that are inside the PLC project.</param>
/// <param name="Plc">The name of the PLC. Only a Logix export says it for certain, so it is null for the others.</param>
public sealed record PlcProject(string Kind, string Name, List<PlcDevice> Devices, List<InputFile> Files, List<string> Notes, string? Plc = null);

/// <summary>Finds the devices in a PLC project or a network configuration. The file is only read, never kept.</summary>
public static partial class PlcProjectReader
{
    /// <summary>File endings to offer when choosing a file. TIA Portal puts its version in the ending.</summary>
    public static readonly string[] Patterns = ["*.L5X", "*.l5x", "*.zap*", "*.zip", "*.dp2", "*.cpr"];

    public static PlcProject Read(InputFile file)
    {
        var (data, name) = (file.Data, Path.GetFileNameWithoutExtension(file.Name));
        try
        {
            if (data is [(byte)'P', (byte)'K', ..])
            {
                using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
                var entries = zip.Entries.Select(e => (Path: e.FullName.Replace('\\', '/'), Entry: e)).ToList();
                if (entries.Any(e => e.Path.EndsWith("/S7HSLNTX/HOBJECT1.DBF", StringComparison.OrdinalIgnoreCase))) return Simatic(name, entries);
                if (entries.FirstOrDefault(e => TiaProject().IsMatch(e.Path)).Path is { } project) return Tia(Path.GetFileNameWithoutExtension(project), entries);
                throw new DeviceRepoException("This zip is not a TIA Portal or SIMATIC Manager archive with a hardware configuration. Use Add files for a zip of device files.");
            }
            if (JetDatabase.IsJet(data)) return Mitsubishi(name, new JetDatabase(data));
            if (!TextCodec.LooksBinary(data)) return Xml(name, data);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or FormatException or OverflowException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException or EndOfStreamException)
        {
            throw new DeviceRepoException("The file is damaged, or it was saved by a version that cannot be read.");
        }
        throw Unknown();
    }

    private static DeviceRepoException Unknown() =>
        new("This is not a PLC project that can be read. Use a Logix L5X export, a TIA Portal archive (.zap), a zipped SIMATIC Manager archive, or a Mitsubishi (.dp2) or Omron (.cpr) network configuration.");

    private static PlcProject Xml(string name, byte[] data)
    {
        using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        try { reader.MoveToContent(); } catch (XmlException) { throw Unknown(); }
        return reader.LocalName == "RSLogix5000Content" ? Logix(name, reader) : reader.IsStartElement() && reader.ReadToDescendant("DTMTable", reader.NamespaceURI) ? Omron(name, reader) : throw Unknown();
    }

    // ---------------------------------------------------------------- Rockwell Logix 5000

    private static PlcProject Logix(string name, XmlReader reader)
    {
        var plc = reader.ReadToFollowing("Controller") && reader.GetAttribute("Name") is { Length: > 0 } controller ? controller : null;
        name = plc ?? name;
        var devices = new List<PlcDevice>();
        if (reader.ReadToFollowing("Modules"))
            foreach (var module in ((XElement)XNode.ReadFrom(reader)).Elements("Module"))
            {
                string? Get(string key) => module.Attribute(key)?.Value is { Length: > 0 } v ? v : null;
                var generic = Get("ProductType") is null or "0";
                var port = module.Element("Ports")?.Elements("Port").FirstOrDefault(p => p.Attribute("Upstream")?.Value == "true");
                var (network, address) = (port?.Attribute("Type")?.Value, port?.Attribute("Address")?.Value);
                var place = string.IsNullOrEmpty(address) ? null : network == "Ethernet" ? address : $"{Get("ParentModule")}, {network} {address}";
                devices.Add(new(new PlcDeviceType
                {
                    Format = FormatCodes.Eds, VendorId = Get("Vendor"), Ident = generic ? null : $"{Get("ProductType")}:{Get("ProductCode")}", Model = Get("CatalogNumber"),
                    Revision = generic ? null : $"{Get("Major")}.{Get("Minor")}", Problem = generic ? "A generic module. The project does not say which device it stands for." : null,
                }, Use(Get("Name"), place, Get("Inhibited") == "true" ? "inhibited" : null)));
            }
        return new("Logix 5000 project", name, devices, [], ["Devices behind a DeviceNet or PROFIBUS gateway are not in an L5X file, so they are not listed."], plc);
    }

    // ---------------------------------------------------------------- Siemens TIA Portal

    private static PlcProject Tia(string name, List<(string Path, ZipArchiveEntry Entry)> entries)
    {
        var inside = entries.Where(e => TiaDeviceFile().IsMatch(e.Path) && DeviceFileParser.IsKnownDeviceFile(e.Path)).ToList();
        var files = ZipLimits.ReadTogether(inside.Select(e => e.Entry), 256L << 20).Select((f, i) => f with { Name = Path.GetFileName(inside[i].Path) }).ToList();
        var devices = new List<PlcDevice>();
        var notes = new List<string> { "Siemens' own devices are not listed, because TIA Portal needs no device file for them." };
        // shortcut: this store is not documented, so its text is searched for the devices. The files above are found without it.
        const int limit = 512 * 1024 * 1024;
        if (entries.FirstOrDefault(e => e.Path.EndsWith("System/PEData.plf", StringComparison.OrdinalIgnoreCase)).Entry is { } store)
        {
            if (store.Length > limit) notes.Add("The project is too large to read the names of the devices. Only its device files are listed.");
            else foreach (var text in Compressed(ZipLimits.Read(store, limit), limit))
                foreach (Match m in TiaDevice().Matches(text))
                    if (TiaName(text, m.Index + m.Length) is { } device) devices.Add(new(new() { FileName = m.Groups["file"].Value }, device));
        }
        devices = [.. devices.DistinctBy(d => (d.Type.FileName!.ToUpperInvariant(), d.Use))];
        if (devices.Count > 0) notes.Add("TIA Portal can keep names from earlier saves, so check the device names against the project.");
        devices.AddRange(files.Where(f => !devices.Any(d => d.Type.FileName!.Equals(f.Name, StringComparison.OrdinalIgnoreCase))).Select(f => new PlcDevice(new() { FileName = f.Name }, null)));
        return new("TIA Portal project", name, devices, files, notes);
    }

    /// <summary>The name follows the type after 8 bytes, with its length in front.</summary>
    private static string? TiaName(string text, int at)
    {
        if (at + 12 > text.Length) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(Encoding.Latin1.GetBytes(text, at + 8, 4));
        return length is > 0 and < 256 && at + 12 + length <= text.Length ? Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(text, at + 12, length)) : null;
    }

    /// <summary>Unpacks every zlib stream in a file. Bytes are kept one to a character, so that they can be searched as text.</summary>
    private static IEnumerable<string> Compressed(byte[] data, long limit)
    {
        // Far more than one part of a real project holds.
        const long most = 64L << 20;
        var buffer = new MemoryStream();
        for (var i = 0; i < data.Length - 2 && limit > 0; i++)
        {
            if (data[i] != 0x78 || data[i + 1] is not (0x01 or 0x5E or 0x9C or 0xDA)) continue;
            buffer.SetLength(0);
            try
            {
                using var stream = new ZLibStream(new MemoryStream(data, i, data.Length - i), CompressionMode.Decompress);
                var part = new byte[81920];
                for (int read; (read = stream.Read(part)) > 0 && buffer.Length < Math.Min(limit, most);) buffer.Write(part, 0, read);
            }
            catch (InvalidDataException) { continue; } // These two bytes were not the start of a stream.
            limit -= buffer.Length;
            yield return Encoding.Latin1.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }

    // ---------------------------------------------------------------- Siemens SIMATIC Manager

    private static PlcProject Simatic(string name, List<(string Path, ZipArchiveEntry Entry)> entries)
    {
        var devices = new List<PlcDevice>();
        var profinet = false;
        foreach (var (path, entry) in entries.Where(e => e.Path.EndsWith("/S7HSLNTX/HOBJECT1.DBF", StringComparison.OrdinalIgnoreCase)))
        {
            var folder = path[..^"S7HSLNTX/HOBJECT1.DBF".Length];
            IEnumerable<Dictionary<string, string>> Table(string table) =>
                entries.FirstOrDefault(e => e.Path.Equals($"{folder}{table}/HOBJECT1.DBF", StringComparison.OrdinalIgnoreCase)).Entry is { } t ? Dbase(ZipLimits.Read(t)) : [];
            if (folder.Split('/', StringSplitOptions.RemoveEmptyEntries) is [.., var project, _]) name = project;
            var networks = Table("S7HDPSSX").Where(r => r["SUBSTATN"] == "0").DistinctBy(r => r["DPSUBSN"]).ToDictionary(r => r["DPSUBSN"], r => r["NAME"]);
            profinet |= Table("S7HPNOMX").Any();
            // The row of the slave itself, not of its modules.
            foreach (var row in Dbase(ZipLimits.Read(entry)).Where(r => r["MODULN"] == "0" && r["SUBMODN"] == "0"))
            {
                var file = row["CEXTTYPE"].Split('\\')[0].Trim().ToUpperInvariant();
                var use = Use(row["NAME"], networks.GetValueOrDefault(row["DPSUBSN"]) ?? "network " + row["DPSUBSN"], "address " + row["SUBSTATN"]);
                devices.Add(new(GsdName().IsMatch(file) ? new() { FileName = file } : new() { Problem = "The project does not name a device file for these." }, use));
            }
        }
        List<string> notes = ["Siemens' own devices are not listed, because STEP 7 needs no device file for them."];
        if (profinet) notes.Add("The project also has PROFINET devices. The archive does not name their device files, so they are not listed.");
        return new("SIMATIC Manager project", name, devices, [], notes);
    }

    /// <summary>Reads a dBASE table, leaving out deleted rows.</summary>
    private static IEnumerable<Dictionary<string, string>> Dbase(byte[] data)
    {
        var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        int header = BitConverter.ToUInt16(data, 8), length = BitConverter.ToUInt16(data, 10);
        var fields = new List<(string Name, int Length)>();
        for (var at = 32; data[at] != 0x0D; at += 32) fields.Add((Encoding.Latin1.GetString(data, at, 11).Split('\0')[0], data[at + 16]));
        for (var row = 0; row < count && header + (row + 1L) * length <= data.Length; row++)
        {
            var at = header + row * length;
            if (data[at++] == '*') continue;
            var values = new Dictionary<string, string>();
            foreach (var (field, size) in fields) { values[field] = Encoding.Latin1.GetString(data, at, size).Split('\0')[0].Trim(); at += size; }
            yield return values;
        }
    }

    // ---------------------------------------------------------------- Mitsubishi and Omron

    private static PlcProject Mitsubishi(string name, JetDatabase database)
    {
        if (database.ReadTable("prj_SlaveParam") is not { } slaves) throw Unknown();
        var stations = database.ReadTable("gsd_Station") ?? [];
        var devices = slaves.Select(s =>
        {
            var same = stations.Where(t => t.GetValueOrDefault("ident_number") == s.GetValueOrDefault("ident_no")).ToList();
            var station = same.FirstOrDefault(t => t.GetValueOrDefault("model_name") == s.GetValueOrDefault("model_name") && t.GetValueOrDefault("revision") == s.GetValueOrDefault("revision"))
                ?? (same.Count == 1 ? same[0] : null);
            return new PlcDevice(new()
            {
                FileName = station?.GetValueOrDefault("gsdfile_name") is { Length: > 0 } f ? Path.GetFileName(f.Replace('\\', '/')) : null, Ident = DeviceFileParser.HexIdent(s.GetValueOrDefault("ident_no")),
                Model = DeviceFileParser.Clean(s.GetValueOrDefault("model_name")), Vendor = DeviceFileParser.Clean(s.GetValueOrDefault("vendor_name")), Revision = DeviceFileParser.Clean(s.GetValueOrDefault("revision")),
            }, Use(s.GetValueOrDefault("user_name"), "address " + s.GetValueOrDefault("fdl_addr")));
        }).ToList();
        return new("Mitsubishi network configuration", name, devices, [], []);
    }

    /// <summary>
    /// The values are objects of the configurator, which are searched for text and never loaded, because loading could run code.
    /// Reading stops at the end of the root element: remains of earlier saves follow it.
    /// </summary>
    private static PlcProject Omron(string name, XmlReader reader)
    {
        var devices = new List<PlcDevice>();
        do
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "DTMTable") continue;
            var settings = Encoding.Unicode.GetString(Convert.FromHexString(reader.GetAttribute("BinaryDTM") ?? ""));
            // The master has no device file.
            if (OmronFile().Match(settings) is not { Success: true } file) continue;
            var details = Convert.FromHexString(reader.GetAttribute("BinaryEngineeringData") ?? "");
            var type = OmronType().Match(Encoding.UTF8.GetString(details));
            string? Get(string group) => type.Success ? DeviceFileParser.Clean(WebUtility.HtmlDecode(type.Groups[group].Value)) : null;
            devices.Add(new(new() { FileName = file.Groups["file"].Value, Model = Get("model"), Vendor = Get("vendor") }, Use(OmronName(details), "address " + (int)file.Groups["address"].Value[0])));
        } while (reader.Read() && reader.Depth > 0);
        return new("Omron network configuration", name, devices, [], []);
    }

    /// <summary>The name is the string after the number of the device. Each string has a mark, a number of 4 bytes and its length in front.</summary>
    private static string? OmronName(byte[] details)
    {
        var id = OmronId().Match(Encoding.Latin1.GetString(details));
        if (!id.Success) return null;
        using var reader = new BinaryReader(new MemoryStream(details, id.Index + id.Length, details.Length - id.Index - id.Length));
        return reader.ReadString();
    }

    private static string Use(string? name, params string?[] details)
    {
        var known = details.Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
        name = DeviceFileParser.Clean(name) ?? "Unnamed";
        return known.Count == 0 ? name : $"{name} ({string.Join(", ", known)})";
    }

    [GeneratedRegex(@"(^|/)[^/]+\.ap\d\d$", RegexOptions.IgnoreCase)] private static partial Regex TiaProject();
    [GeneratedRegex(@"(^|/)AdditionalFiles/GSD/[^/]+$", RegexOptions.IgnoreCase)] private static partial Regex TiaDeviceFile();
    // PROFIBUS devices are at DEVICE. D is the PROFINET spelling of TIA Openness, for which there was no project to check it with.
    [GeneratedRegex(@"GSD\\(?<file>[^\\\0]{1,200})\\(DEVICE|D) \[[^\]\0]{1,40}\]", RegexOptions.IgnoreCase)] private static partial Regex TiaDevice();
    [GeneratedRegex(@"^[^.]+\.GS?[A-Z]?$")] private static partial Regex GsdName();
    [GeneratedRegex("\u0083\0.\0(?<file>[^\0-\x1F\u0083\u0084<>]{1,200}\\.gs[a-z])\u0084\0(?<address>.)\0\u0085", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex OmronFile();
    [GeneratedRegex("""VersionInformation name="(?<model>[^"]*)" vendor="(?<vendor>[^"]*)""")] private static partial Regex OmronType();
    [GeneratedRegex(@"\$[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}.*?\x06.{4}", RegexOptions.Singleline)] private static partial Regex OmronId();
}
