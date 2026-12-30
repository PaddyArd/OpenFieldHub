using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.GsdLink;

/// <summary>The gateway modules that a combined GSD file can be made for.</summary>
public enum LinkKind { Im157Old, Im157, Im153Pa, Im153Y, Im153PaRev4, Im153YRev4 }

public sealed record LinkVariant(LinkKind Kind, string Label, string OrderNumbers, string TemplateName, string OutputName, bool IsPa, bool IsV0);

public enum MessageLevel { Info, Warning, Error }
public sealed record LinkMessage(MessageLevel Level, string? FileName, string Text);
public sealed record LinkResult(string FileName, byte[]? Content, List<LinkMessage> Messages)
{
    public bool Success => Content is not null;
}

public sealed record LinkOptions
{
    /// <summary>
    /// The Siemens tool looks for C1_Master_Read_Write_supp, which current GSD files do not use. They say C1_Read_Write_supp
    /// (GSD revision 3 and later). Off by default, so that the output matches the original tool.
    /// </summary>
    public bool RecogniseCurrentC1Keyword { get; init; }
    public DateTime? Timestamp { get; init; }
}

/// <summary>
/// Does the job of the Siemens "GSD-Tool for IM 157 / IM 153-2": a PROFIBUS master from another vendor sees a DP/PA-Link or
/// Y-Link as one slave, so the GSD files of the field devices behind it have to be merged into the GSD file of the link.
/// Written from the tool's help text and its observed output. The Siemens templates are not included.
/// </summary>
public static partial class LinkBuilder
{
    public static readonly IReadOnlyList<LinkVariant> Variants =
    [
        new(LinkKind.Im153Pa, "IM 153-2 as DP/PA-Link (GSD revision 5)", "6ES7 153-2BAx1-0XB0, 6ES7 153-2BAx2-0XB0", "pa_link_2bax1.dat", "sip58052.gsd", true, false),
        new(LinkKind.Im153Y, "IM 153-2 as Y-Link (GSD revision 5)", "6ES7 153-2BAx1-0XB0, 6ES7 153-2BAx2-0XB0", "y_link_2bax1.dat", "si058052.gsd", false, false),
        new(LinkKind.Im153PaRev4, "IM 153-2 as DP/PA-Link (GSD revision 4, for COM PROFIBUS)", "6ES7 153-2BAx1-0XB0, 6ES7 153-2BAx2-0XB0", "pa_link_2bax1_rev4.dat", "sip58052.gsd", true, false),
        new(LinkKind.Im153YRev4, "IM 153-2 as Y-Link (GSD revision 4, for COM PROFIBUS)", "6ES7 153-2BAx1-0XB0, 6ES7 153-2BAx2-0XB0", "y_link_2bax1_rev4.dat", "si058052.gsd", false, false),
        new(LinkKind.Im157, "IM 157 DP/PA-Link", "6ES7 157-0AA82-0XA0", "imlinkv1.dat", "si048052.gsd", true, false),
        new(LinkKind.Im157Old, "IM 157 DP/PA-Link, older versions", "6ES7 157-0AA00-0XA0, 6ES7 157-0AA80-0XA0, 6ES7 157-0AA81-0XA0", "imlinkv0.dat", "siem8052.gsd", true, true),
    ];

    private const string Separator = ";=======================================================================================";
    private const string Marker = "automatically generated GSD-File for";
    private const int MaxModuleName = 22;
    private static readonly string[] LanguagePriority = [".gse", ".gsd", ".gsg", ".gsf", ".gsi", ".gsp", ".gss"];
    private static readonly string[] YLinkSpeeds = ["45.45", "93.75", "187.5", "500", "1.5M", "3M", "6M", "12M"];

    public static LinkVariant Variant(LinkKind kind) => Variants.First(v => v.Kind == kind);

