using System.Text;
using System.Xml;
using System.Xml.Linq;
using DeviceRepo.Core.Formats;
using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace DeviceRepo.Core.Compare;

public enum LineChange { Same, Added, Removed, Changed, Gap }
public sealed record TextPart(string Text, bool Changed);
public sealed record CompareSide(int? Number, LineChange Change, List<TextPart> Parts);
public sealed record CompareRow(CompareSide Left, CompareSide Right);
public sealed record ValueChange(string Name, string? Left, string? Right);
public sealed record CompareResult(List<CompareRow> Rows, List<ValueChange> Values, int Added, int Removed, int Changed, bool Identical, string? Note);

/// <summary>Side by side comparison, plus a list of the settings that differ.</summary>
public static class FileComparer
{
    private const int MaxLines = 60_000;

    public static CompareResult Compare(string leftName, byte[] left, string rightName, byte[] right, bool ignoreWhitespace = true)
    {
        var values = CompareValues(DeviceFileParser.Parse(leftName, left), DeviceFileParser.Parse(rightName, right));
        if (left.AsSpan().SequenceEqual(right)) return new([], values, 0, 0, 0, true, "The files are identical.");
        if (TextCodec.LooksBinary(left) || TextCodec.LooksBinary(right))
            return new([], values, 0, 0, 0, false, "At least one of these files is binary, so only the details can be compared.");

        var (a, b) = (TextCodec.Decode(left).Text, TextCodec.Decode(right).Text);
        if ((IsOneLine(a) || IsOneLine(b)) && LayOut(left) is { } first && LayOut(right) is { } second) (a, b) = (first, second);
        values.AddRange(CompareKeywords(leftName, a, rightName, b));
        if (a.Count(c => c == '\n') > MaxLines || b.Count(c => c == '\n') > MaxLines)
            return new([], values, 0, 0, 0, false, "These files are too long to compare line by line, so only the details are shown.");

        var model = new SideBySideDiffBuilder(new Differ()).BuildDiffModel(a, b, ignoreWhitespace);
        var rows = new List<CompareRow>(model.OldText.Lines.Count);
        int added = 0, removed = 0, changed = 0;
        for (var i = 0; i < model.OldText.Lines.Count; i++)
        {
            var (l, r) = (model.OldText.Lines[i], model.NewText.Lines[i]);
            if (r.Type == ChangeType.Inserted) added++;
            else if (l.Type == ChangeType.Deleted) removed++;
            else if (l.Type == ChangeType.Modified) changed++;
            rows.Add(new CompareRow(Side(l), Side(r)));
        }
        var note = added + removed + changed == 0 ? "The text is the same. Only spacing, line endings or character encoding differ." : null;
        return new(rows, values, added, removed, changed, false, note);
    }

    /// <summary>Vendors sometimes ship XML on a few very long lines, which cannot be compared line by line until it is laid out.</summary>
    private static bool IsOneLine(string text) => text.AsSpan().TrimStart().StartsWith("<") && text.Length / (text.Count(c => c == '\n') + 1) > 400;

    private static string? LayOut(byte[] data)
    {
        try
        {
            var document = XmlFormats.Load(data);
            var output = new StringBuilder();
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true })) document.Save(writer);
            return output.ToString();
        }
        catch (XmlException) { return null; }
    }

    private static CompareSide Side(DiffPiece piece)
    {
        var change = piece.Type switch
        {
            ChangeType.Inserted => LineChange.Added, ChangeType.Deleted => LineChange.Removed, ChangeType.Modified => LineChange.Changed,
            ChangeType.Imaginary => LineChange.Gap, _ => LineChange.Same,
        };
        var parts = new List<TextPart>();
        if (piece.Type == ChangeType.Modified && piece.SubPieces.Count > 0)
            foreach (var sub in piece.SubPieces.Where(s => !string.IsNullOrEmpty(s.Text)))
            {
                var different = sub.Type != ChangeType.Unchanged;
                if (parts.Count > 0 && parts[^1].Changed == different) parts[^1] = new TextPart(parts[^1].Text + sub.Text, different);
                else parts.Add(new TextPart(sub.Text, different));
            }
        else parts.Add(new TextPart(piece.Text ?? "", false));
        return new CompareSide(piece.Position, change, parts);
    }

    private static List<ValueChange> CompareValues(ParsedFile a, ParsedFile b)
    {
        var changes = new List<ValueChange>();
        void Add(string name, string? l, string? r) { if (!string.Equals(l, r, StringComparison.Ordinal)) changes.Add(new(name, l, r)); }
        Add("File type", a.Format, b.Format);
        Add("Vendor", a.Vendor, b.Vendor);
        Add("Model", a.Model, b.Model);
        Add("Ident number", a.Ident, b.Ident);
        Add("Revision", a.VendorRevision, b.VendorRevision);
        Add("Network", a.Network, b.Network);
        foreach (var key in a.Properties.Keys.Union(b.Properties.Keys).Order()) Add(key, a.Properties.GetValueOrDefault(key), b.Properties.GetValueOrDefault(key));
        return changes;
    }

    /// <summary>For GSD files, reordered lines matter less than which keywords changed value.</summary>
    private static IEnumerable<ValueChange> CompareKeywords(string leftName, string a, string rightName, string b)
    {
        if (DeviceFileParser.Parse(leftName, Encoding.Latin1.GetBytes(a)).Format != FormatCodes.Gsd
            || DeviceFileParser.Parse(rightName, Encoding.Latin1.GetBytes(b)).Format != FormatCodes.Gsd) yield break;
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Vendor_Name", "Model_Name", "Ident_Number", "Revision", "GSD_Revision", "Hardware_Release", "Software_Release", "OrderNumber",
            "Max_Module", "Max_Input_Len", "Max_Output_Len", "Implementation_Type",
        };
        var (left, right) = (GsdFormat.DeviceKeywords(a), GsdFormat.DeviceKeywords(b));
        foreach (var key in left.Keys.Union(right.Keys, StringComparer.OrdinalIgnoreCase).Where(k => !shown.Contains(k)).Order(StringComparer.OrdinalIgnoreCase))
            if (left.GetValueOrDefault(key) is var l && right.GetValueOrDefault(key) is var r && l != r) yield return new(key, l, r);
    }
}
