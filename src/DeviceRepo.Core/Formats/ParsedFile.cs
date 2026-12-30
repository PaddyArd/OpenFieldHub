namespace DeviceRepo.Core.Formats;

public static class FormatCodes
{
    public const string Gsd = "GSD", Gsdml = "GSDML", Eds = "EDS", CanopenEds = "CANopen", Xdd = "XDD", Esi = "ESI",
        Iodd = "IODD", Csp = "CSP+", Edd = "EDD", CompiledDd = "DD", Fdi = "FDI", Dtm = "DTM", Other = "Other",
        LinkTemplate = "LinkTemplate";

    /// <summary>Every format shown to users, with the industry name.</summary>
    public static readonly IReadOnlyList<(string Code, string Description)> All =
    [
        (Gsd, "PROFIBUS GSD"), (Gsdml, "PROFINET GSDML"), (Eds, "EtherNet/IP, DeviceNet, ControlNet EDS"),
        (Esi, "EtherCAT ESI"), (Iodd, "IO-Link IODD"), (CanopenEds, "CANopen EDS / DCF"), (Xdd, "CANopen / POWERLINK XDD"),
        (Csp, "CC-Link CSP+"), (Edd, "EDD source (HART, FF, PA)"), (CompiledDd, "Compiled DD (HART, FF)"),
        (Fdi, "FDI package"), (Dtm, "FDT / DTM"), (Other, "Other"),
    ];
}

/// <summary>What could be read from a device file. Null means the file does not say.</summary>
public sealed class ParsedFile
{
    public string Format { get; set; } = FormatCodes.Other;
    public string? Vendor { get; set; }
    public string? VendorId { get; set; }
    public string? Model { get; set; }
    public string? Ident { get; set; }
    /// <summary>The revision the vendor gives in the file.</summary>
    public string? VendorRevision { get; set; }
    /// <summary>Date of the file according to its name or contents, as yyyy-MM-dd.</summary>
    public string? FileDate { get; set; }
    public string? Network { get; set; }
    public string? Category { get; set; }
    /// <summary>"default" or a two letter code.</summary>
    public string Language { get; set; } = "default";
    public string? Warning { get; set; }
    public bool IsText { get; set; }
    /// <summary>File names, usually without extension, of pictures the device file refers to.</summary>
    public List<string> Images { get; } = [];
    public SortedDictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

    public void AddWarning(string text) => Warning = Warning is null ? text : Warning + " " + text;
}
