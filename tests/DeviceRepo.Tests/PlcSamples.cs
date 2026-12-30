using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Tests;

/// <summary>Made-up PLC projects with the parts that are read. No real project is part of the repository.</summary>
internal static class PlcSamples
{
    public static InputFile Logix() => new("Line.L5X", Samples.Bytes("""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <RSLogix5000Content SchemaRevision="1.0"><Controller Use="Target" Name="Line_4"><DataTypes/><Modules>
          <Module Name="Local" CatalogNumber="EX-CPU" Vendor="1" ProductType="14" ProductCode="9" Major="33" Minor="1" ParentModule="Local" Inhibited="false"><Ports><Port Id="1" Address="0" Type="ICP" Upstream="false"/></Ports></Module>
          <Module Name="Fan_1" CatalogNumber="EX-77" Vendor="321" ProductType="2" ProductCode="77" Major="1" Minor="2" ParentModule="Local" Inhibited="false"><Ports><Port Id="2" Address="192.0.2.10" Type="Ethernet" Upstream="true"/></Ports></Module>
          <Module Name="Fan_2" CatalogNumber="EX-77" Vendor="321" ProductType="2" ProductCode="77" Major="1" Minor="2" ParentModule="Local" Inhibited="true"><Ports><Port Id="2" Address="192.0.2.11" Type="Ethernet" Upstream="true"/></Ports></Module>
          <Module Name="Fan_3" CatalogNumber="EX-77" Vendor="321" ProductType="2" ProductCode="77" Major="4" Minor="1" ParentModule="Local" Inhibited="false"/>
          <Module Name="Scale" CatalogNumber="ETHERNET-MODULE" Vendor="1" ProductType="0" ProductCode="18" Major="1" Minor="1" ParentModule="Local" Inhibited="false"><Ports><Port Id="2" Address="3" Type="ICP" Upstream="true"/></Ports></Module>
        </Modules><Tags/></Controller></RSLogix5000Content>
        """));

    /// <summary>Pump 1 and Pump 2 use one file and Mixer another. The store also has bytes that only look like packed data.</summary>
    public static InputFile Tia()
    {
        static byte[] Device(string file, string name) =>
            [.. Encoding.Latin1.GetBytes($"\0\u0001GSD\\{file}\\DEVICE [1.0.0.1]"), 5, 0, 0, 0, 0, 0, 0, 1, .. BitConverter.GetBytes(Encoding.UTF8.GetByteCount(name)), .. Encoding.UTF8.GetBytes(name), 2, 0, 0];
        static byte[] Pack(byte[] data) { var o = new MemoryStream(); using (var z = new ZLibStream(o, CompressionLevel.Optimal)) z.Write(data); return o.ToArray(); }
        byte[] store = [0x40, 0x78, 0x9C, 0xFF, 0xFF, 0xFF, 0, .. Pack([.. Device("EXWO0ABC.gsd", "Pump 1"), .. Device("EXWO0ABC.gsd", "Pump 1")]), 1, 2, .. Pack([.. Device("EXWO0ABC.gsd", "Pümp 2"), .. Device("EXWO0DEF.gsd", "Mixer")])];
        // TIA Portal writes backslashes, as Windows does.
        return Zip("Line.zap21", ("Line_7.ap21", []), ("AdditionalFiles\\GSD\\EXWO0ABC.gsd", Samples.GsdFile().Data), ("AdditionalFiles\\GSD\\EXWO0DEF.gsd", Samples.GsdFile(ident: "0x0DEF", model: "Mixer").Data),
            ("AdditionalFiles\\GSD\\PUMP_N.bmp", Samples.Png), ("System\\PEData.plf", store));
    }