    public static bool IsTemplateName(string fileName) =>
        Variants.Any(v => v.TemplateName.Equals(Path.GetFileName(fileName), StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates a new combined file from a template.</summary>
    public static LinkResult Create(LinkKind kind, byte[] template, IEnumerable<(string Name, byte[] Data)> devices, LinkOptions? options = null)
    {
        var variant = Variant(kind);
        return Build(variant, variant.OutputName, TextCodec.Decode(template), devices, options ?? new LinkOptions(), []);
    }

    /// <summary>Adds devices to a combined file. A device that is already in it is replaced.</summary>
    public static LinkResult Extend(string fileName, byte[] existing, IEnumerable<(string Name, byte[] Data)> devices, LinkOptions? options = null)
    {
        var content = TextCodec.Decode(existing);
        var kind = Recognise(content.Text);
        var messages = new List<LinkMessage>();
        if (kind is null)
        {
            messages.Add(new(MessageLevel.Error, fileName, "This is not a combined DP/PA-Link or Y-Link GSD file, so it cannot be extended."));
            return new LinkResult(fileName, null, messages);
        }
        messages.Add(new(MessageLevel.Info, fileName, $"Recognised as {Variant(kind.Value).Label}."));
        return Build(Variant(kind.Value), fileName, content, devices, options ?? new LinkOptions(), messages);
    }

    /// <summary>Reads the link type from the header of a combined file.</summary>
    public static LinkKind? Recognise(string text)
    {
        if (!text.Contains(Marker, StringComparison.OrdinalIgnoreCase)) return null;
        var keywords = GsdFormat.DeviceKeywords(text);
        var header = text[..Math.Min(text.Length, 2000)];
        if (header.Contains("IM153-2", StringComparison.OrdinalIgnoreCase))
        {
            var pa = header.Contains("PA-Link", StringComparison.OrdinalIgnoreCase);
            var rev4 = keywords.GetValueOrDefault("GSD_Revision") == "4";
            return pa ? rev4 ? LinkKind.Im153PaRev4 : LinkKind.Im153Pa : rev4 ? LinkKind.Im153YRev4 : LinkKind.Im153Y;
        }
        return header.Contains("157-0AA82", StringComparison.OrdinalIgnoreCase) && keywords.GetValueOrDefault("GSD_Revision") != "2"
            ? LinkKind.Im157 : LinkKind.Im157Old;
    }

    private sealed class Slave
    {
        public required string FileName;
        public string Vendor = "UNKNOWN VENDOR-NAME", Model = "UNKNOWN MODEL-NAME", Ident = "";
        public int MaxModule;
        public bool Alarm, C1, CurrentC1, Redundant, PrmCmd;
        public List<Module> Modules = [];
    }

    private sealed class Module
    {
        public required string Prefix, Name, Rest;
        public string? InfoText;
        public string? ShortName;
    }

    private static LinkResult Build(LinkVariant variant, string outputName, TextContent start, IEnumerable<(string Name, byte[] Data)> devices, LinkOptions options, List<LinkMessage> messages)
    {
        var slaves = new List<Slave>();
        foreach (var (name, data) in PreferredLanguages(devices, messages))
            if (ReadSlave(variant, name, TextCodec.Decode(data).Text, messages) is { } slave) slaves.Add(slave);
        if (slaves.Count == 0)
        {
            messages.Add(new(MessageLevel.Error, null, "No file was created, because none of the selected device files can be used."));
            return new LinkResult(outputName, null, messages);
        }

        var lines = start.Text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
        // Number on from the highest module that was ever in the file, as existing projects refer to modules by number.
        var number = Math.Max(1, HighestModule(lines));
        RemoveBlocks(lines, slaves, messages);
        var output = new Writer(lines, number);
        foreach (var slave in slaves) WriteSlave(output, variant, slave, options, messages);
        messages.Add(new(MessageLevel.Info, null, $"{outputName} was created with {slaves.Count} device{(slaves.Count == 1 ? "" : "s")} added."));
        var content = TextCodec.Encode(string.Join('\n', output.Lines) + "\n", start with { NewLine = "\r\n" });
        return new LinkResult(outputName, content, messages);
    }

    /// <summary>If a device comes in several languages, only one is used. English comes first, as in the original tool.</summary>
    private static List<(string Name, byte[] Data)> PreferredLanguages(IEnumerable<(string Name, byte[] Data)> devices, List<LinkMessage> messages)
    {
        var chosen = new List<(string, byte[])>();
        foreach (var group in devices.GroupBy(d => Path.GetFileNameWithoutExtension(d.Name), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderBy(d => Array.IndexOf(LanguagePriority, Path.GetExtension(d.Name).ToLowerInvariant()) is >= 0 and var i ? i : 99).ToList();
            if (Array.IndexOf(LanguagePriority, Path.GetExtension(ordered[0].Name).ToLowerInvariant()) < 0)
            {
                messages.Add(new(MessageLevel.Error, ordered[0].Name, "This is not a GSD file."));
                continue;
            }
            chosen.Add(ordered[0]);
            if (ordered.Count > 1) messages.Add(new(MessageLevel.Info, ordered[0].Name, $"Used instead of {string.Join(", ", ordered.Skip(1).Select(o => o.Name))}, which describe the same device."));
        }
        return chosen;
    }

    private static Slave? ReadSlave(LinkVariant variant, string fileName, string text, List<LinkMessage> messages)
    {
        void Error(string message) => messages.Add(new(MessageLevel.Error, fileName, message));
        if (text.Contains(Marker, StringComparison.OrdinalIgnoreCase))
        {
            Error("This is itself a combined link file, so it cannot be added to another one.");
            return null;
        }
        var keywords = GsdFormat.DeviceKeywords(text);
        bool On(string key) => keywords.GetValueOrDefault(key) == "1";
        int Number(string key) => int.TryParse(keywords.GetValueOrDefault(key), out var n) ? n : 0;

        var ident = DeviceFileParser.HexIdent(keywords.GetValueOrDefault("Ident_Number"));
        if (ident is null || !FourHexDigits().IsMatch(ident)) { Error("The file has no valid Ident_Number."); return null; }
        if (variant.IsPa && !On("31.25_supp"))
        {
            Error("The file does not support 31.25 kbit/s (31.25_supp = 1), so this is not a PROFIBUS PA device.");
            return null;
        }
        if (!variant.IsPa && !YLinkSpeeds.Any(s => On(s + "_supp")))
        {
            Error("The file does not support any speed that a Y-Link can use (45.45 kbit/s or faster).");
            return null;
        }

        var slave = new Slave
        {
            FileName = fileName,
            // Keep the letter case from the file, as the original tool does.
            Ident = RawIdent(keywords.GetValueOrDefault("Ident_Number")!) ?? ident[2..], MaxModule = Number("Max_Module"),
            Alarm = keywords.Any(k => k.Key.EndsWith("_Alarm_supp", StringComparison.OrdinalIgnoreCase) && k.Value == "1"),
            C1 = On("C1_Master_Read_Write_supp"), CurrentC1 = On("C1_Read_Write_supp"),
            Redundant = (Number("Slave_Redundancy_supp") & 1) == 1, PrmCmd = On("PrmCmd_supp"),
        };
        if (keywords.GetValueOrDefault("Vendor_Name") is { Length: > 0 } vendor) slave.Vendor = vendor;
        if (keywords.GetValueOrDefault("Model_Name") is { Length: > 0 } model) slave.Model = model;
        ReadModules(text, slave);

        if (slave.Modules.Count == 0) { Error("The file does not define any modules, so there is nothing to add."); return null; }
        var repeated = slave.Modules.GroupBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null) { Error($"Two modules have the same name: \"{repeated.Key}\"."); return null; }
        ShortenNames(slave, messages);
        return slave;
    }

    private static void ReadModules(string text, Slave slave)
    {
        Module? open = null;
        // Continued lines stay continued in the output, as GSD files have a limit on the line length.
        foreach (var line in GsdFormat.LogicalLines(text, keepBreaks: true))
        {
            var match = ModuleLine().Match(line);
            if (match.Success)
            {
                open = new Module { Prefix = match.Groups[1].Value, Name = WithoutBreaks(match.Groups[2].Value), Rest = match.Groups[3].Value.Trim() };
                slave.Modules.Add(open);
            }
            else if (line.TrimStart().StartsWith("EndModule", StringComparison.OrdinalIgnoreCase)) open = null;
            else if (open is not null && InfoLine().Match(line) is { Success: true } info) open.InfoText = info.Groups[1].Value.Trim();
        }
    }

    private static string WithoutBreaks(string text) => text.Replace("\\\n", "");

    /// <summary>
    /// The link limits names to 22 characters. Longer names that start with the same 19 characters are numbered, as they could
    /// not be told apart otherwise.
    /// </summary>
    private static void ShortenNames(Slave slave, List<LinkMessage> messages)
    {
        var similar = slave.Modules.Where(m => m.Name.Length > MaxModuleName).GroupBy(m => m.Name[..19], StringComparer.Ordinal).Where(g => g.Count() > 1);
        var changes = new List<string>();
        foreach (var group in similar)
        {
            var index = 0;
            foreach (var module in group)
            {
                index = Math.Min(index + 1, 99);
                module.ShortName = index < 10 ? $"{module.Name[..20]}~{index}" : $"{module.Name[..19]}~{index}";
                changes.Add($"\"{module.Name}\" is now \"{module.ShortName}\"");
            }
            if (group.Count() > 99)
                messages.Add(new(MessageLevel.Warning, slave.FileName, $"More than 99 modules start with \"{group.Key}\". The last ones share the ending ~99, so they cannot be told apart."));
        }
        if (changes.Count > 0)
            messages.Add(new(MessageLevel.Info, slave.FileName, $"{changes.Count} long module names were shortened and numbered: {string.Join("; ", changes)}."));
    }

    private static void WriteSlave(Writer output, LinkVariant variant, Slave slave, LinkOptions options, List<LinkMessage> messages)
    {
        output.Add(Separator);
        output.Add(";" + slave.FileName);
        // Same wording as the original, so that either tool can extend a file made by the other.
        output.Add(";following module included by 'GSD-TOOL for IM 157 / IM 153-2 - V 2.1'!");
        output.Add(";" + (options.Timestamp ?? DateTime.Now).ToString("dd.MM.yy  HH:mm:ss", CultureInfo.InvariantCulture));
        output.Add(";for visualisation purposes only!");
        output.Module($"Module = \"{slave.Vendor}\" 0x01, 0xf9 ");
        output.Module($"Module = \"{slave.Model}\" 0x01, 0xf9 ");

        // Older IM 157 modules need markers around devices, except those that say they have a single slot.
        var markers = slave.MaxModule != 1;
        if (variant.IsV0) { if (markers) output.Module($"Module = \"Begin of Device_{slave.Ident}\" 0x01, 0xfc"); }
        else
        {
            var c1 = slave.C1 || options.RecogniseCurrentC1Keyword && slave.CurrentC1;
            if ((slave.Alarm || c1) && slave.Redundant && slave.PrmCmd && variant.Kind != LinkKind.Im157) Begin("Begin of Device_h_supp", "0xf8");
            else
            {
                Begin("Begin of Device", "0xfa");
                if (variant.IsPa && (slave.Alarm || c1)) Begin("Begin of Alarm-Device", "0xfb");
                if (slave.CurrentC1 && !slave.C1 && !options.RecogniseCurrentC1Keyword && (variant.IsPa && !slave.Alarm || !slave.Alarm && slave.Redundant && slave.PrmCmd))
                    messages.Add(new(MessageLevel.Warning, slave.FileName,
                        "The device supports C1 read/write, but states it with the current keyword, which the Siemens tool ignores. "
                        + "The file matches the Siemens tool. Turn on 'Recognise the current C1 keyword' if you need the alarm or redundancy marker."));
            }
        }

        foreach (var module in slave.Modules)
        {
            // The Siemens tool keeps the space or tabs before the name, which makes the two outputs easy to compare.
            var name = module.ShortName ?? (module.Name.Length > MaxModuleName ? module.Name[..MaxModuleName] : module.Name);
            var info = variant.IsV0 ? null : string.IsNullOrEmpty(module.InfoText) ? module.Name : $"{module.Name}; {module.InfoText}";
            output.Module($"{module.Prefix}\"== {name}_{slave.Ident}\"\t{module.Rest}", info is null ? [] : [.. Info(info).Split('\n'), ""], infoFirst: true);
        }
        if (variant.IsV0 && markers) output.Module("Module = \"End of Device\" 0x01, 0xfd");

        void Begin(string label, string code) => output.Module($"Module = \"{label}_{slave.Ident}\" 0x01, {code}",
        [
            "Ext_Module_Prm_Data_Len = 3", $"Ext_User_Prm_Data_Const(0) \t= 0x{slave.Ident[..2]}", $"Ext_User_Prm_Data_Const(1) \t= 0x{slave.Ident[2..]}",
            "Ext_User_Prm_Data_Ref(2) = 11",
        ]);
    }

    private static string Info(string text)
    {
        if (WithoutBreaks(text).Length > 256) text = WithoutBreaks(text)[..256];
        return $"Info_Text = \"{text}\"";
    }

    private static int HighestModule(List<string> lines)
    {
        var highest = 0;
        var open = false;
        foreach (var line in lines)
        {
            var text = line.Trim();
            if (ModuleLine().IsMatch(line)) open = true;
            else if (text.StartsWith("EndModule", StringComparison.OrdinalIgnoreCase)) open = false;
            else if (open && int.TryParse(GsdFormat.WithoutComment(text).Trim(), out var number)) highest = Math.Max(highest, number);
        }
        return highest;
    }

    private static void RemoveBlocks(List<string> lines, List<Slave> slaves, List<LinkMessage> messages)
    {
        for (var i = lines.Count - 2; i >= 0; i--)
        {
            if (lines[i].TrimEnd() != Separator) continue;
            var name = lines[i + 1].TrimStart(';').Trim();
            if (!slaves.Any(s => s.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            var end = lines.FindIndex(i + 1, l => l.TrimEnd() == Separator);
            lines.RemoveRange(i, (end < 0 ? lines.Count : end) - i);
            messages.Add(new(MessageLevel.Info, name, "The earlier entry for this device was replaced."));
        }
    }

    private static string? RawIdent(string value)
    {
        value = value.Trim();
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && FourHexDigits().IsMatch(value) ? value[2..] : null;
    }

    private sealed class Writer(List<string> lines, int number)
    {
        public List<string> Lines => lines;
        private int _number = number;
        public void Add(string line) => lines.Add(line);

        public void Module(string header, string[]? body = null, bool infoFirst = false)
        {
            lines.Add(header);
            if (infoFirst) lines.AddRange(body ?? []);
            lines.Add((++_number).ToString(CultureInfo.InvariantCulture));
            if (!infoFirst) lines.AddRange(body ?? []);
            lines.Add("EndModule");
        }
    }

    [GeneratedRegex("^(\\s*Module\\s*=\\s*)\"([^\"]*)\"(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex ModuleLine();
    [GeneratedRegex("^\\s*Info_Text\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase)] private static partial Regex InfoLine();
    [GeneratedRegex("^0x[0-9a-f]{4}$", RegexOptions.IgnoreCase)] private static partial Regex FourHexDigits();
}
