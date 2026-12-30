using System.Text;

namespace DeviceRepo.Core.Formats;

/// <summary>Decodes device files for viewing and re-encodes edits the way the original was written.</summary>
public sealed record TextContent(string Text, string EncodingName, bool HasBom, string NewLine);

public static class TextCodec
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Windows1252;

    static TextCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Windows1252 = Encoding.GetEncoding(1252);
    }

    public static TextContent Decode(byte[] data)
    {
        var (encoding, name, bom) = Detect(data);
        var text = encoding.GetString(data, bom, data.Length - bom);
        return new TextContent(text, name, bom > 0, DominantNewLine(text));
    }

    /// <summary>Re-encodes edited text with the original encoding, byte order mark and line endings.</summary>
    public static byte[] Encode(string text, TextContent original)
    {
        var normalised = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", original.NewLine);
        var encoding = ByName(original.EncodingName);
        if (encoding.CodePage == 1252)
        {
            var strict = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
            try { return strict.GetBytes(normalised); }
            catch (EncoderFallbackException ex)
            {
                throw new DeviceRepoException($"This file uses the Windows-1252 character set, which cannot store '{ex.CharUnknown}'. Remove that character and save again.");
            }
        }
        var body = encoding.GetBytes(normalised);
        return original.HasBom ? [.. encoding.GetPreamble(), .. body] : body;
    }

    public static bool LooksBinary(byte[] data)
    {
        if (data.Length >= 2 && (data[0] == 0xFF && data[1] == 0xFE || data[0] == 0xFE && data[1] == 0xFF)) return false;
        var control = 0;
        var length = Math.Min(data.Length, 8192);
        for (var i = 0; i < length; i++)
        {
            if (data[i] == 0) return true;
            if (data[i] < 32 && data[i] is not (9 or 10 or 12 or 13 or 26)) control++;
        }
        return control > length / 50;
    }

    private static (Encoding, string, int) Detect(byte[] d)
    {
        if (d.Length >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF) return (new UTF8Encoding(true), "utf-8", 3);
        if (d.Length >= 2 && d[0] == 0xFF && d[1] == 0xFE) return (Encoding.Unicode, "utf-16", 2);
        if (d.Length >= 2 && d[0] == 0xFE && d[1] == 0xFF) return (Encoding.BigEndianUnicode, "utf-16BE", 2);
        try
        {
            StrictUtf8.GetCharCount(d);
            // Pure ASCII is ambiguous. XML defaults to UTF-8, the older text formats to Windows-1252.
            var ascii = !d.Any(b => b > 127);
            return ascii && !IsXml(d) ? (Windows1252, "windows-1252", 0) : (StrictUtf8, "utf-8", 0);
        }
        catch (DecoderFallbackException) { return (Windows1252, "windows-1252", 0); }
    }

    private static bool IsXml(byte[] d) => Array.Find(d, b => b is not (9 or 10 or 13 or 32)) == (byte)'<';

    private static Encoding ByName(string name) => name switch
    {
        "utf-8" => new UTF8Encoding(true),
        "utf-16" => Encoding.Unicode,
        "utf-16BE" => Encoding.BigEndianUnicode,
        _ => Windows1252,
    };

    private static string DominantNewLine(string text)
    {
        int crlf = 0, lf = 0;
        for (var i = 0; i < text.Length; i++)
            if (text[i] == '\n') { if (i > 0 && text[i - 1] == '\r') crlf++; else lf++; }
        return crlf >= lf ? "\r\n" : "\n";
    }
}
