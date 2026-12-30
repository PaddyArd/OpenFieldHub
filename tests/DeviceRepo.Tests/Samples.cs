using System.Text;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Tests;

/// <summary>Made-up device files. No vendor file is part of the repository.</summary>
internal static class Samples
{
    public static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text.ReplaceLineEndings("\r\n"));

    /// <summary>A PDF with one line of text on each page.</summary>
    public static byte[] Pdf(params string[] pages)
    {
        var objects = new List<string> { "<</Type/Catalog/Pages 2 0 R>>", $"<</Type/Pages/Count {pages.Length}/Kids[{string.Join(' ', pages.Select((_, i) => $"{4 + i * 2} 0 R"))}]>>", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>" };
        foreach (var text in pages)
        {
            var draw = $"BT /F1 24 Tf 72 700 Td ({text}) Tj ET";
            objects.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F1 3 0 R>>>>/Contents {objects.Count + 2} 0 R>>");
            objects.Add($"<</Length {draw.Length}>>stream\n{draw}\nendstream");
        }
        var file = new StringBuilder("%PDF-1.4\n");
        var places = new List<int>();
        foreach (var (o, i) in objects.Select((o, i) => (o, i))) { places.Add(file.Length); file.Append($"{i + 1} 0 obj{o}endobj\n"); }
        var end = file.Length;
        file.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n").Append(string.Concat(places.Select(p => $"{p:D10} 00000 n \n"))).Append($"trailer<</Size {objects.Count + 1}/Root 1 0 R>>\nstartxref\n{end}\n%%EOF");
        return Encoding.ASCII.GetBytes(file.ToString());
    }

    public static string Gsd(string ident = "0x0ABC", string vendor = "Example Works", string model = "Pump 1", string extra = "", string modules = "Module = \"Input\" 0x10\n1\nEndModule") => $"""
        #Profibus_DP
        GSD_Revision = 3
        Vendor_Name = "{vendor}"
        Model_Name = "{model}" ; comment
        Revision = "V1.0"
        Ident_Number = {ident}
        Protocol_Ident = 0
        Station_Type = 0
        31.25_supp = 1
        93.75_supp = 1
        12M_supp = 1
        Max_Module = 4
        Bitmap_Device = "PUMP_N"
        {extra}
        {modules}
        """;

    public static InputFile GsdFile(string name = "EXWO0ABC.gsd", string ident = "0x0ABC", string vendor = "Example Works", string model = "Pump 1", string extra = "") =>
        new(name, Bytes(Gsd(ident, vendor, model, extra)));

    public static InputFile Gsdml(string date = "20240101", string model = "Valve") => new($"GSDML-V2.35-Example-Valve-{date}.xml", Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="utf-8"?>
        <ISO15745Profile xmlns="http://www.profibus.com/GSDML/2003/11/DeviceProfile">
          <!-- {date} --><ProfileHeader><ProfileIdentification>PROFINET Device Profile</ProfileIdentification></ProfileHeader>
          <ProfileBody>
            <DeviceIdentity VendorID="0x0123" DeviceID="0x0456"><InfoText TextId="T1"/><VendorName Value="Example Works"/></DeviceIdentity>
            <DeviceFunction><Family MainFamily="I/O" ProductFamily="{model}"/></DeviceFunction>
            <ApplicationProcess><DeviceAccessPointList><DeviceAccessPointItem ID="D1" GraphicRef="G1"><ModuleInfo><Name TextId="T1"/></ModuleInfo></DeviceAccessPointItem></DeviceAccessPointList>
            <GraphicsList><GraphicItem ID="G1" GraphicFile="GSDML-0123-0456-VALVE"/></GraphicsList>
            <ExternalTextList><PrimaryLanguage><Text TextId="T1" Value="{model} interface"/></PrimaryLanguage></ExternalTextList></ApplicationProcess>
          </ProfileBody>
        </ISO15745Profile>
        """));

    public static InputFile Eds(string revision = "1") => new("drive.eds", Bytes($"""
        [File]
        DescText = "Example EDS";
        [Device]
        VendCode = 321;
        VendName = "Example Works";
        ProdType = 2;
        ProdTypeStr = "AC Drive";
        ProdCode = 77;
        MajRev = {revision};
        MinRev = 2;
        ProdName = "Drive 77";
        Catalog = "EX-77";
        [Device Classification]
        Class1 = EtherNetIP;
        """));

    public static InputFile CanopenEds() => new("node.eds", Bytes("""
        [FileInfo]
        FileName=node.eds
        FileVersion=1
        [DeviceInfo]
        VendorName=Example Works
        VendorNumber=0x00000321
        ProductName=CAN node
        ProductNumber=0x42
        BaudRate_125=1
        """));

    public static InputFile Esi() => new("example.xml", Encoding.UTF8.GetBytes("""
        <?xml version="1.0"?>
        <EtherCATInfo><Vendor><Id>#x00000321</Id><Name>Example Works</Name></Vendor>
        <Descriptions><Devices><Device Physics="YY"><Type ProductCode="#x1234" RevisionNo="#x00010000">EC100</Type><Name LcId="1033">EtherCAT coupler</Name></Device></Devices></Descriptions></EtherCATInfo>
        """));

    public static InputFile Iodd() => new("Example-Sensor-20230101-IODD1.1.xml", Encoding.UTF8.GetBytes("""
        <?xml version="1.0" encoding="UTF-8"?>
        <IODevice xmlns="http://www.io-link.com/IODD/2010/10">
          <DocumentInfo version="V1.2" releaseDate="2023-01-01" copyright="x"/>
          <ProfileBody><DeviceIdentity vendorId="801" vendorName="Example Works" deviceId="4321">
            <VendorText textId="V"/><DeviceName textId="N"/><DeviceVariantCollection><DeviceVariant productId="S-1" deviceSymbol="Example-S1-pic.png"><Name textId="N"/></DeviceVariant></DeviceVariantCollection>
          </DeviceIdentity></ProfileBody>
          <ExternalTextCollection><PrimaryLanguage xml:lang="en"><Text id="N" value="Level sensor"/></PrimaryLanguage></ExternalTextCollection>
        </IODevice>
        """));

    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("devicerepo-test-").FullName;
    public string this[string name] => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        // Windows does not delete files that are marked read-only, as the copies for other programs are.
        foreach (var file in new DirectoryInfo(Path).EnumerateFiles("*", SearchOption.AllDirectories)) MakeWritable(file);
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }

    /// <summary>
    /// A file can go between listing and this, such as the -wal of a database when a test that runs beside this one empties the pools of SQLite.
    /// It then counts as read-only, and changing that fails.
    /// </summary>
    internal static void MakeWritable(FileInfo file)
    {
        try { if (file.IsReadOnly) file.IsReadOnly = false; }
        catch (Exception) when (!File.Exists(file.FullName)) { }
    }
}
