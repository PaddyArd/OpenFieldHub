using System.Text;
using DeviceRepo.Core.Reading;

namespace DeviceRepo.Core.Storage;

/// <summary>What people write about a device, in Markdown. It travels with the details of the device, so it is kept small.</summary>
public static class DeviceNotes
{
    /// <summary>About twenty pages. Longer texts belong with the documents.</summary>
    public const int MaxBytes = 64 * 1024;

    public static int Size(string? notes) => notes is null ? 0 : Encoding.UTF8.GetByteCount(notes);
    public static bool IsTooLong(string? notes) => Size(notes) > MaxBytes;

    public static void Check(string? notes)
    {
        if (IsTooLong(notes)) throw new DeviceRepoException($"The notes take {(Size(notes) + 1023) / 1024} KB and may take {MaxBytes / 1024} KB at most. Shorten them, or add the text as a document.");
    }

    /// <summary>Line breaks stay where they were typed, as in notes from before Markdown.</summary>
    public static List<MarkdownBlock> Read(string? notes) => string.IsNullOrEmpty(notes) ? [] : MarkdownDocument.Read(notes, keepLineBreaks: true);

    internal static string Fingerprint(string? notes) => Identity.Sha256(Encoding.UTF8.GetBytes(notes ?? ""));
}
