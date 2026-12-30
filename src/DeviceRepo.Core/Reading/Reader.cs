using DeviceRepo.Core.Formats;

namespace DeviceRepo.Core.Reading;

public enum ReaderKind { None, Pdf, Markdown, Text }

/// <summary>Which of the built-in readers can show a document.</summary>
public static class Reader
{
    /// <summary>Goes by the name alone, for lists. The contents are checked when the document is opened.</summary>
    public static ReaderKind For(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => ReaderKind.Pdf,
        ".md" or ".markdown" => ReaderKind.Markdown,
        ".txt" or ".log" or ".csv" or ".ini" or ".cfg" or ".conf" or ".json" or ".xml" or ".yaml" or ".yml" or ".nfo" or ".asc" => ReaderKind.Text,
        _ => ReaderKind.None,
    };

    public static ReaderKind For(string fileName, byte[] data) => For(fileName) switch
    {
        ReaderKind.Pdf => IsPdf(data) ? ReaderKind.Pdf : ReaderKind.None,
        ReaderKind.None => ReaderKind.None,
        var kind => TextCodec.LooksBinary(data) ? ReaderKind.None : kind,
    };

    /// <summary>Some programs write a few bytes before the header, and readers accept that.</summary>
    public static bool IsPdf(byte[] data) => data.AsSpan(0, Math.Min(data.Length, 1024)).IndexOf("%PDF-"u8) >= 0;

    /// <summary>
    /// Whether a document may be handed to the program that the system uses for its type. Documents come from other people, so
    /// programs and scripts are only ever saved, never started.
    /// </summary>
    public static bool IsSafeToOpen(string fileName) => For(fileName) != ReaderKind.None || DeviceFileParser.IsImage(fileName)
        || Path.GetExtension(fileName).ToLowerInvariant() is ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or ".rtf" or ".doc" or ".xls" or ".ppt" or ".zip" or ".dwg" or ".dxf" or ".stp" or ".step";
}
