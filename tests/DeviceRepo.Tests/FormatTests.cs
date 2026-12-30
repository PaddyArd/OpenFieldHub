using System.Text;
using DeviceRepo.Core.Compare;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Tests;

public class FormatTests
{
    private static ParsedFile Parse(InputFile file) => DeviceFileParser.Parse(file.Name, file.Data);

    [Fact]
    public void Gsd_details_are_read()
    {
        var file = Parse(Samples.GsdFile());
        Assert.Equal((FormatCodes.Gsd, "Example Works", "Pump 1", "0x0ABC"), (file.Format, file.Vendor, file.Model, file.Ident));
        Assert.Contains("PUMP_N", file.Images);
        Assert.True(file.IsText);
    }

    [Theory]
    [InlineData("a.gsd", "default"), InlineData("a.GSE", "en"), InlineData("a.gsg", "de"), InlineData("a.gsf", "fr"), InlineData("a.gsi", "it"), InlineData("a.gsp", "pt"), InlineData("a.gss", "es")]
    public void Gsd_language_comes_from_the_extension(string name, string language) =>
        Assert.Equal(language, Parse(Samples.GsdFile(name)).Language);

    [Fact]
    public void Gsdml_details_are_read()
    {
        var file = Parse(Samples.Gsdml());
        Assert.Equal((FormatCodes.Gsdml, "Example Works"), (file.Format, file.Vendor));
        Assert.Contains("0456", file.Ident);
        Assert.NotNull(file.FileDate);
        Assert.Contains("GSDML-0123-0456-VALVE", file.Images);
    }

    [Fact]
    public void Two_kinds_of_eds_are_told_apart_by_content()
    {
        var ip = Parse(Samples.Eds());
        var can = Parse(Samples.CanopenEds());
        Assert.Equal((FormatCodes.Eds, "Example Works", "Drive 77", "EtherNet/IP"), (ip.Format, ip.Vendor, ip.Model, ip.Network));
        Assert.Equal((FormatCodes.CanopenEds, "Example Works", "CAN node"), (can.Format, can.Vendor, can.Model));
    }

    [Fact]
    public void Xml_kinds_are_told_apart_by_content()
    {
        var esi = Parse(Samples.Esi());
        var iodd = Parse(Samples.Iodd());
        Assert.Equal((FormatCodes.Esi, "Example Works"), (esi.Format, esi.Vendor));
        Assert.Equal((FormatCodes.Iodd, "Example Works", "Level sensor"), (iodd.Format, iodd.Vendor, iodd.Model));
    }

    [Fact]
    public void Broken_and_hostile_files_are_kept_with_a_warning()
    {
        Assert.NotNull(Parse(new("GSDML-x.xml", Encoding.UTF8.GetBytes("<ISO15745Profile><oops"))).Warning);
        var bomb = "<!DOCTYPE a [<!ENTITY x \"yy\"><!ENTITY z SYSTEM \"file:///etc/passwd\">]><IODevice>&z;</IODevice>";
        Assert.DoesNotContain("root:", string.Join(' ', Parse(new("a.xml", Encoding.UTF8.GetBytes(bomb))).Properties.Values));
        Parse(new("x.gsd", [0, 1, 2, 3, 255, 254]));
        Parse(new("x.eds", []));
    }

    [Theory]
    [InlineData("utf-8"), InlineData("latin1"), InlineData("utf-16")]
    public void Text_keeps_its_encoding_and_line_ends(string encoding)
    {
        var enc = Encoding.GetEncoding(encoding);
        byte[] data = [.. enc.GetPreamble(), .. enc.GetBytes("Vendor = \"Müller\"\r\nx = 1\r\n")];
        var text = TextCodec.Decode(data);
        Assert.Contains("Müller", text.Text);
        Assert.Equal(data, TextCodec.Encode(text.Text, text));
    }

    [Fact]
    public void Compare_shows_changed_lines_and_values()
    {
        var a = Samples.GsdFile().Data;
        var b = Samples.GsdFile(model: "Pump 2", extra: "Fail_Safe = 1").Data;
        var result = FileComparer.Compare("a.gsd", a, "b.gsd", b);
        Assert.False(result.Identical);
        Assert.Contains(result.Values, v => v.Left == "Pump 1" && v.Right == "Pump 2");
        Assert.True(FileComparer.Compare("a.gsd", a, "a.gsd", a).Identical);
        var x = Samples.Gsdml();
        var y = Samples.Bytes(System.Text.Encoding.UTF8.GetString(x.Data).Replace("Example Works", "Example Workshop"));
        Assert.Equal((0, 0, 1), FileComparer.Compare("a.xml", x.Data, "b.xml", y) is var r ? (r.Added, r.Removed, r.Changed) : default);
    }

    [Fact]
    public void Xdd_without_an_identity_is_read_from_the_object_dictionary()
    {
        var f = DeviceFileParser.Parse("drive.xdd", Samples.Bytes("""<ISO15745ProfileContainer><ProfileBody><ApplicationLayers><ObjectList><Object index="1008" name="NMT_ManufactDevName_VS" defaultValue="Drive X"/><Object index="1018"><SubObject subIndex="01" defaultValue="0xB7"/><SubObject subIndex="02" defaultValue="601"/></Object><Object index="1F83" name="NMT_EPLVersion_U8"/></ObjectList></ApplicationLayers></ProfileBody></ISO15745ProfileContainer>"""));
        Assert.Equal(("XDD", "Drive X", "0xB7", "601", "POWERLINK"), (f.Format, f.Model, f.VendorId, f.Ident, f.Network));
    }

    [Theory]
    [InlineData("0x0", "0x00000000", false), InlineData(null, null, false), InlineData("0x601", "0x601", true)]
    public void Generic_xdd_files_without_a_number_are_separate_devices(string? a, string? b, bool same)
    {
        ParsedFile File(string? ident) => new() { Format = FormatCodes.Xdd, Vendor = "Unknown vendor", Model = "openPOWERLINK device", Ident = ident };
        Assert.Equal(same, DeviceRepo.Core.Storage.Identity.DeviceId(File(a), "CiA401_CN.xdd") == DeviceRepo.Core.Storage.Identity.DeviceId(File(b), "CiA302_MN.xdd"));
    }
}