    public static InputFile Simatic()
    {
        string[] fields = ["NAME", "CEXTTYPE", "DPSUBSN", "SUBSTATN", "MODULN", "SUBMODN"];
        byte[] Table(params string[] rows)
        {
            const int width = 24;
            var data = new List<byte> { 3, 0, 0, 0 };
            data.AddRange(BitConverter.GetBytes(rows.Length)); data.AddRange(BitConverter.GetBytes((ushort)(33 + 32 * fields.Length))); data.AddRange(BitConverter.GetBytes((ushort)(1 + width * fields.Length)));
            data.AddRange(new byte[20]);
            foreach (var f in fields) data.AddRange([.. Encoding.ASCII.GetBytes(f.PadRight(11, '\0')), (byte)'C', 0, 0, 0, 0, width, .. new byte[15]]);
            data.Add(0x0D);
            foreach (var row in rows)
            {
                data.Add((byte)row[0]);
                foreach (var value in row[1..].Split('|')) data.AddRange(Encoding.Latin1.GetBytes((value + "\0").PadRight(width)));
            }
            return [.. data];
        }
        return Zip("Archive.zip", ("Plant/hOmSave7/s7hslntx/HOBJECT1.DBF", Table(" Pump 1|EXWO0ABC.GSD|7|5|0|0", " Input|EXWO0ABC.GSD\\0x10|7|5|1|0", "*Old pump|OLD00001.GSD|7|6|0|0", " Drive|EXWO0DEF.GSD|7|9|0|0", " Level|META|8|3|0|0")),
            ("Plant/hOmSave7/S7HDPSSX/HOBJECT1.DBF", Table(" Line A||7|0|0|0")), ("Plant/old.zip", [1, 2, 3]));
    }

    public static InputFile Omron()
    {
        static string Row(string settings, string name, string model) => $"""<DTMTable RowName="x" BinaryDTM="{Convert.ToHexString(Encoding.Unicode.GetBytes(settings))}" BinaryEngineeringData="{Convert.ToHexString(
            [0, 1, 6, 1, 0, 0, 0, .. Encoding.ASCII.GetBytes("$00000001-0002-0003-0004-000000000005"), 11, 0, 1, 0, 0, 0, 255, 255, 255, 255, 1, 0, 0, 0, 0, 0, 0, 0, 6, 1, 0, 0, 0, (byte)name.Length, .. Encoding.UTF8.GetBytes(name), .. Encoding.UTF8.GetBytes($"<fdt:VersionInformation name=\"{model}\" vendor=\"Example Works\" version=\"1\"/>")])}" />""";
        static string Slave(string file, char address) => $"<FDT/>\u0083\0\u0018\0{file}\u0084\0{address}\0\u0085\0\u0001\0";
        return new("Network.cpr", Samples.Bytes($"""
            <_x0035_0000000 xmlns="http://tempuri.org/XMLSchema.xsd">
              {Row("master", "Master", "Example master")}
              {Row(Slave("EXWO0ABC.gsd", '\u0002'), "Oven", "Pump 1")}
              {Row(Slave("EXWO0ABC.gsd", '\n'), "Paint shop robot", "Pump 1")}
            </_x0035_0000000>
            {Row(Slave("OLD00001.gsd", '\u0003'), "From an earlier save", "Old")}</_x0035_0000000>
            """));
    }

