using System.Text;
using DeviceRepo.Core.GsdLink;

namespace DeviceRepo.Tests;

public class LinkBuilderTests
{
    private static readonly byte[] Template = Samples.Bytes("""
        ; automatically generated GSD-File for IM153-2 (PA-Link)
        #Profibus_DP
        GSD_Revision = 5
        Module = "Fixed" 0x00
        7
        EndModule
        """);

    private static readonly LinkOptions At = new() { Timestamp = new DateTime(2024, 5, 6, 7, 8, 9) };
    private static string Text(LinkResult r) => Encoding.Latin1.GetString(r.Content!).Replace("\r\n", "\n");
    private static LinkResult Create(LinkKind kind, params (string, byte[])[] files) => LinkBuilder.Create(kind, Template, files, At);
    private static byte[] Gsd(string extra = "", string modules = "Module = \"Input\" 0x10\n1\nEndModule", string ident = "0x0ABC") => Samples.Bytes(Samples.Gsd(ident, extra: extra, modules: modules));

    [Fact]
    public void Pa_link_block_has_the_layout_of_the_original_tool()
    {
        var text = Text(Create(LinkKind.Im153Pa, ("pump.gsd", Gsd("Diagnostic_Alarm_supp = 1"))));
        Assert.EndsWith("""
            ;=======================================================================================
            ;pump.gsd
            ;following module included by 'GSD-TOOL for IM 157 / IM 153-2 - V 2.1'!
            ;06.05.24  07:08:09
            ;for visualisation purposes only!
            Module = "Example Works" 0x01, 0xf9 
            8
            EndModule
            Module = "Pump 1" 0x01, 0xf9 
            9
            EndModule
            Module = "Begin of Device_0ABC" 0x01, 0xfa
            10
            Ext_Module_Prm_Data_Len = 3
            Ext_User_Prm_Data_Const(0) @= 0x0A
            Ext_User_Prm_Data_Const(1) @= 0xBC
            Ext_User_Prm_Data_Ref(2) = 11
            EndModule
            Module = "Begin of Alarm-Device_0ABC" 0x01, 0xfb
            11
            Ext_Module_Prm_Data_Len = 3
            Ext_User_Prm_Data_Const(0) @= 0x0A
            Ext_User_Prm_Data_Const(1) @= 0xBC
            Ext_User_Prm_Data_Ref(2) = 11
            EndModule
            Module = "== Input_0ABC"@0x10
            Info_Text = "Input"

            12
            EndModule

            """.ReplaceLineEndings("\n").Replace('@', '\t'), text);
    }

    [Fact]
    public void Markers_depend_on_the_link_and_the_device()
    {
        var redundant = Gsd("Diagnostic_Alarm_supp = 1\nSlave_Redundancy_supp = 1\nPrmCmd_supp = 1");
        Assert.Contains("Begin of Device_h_supp_0ABC\" 0x01, 0xf8", Text(Create(LinkKind.Im153Y, ("a.gsd", redundant))));
        Assert.DoesNotContain("0xf8", Text(Create(LinkKind.Im157, ("a.gsd", redundant))));
        Assert.DoesNotContain("Alarm-Device", Text(Create(LinkKind.Im153Y, ("a.gsd", Gsd("Diagnostic_Alarm_supp = 1")))));
        var old = Text(Create(LinkKind.Im157Old, ("a.gsd", Gsd())));
        Assert.Contains("0x01, 0xfc", old);
        Assert.Contains("Module = \"End of Device\" 0x01, 0xfd", old);
        Assert.DoesNotContain("Info_Text", old);
    }

    [Fact]
    public void Current_c1_keyword_is_only_used_when_asked()
    {
        var file = ("a.gsd", Gsd("C1_Read_Write_supp = 1"));
        var standard = Create(LinkKind.Im153Pa, file);
        Assert.DoesNotContain("Alarm-Device", Text(standard));
        Assert.Contains(standard.Messages, m => m.Level == MessageLevel.Warning);
        Assert.Contains("Alarm-Device", Text(LinkBuilder.Create(LinkKind.Im153Pa, Template, [file], At with { RecogniseCurrentC1Keyword = true })));
    }

    [Fact]
    public void Long_names_are_shortened_and_numbered_when_alike()
    {
        var text = Text(Create(LinkKind.Im153Pa, ("a.gsd", Gsd(modules: """
            Module = "A very long module name number one" 0x10
            1
            EndModule
            Module = "A very long module name number two" 0x20
            2
            EndModule
            Module = "Some other rather long name" 0x30
            3
            EndModule
            """))));
        Assert.Contains("\"== A very long module n~1_0ABC\"", text);
        Assert.Contains("\"== A very long module n~2_0ABC\"", text);
        Assert.Contains("\"== Some other rather long_0ABC\"", text);
        Assert.Contains("Info_Text = \"A very long module name number two\"", text);
    }

    [Fact]
    public void Unsuitable_files_are_reported_and_left_out()
    {
        var pa = Samples.Bytes(Samples.Gsd().Replace("31.25_supp = 1", "31.25_supp = 0"));
        var twice = Gsd(modules: "Module = \"X\" 0x10\n1\nEndModule\nModule = \"X\" 0x20\n2\nEndModule");
        var result = Create(LinkKind.Im153Pa, ("dp.gsd", pa), ("twice.gsd", twice), ("empty.gsd", Gsd(modules: "")), ("bad.gsd", Gsd(ident: "0xzz")), ("self.gsd", Template), ("x.xml", pa));
        Assert.False(result.Success);
        Assert.Equal(7, result.Messages.Count(m => m.Level == MessageLevel.Error));
    }

    [Fact]
    public void One_language_is_used_per_device()
    {
        var result = Create(LinkKind.Im153Pa, ("a.gsd", Gsd()), ("a.gsg", Gsd()), ("A.GSE", Gsd()));
        Assert.Contains(";A.GSE", Text(result));
        Assert.DoesNotContain(";a.gs", Text(result));
    }

    [Fact]
    public void Extending_replaces_the_device_and_keeps_counting()
    {
        var first = Create(LinkKind.Im153Pa, ("a.gsd", Gsd()), ("b.gsd", Gsd(ident: "0x0DEF")));
        var second = LinkBuilder.Extend("sip58052.gsd", first.Content!, [("A.GSD", Gsd(modules: "Module = \"New\" 0x40\n1\nEndModule"))], At);
        var text = Text(second);
        Assert.Contains("== New_0ABC", text);
        Assert.DoesNotContain("== Input_0ABC", text);
        Assert.Contains("== Input_0DEF", text);
        var before = Text(first).Split('\n').Where(l => int.TryParse(l, out _)).Max(int.Parse);
        Assert.Contains($"Module = \"Example Works\" 0x01, 0xf9 \n{before + 1}\n", text);
        Assert.False(LinkBuilder.Extend("pump.gsd", Gsd(), [("a.gsd", Gsd())]).Success);
    }
}
