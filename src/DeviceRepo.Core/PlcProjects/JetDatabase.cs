using System.Buffers.Binary;
using System.Text;

namespace DeviceRepo.Core.PlcProjects;

/// <summary>
/// Reads tables from an Access 2000 to 2003 database (Jet 4). The Access driver exists only on Windows, and only where someone
/// installed it. shortcut: reads whole numbers and short text and no encrypted files, extend Value when a table needs more.
/// </summary>
internal sealed class JetDatabase(byte[] data)
{
    private const int PageSize = 4096;
    private const int CatalogPage = 2;

    public static bool IsJet(byte[] data) => data.Length > PageSize && data.AsSpan(4, 15).SequenceEqual("Standard Jet DB"u8);

    /// <summary>The rows of a table, or null if the database does not have it.</summary>
    public List<Dictionary<string, string?>>? ReadTable(string name)
    {
        if (data[0x14] != 1) throw new InvalidDataException("Not a Jet 4 database.");
        var entry = Rows(CatalogPage).FirstOrDefault(r => r.GetValueOrDefault("Type") == "1" && string.Equals(r.GetValueOrDefault("Name"), name, StringComparison.OrdinalIgnoreCase));
        return entry is null ? null : Rows(int.Parse(entry["Id"]!) & 0xFFFFFF).ToList();
    }

    private sealed record Column(string Name, byte Type, int Number, int VariableIndex, bool Fixed, int Offset, int Length);

    private int Short(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
    private int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));

    private List<Column> Columns(int page)
    {
        if (data[page * PageSize] != 2) throw new InvalidDataException("The table definition is damaged.");
        // A long definition goes on in further pages, each with a header of 8 bytes.
        var definition = new List<byte>(data.AsSpan(page * PageSize, PageSize).ToArray());
        var pages = 1;
        for (var next = Int(page * PageSize + 4); next != 0; next = Int(next * PageSize + 4))
        {
            if (++pages > 100) throw new InvalidDataException("The table definition is damaged.");
            definition.AddRange(data.AsSpan(next * PageSize + 8, PageSize - 8));
        }
        var d = definition.ToArray().AsSpan();
        var count = BinaryPrimitives.ReadUInt16LittleEndian(d[45..]);
        var first = 63 + 12 * BinaryPrimitives.ReadInt32LittleEndian(d[51..]);
        var names = first + 25 * count;
        var columns = new List<Column>();
        for (var i = 0; i < count; i++)
        {
            var c = d.Slice(first + 25 * i, 25);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(d[names..]);
            columns.Add(new Column(Encoding.Unicode.GetString(d.Slice(names + 2, length)), c[0], BinaryPrimitives.ReadUInt16LittleEndian(c[5..]),
                BinaryPrimitives.ReadUInt16LittleEndian(c[7..]), (c[15] & 1) != 0, BinaryPrimitives.ReadUInt16LittleEndian(c[21..]), BinaryPrimitives.ReadUInt16LittleEndian(c[23..])));
            names += 2 + length;
        }
        return columns;
    }

    private IEnumerable<Dictionary<string, string?>> Rows(int definitionPage)
    {
        var columns = Columns(definitionPage);
        for (var page = 0; page < data.Length / PageSize; page++)
        {
            var start = page * PageSize;
            if (data[start] != 1 || Int(start + 4) != definitionPage) continue;
            for (var row = 0; row < Short(start + 12); row++)
            {
                var flags = Short(start + 14 + 2 * row);
                if ((flags & 0x8000) != 0) continue; // deleted
                var (from, to) = Bounds(start, row);
                // A row that grew lives on another page, and only its address is left here.
                if ((flags & 0x4000) != 0) (from, to) = Bounds((Int(from) >> 8 & 0xFFFFFF) * PageSize, data[from]);
                yield return Row(columns, from, to);
            }
        }
    }

    /// <summary>Rows fill a page from its end, so each one stops where the row before it starts.</summary>
    private (int From, int To) Bounds(int page, int row) =>
        (page + (Short(page + 14 + 2 * row) & 0x1FFF), page + (row == 0 ? PageSize : Short(page + 12 + 2 * row) & 0x1FFF));

    private Dictionary<string, string?> Row(List<Column> columns, int from, int to)
    {
        // Column count, fixed values, variable values, their offsets backwards, their count, and one bit for each column that has a value.
        var present = to - (Short(from) + 7) / 8;
        var variable = columns.Any(c => !c.Fixed) ? Short(present - 2) : 0;
        var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in columns)
        {
            string? value = null;
            if (c.Number < Short(from) && (data[present + c.Number / 8] >> c.Number % 8 & 1) != 0)
            {
                if (c.Fixed) value = Value(c.Type, data.AsSpan(from + 2 + c.Offset, c.Length));
                else if (c.VariableIndex < variable)
                {
                    var at = present - 4 - 2 * c.VariableIndex;
                    value = Value(c.Type, data.AsSpan((from + Short(at))..(from + Short(at - 2))));
                }
            }
            row[c.Name] = value;
        }
        return row;
    }

    private static string? Value(byte type, ReadOnlySpan<byte> v) => type switch
    {
        2 => v[0].ToString(),
        3 => BinaryPrimitives.ReadInt16LittleEndian(v).ToString(),
        4 => BinaryPrimitives.ReadInt32LittleEndian(v).ToString(),
        10 => Text(v),
        _ => null,
    };

    /// <summary>Text is UTF-16. After FF FE it is shortened to one byte a character, and a zero switches between the two.</summary>
    private static string Text(ReadOnlySpan<byte> v)
    {
        if (v is not [0xFF, 0xFE, .. var rest]) return Encoding.Unicode.GetString(v);
        var text = new StringBuilder();
        var shortened = true;
        for (var i = 0; i < rest.Length;)
        {
            if (rest[i] == 0) { shortened = !shortened; i++; }
            else if (shortened) text.Append((char)rest[i++]);
            else { text.Append((char)BinaryPrimitives.ReadUInt16LittleEndian(rest[i..])); i += 2; }
        }
        return text.ToString();
    }
}