    /// <summary>An Access database with one deleted row, one row that moved to another page, and shortened text.</summary>
    public static InputFile Mitsubishi()
    {
        var pages = new List<byte[]> { new byte[4096], new byte[4096] };
        "Standard Jet DB"u8.CopyTo(pages[0].AsSpan(4)); pages[0][0x14] = 1;
        var tables = new List<object?[]>();
        pages.AddRange([[], []]); // The catalogue is filled in last, at page 2.
        Add("prj_SlaveParam", ["fdl_addr", "ident_no", "revision", "model_name", "vendor_name", "user_name"], 2,
            [5, 0x0ABC, "V1.0", "Pump 1", "Example Works", "P-101"], [6, 0x0ABC, "V1.0", "Pump 1", "Example Works", null], [7, 0x0DEF, "V9", "Actuator", "Example Works", "XV-1"]);
        Add("gsd_Station", ["ident_number", "gsdfile_name", "model_name", "revision"], 1, [0x0ABC, "EXWO0ABC.gsd", "Pump 1", "V1.0"], [0x0DEF, "renamed.gsd", "Actuator", "V9"]);
        pages[2] = Definition(["Id", "Type", "Name"], 2);
        pages[3] = Data(2, [.. tables.Select(t => Row(t, 2))]);
        return new("Network.dp2", [.. pages.SelectMany(p => p)]);

        void Add(string name, string[] columns, int numbers, params object?[][] rows)
        {
            var page = pages.Count;
            tables.Add([page, 1, name]);
            var last = Data(page, [Row(rows[^1], numbers)]);
            // First a deleted row, then the rows, and in place of the last one the address of row 0 on the next page.
            var data = Data(page, [Row(rows[0], numbers), .. rows[..^1].Select(r => Row(r, numbers)), BitConverter.GetBytes((page + 2) << 8)]);
            data[15] |= 0x80; data[14 + 2 * rows.Length + 1] |= 0x40; last[15] |= 0x80;
            pages.AddRange([Definition(columns, numbers), data, last]);
        }
        // The first columns are whole numbers and the others text.
        static byte[] Definition(string[] columns, int numbers)
        {
            var page = new byte[4096]; var s = page.AsSpan();
            page[0] = 2; page[1] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(s[45..], (ushort)columns.Length);
            BinaryPrimitives.WriteInt32LittleEndian(s[51..], 1);
            var name = 63 + 12 + 25 * columns.Length;
            for (var i = 0; i < columns.Length; i++)
            {
                var c = s.Slice(75 + 25 * i, 25);
                c[0] = (byte)(i < numbers ? 4 : 10); c[5] = (byte)i; c[7] = (byte)Math.Max(0, i - numbers); c[15] = (byte)(i < numbers ? 3 : 2); c[21] = (byte)(i < numbers ? 4 * i : 0); c[23] = 4;
                var text = Encoding.Unicode.GetBytes(columns[i]);
                BinaryPrimitives.WriteUInt16LittleEndian(s[name..], (ushort)text.Length); text.CopyTo(s[(name + 2)..]); name += 2 + text.Length;
            }
            return page;
        }
        static byte[] Row(object?[] values, int numbers)
        {
            var row = new List<byte>(BitConverter.GetBytes((ushort)values.Length));
            foreach (var v in values[..numbers]) row.AddRange(BitConverter.GetBytes((int)v!));
            var offsets = new List<int>();
            foreach (var v in values[numbers..]) { offsets.Add(row.Count); if (v is string t) row.AddRange(t.Length > 4 ? [0xFF, 0xFE, .. Encoding.Latin1.GetBytes(t)] : Encoding.Unicode.GetBytes(t)); }
            offsets.Add(row.Count);
            foreach (var o in Enumerable.Reverse(offsets)) row.AddRange(BitConverter.GetBytes((ushort)o));
            row.AddRange(BitConverter.GetBytes((ushort)(values.Length - numbers)));
            row.Add((byte)values.Select((v, i) => v is null ? 0 : 1 << i).Sum());
            return [.. row];
        }
        static byte[] Data(int table, List<byte[]> rows)
        {
            var page = new byte[4096]; var s = page.AsSpan();
            page[0] = 1; page[1] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(s[4..], table); BinaryPrimitives.WriteUInt16LittleEndian(s[12..], (ushort)rows.Count);
            var end = 4096;
            for (var i = 0; i < rows.Count; i++) { end -= rows[i].Length; rows[i].CopyTo(s[end..]); BinaryPrimitives.WriteUInt16LittleEndian(s[(14 + 2 * i)..], (ushort)end); }
            return page;
        }
    }

    public static InputFile Zip(string name, params (string Path, byte[] Data)[] files)
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var (path, data) in files) { using var stream = zip.CreateEntry(path).Open(); stream.Write(data); }
        return new(name, output.ToArray());
    }
}
