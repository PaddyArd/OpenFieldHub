using System.Globalization;
using System.Text.RegularExpressions;

namespace DeviceRepo.Core.Storage;

/// <summary>Whether a device file is meant for the firmware that is installed in a device.</summary>
/// <param name="State">One of <see cref="FirmwareStates"/>.</param>
/// <param name="Text">The reason, for people.</param>
public sealed record FirmwareFit(string State, string Text);

public static class FirmwareStates
{
    public const string In = "in", Out = "out", Unknown = "unknown";
    public static string Label(string state) => state switch { In => "fits", Out => "does not fit", _ => "cannot tell" };
}

/// <summary>
/// Compares the installed firmware with what a file states, or with what someone typed in for it. Only a range can rule a firmware out.
/// A single version says what the file was made for, and most files go on working with later firmware, so another one is "cannot tell".
/// Text that is not understood in full is "cannot tell" as well, so that nobody relies on a guess.
/// </summary>
public static partial class FirmwareCheck
{
    /// <returns>Null if no installed firmware was entered.</returns>
    public static FirmwareFit? Check(Compatibility file, string? installed)
    {
        if (string.IsNullOrWhiteSpace(installed)) return null;
        // What a person typed counts first. It is there because the file itself says too little.
        if ((file.Typed ?? file.Stated) is not { } text) return new(FirmwareStates.Unknown, "Nothing says which firmware this file is for. Enter it with Fits on the page of the device.");
        var source = file.Typed is null ? "The file states " + text : $"Typed in for this file: {text}";
        if (Clean(text) == Clean(installed)) return new(FirmwareStates.In, source + ".");
        if (Version(installed) is not { } mine) return new(FirmwareStates.Unknown, $"{source}. The installed firmware is not a plain version number, so it cannot be compared.");
        if (Ranges(text) is not { } ranges) return new(FirmwareStates.Unknown, $"{source}. This is not a range that can be compared.");
        var answers = ranges.Select(r => r.Holds(mine)).ToList();
        if (answers.Contains(true)) return new(FirmwareStates.In, source + ".");
        if (answers.Contains(null)) return new(FirmwareStates.Unknown, $"{source}. The installed firmware needs more digits to compare it.");
        return ranges.All(r => r.IsRange) ? new(FirmwareStates.Out, source + ".") : new(FirmwareStates.Unknown, $"{source}. That is a single version and not a range, so another one may work as well.");
    }

    private sealed record Range(int[]? Low, bool LowIn, int[]? High, bool HighIn, bool IsRange = true)
    {
        /// <returns>Null if the installed version is too short to tell.</returns>
        public bool? Holds(int[] v)
        {
            var low = Low is null ? true : Above(v, Low, LowIn);
            var high = High is null ? true : Below(v, High, HighIn);
            return low == false || high == false ? false : low is null || high is null ? null : true;
        }

        private static bool? Above(int[] v, int[] bound, bool included)
        {
            var order = Compare(v, bound, Math.Max(v.Length, bound.Length));
            return order > 0 || order == 0 && included ? true : IsStart(v, bound) ? null : false;
        }

        /// <summary>Up to 3.4 means every 3.4.x too.</summary>
        private static bool? Below(int[] v, int[] bound, bool included)
        {
            if (included && Compare(v, bound, bound.Length) > 0 || !included && Compare(v, bound, Math.Max(v.Length, bound.Length)) >= 0) return false;
            return IsStart(v, bound) && (included || bound.Skip(v.Length).Any(n => n > 0)) ? null : true;
        }

        private static bool IsStart(int[] v, int[] bound) => v.Length < bound.Length && Compare(v, bound, v.Length) == 0;
    }

    private static int Compare(int[] a, int[] b, int length)
    {
        for (var i = 0; i < length; i++)
            if (a.ElementAtOrDefault(i).CompareTo(b.ElementAtOrDefault(i)) is var order and not 0) return order;
        return 0;
    }

    private static List<Range>? Ranges(string text)
    {
        var parts = Separators().Split(Clean(text)).Where(p => p.Length > 0).Select(One).OfType<Range>().ToList();
        if (parts.Count == 0 || parts.Count < Separators().Split(Clean(text)).Count(p => p.Length > 0)) return null;
        // ">= 2.0, < 3.0" is one range. Everything else in a list stands for itself.
        if (parts is [{ High: null, IsRange: true } low, { Low: null, IsRange: true } high]) parts = [new Range(low.Low, low.LowIn, high.High, high.HighIn)];
        return parts.Any(p => p.Low is { } a && p.High is { } b && Compare(a, b, b.Length) > 0) ? null : parts;
    }

    private static Range? One(string part)
    {
        if (Version(part) is { } single) return new(single, true, single, true, false);
        if (Wild().Match(part) is { Success: true } wild && Version(wild.Groups[1].Value) is { } start) return new(start, true, start, true);
        if (Between().Match(part) is { Success: true } two && Version(two.Groups[1].Value) is { } from && Version(two.Groups[2].Value) is { } to) return new(from, true, to, true);
        if (Compared().Match(part) is { Success: true } sign && Version(sign.Groups[2].Value) is { } bound)
            return sign.Groups[1].Value switch { ">" => new(bound, false, null, false), "<" => new(null, false, bound, false), "<=" or "≤" or "up to" or "until" => new(null, false, bound, true), _ => new(bound, true, null, false) };
        if (Later().Match(part) is { Success: true } later && Version(later.Groups[1].Value) is { } lowest) return new(lowest, true, null, false);
        if (Earlier().Match(part) is { Success: true } earlier && Version(earlier.Groups[1].Value) is { } highest) return new(null, false, highest, true);
        return null;
    }

    private static int[]? Version(string text)
    {
        if (Number().Match(Clean(text)) is not { Success: true } m) return null;
        var parts = m.Groups[1].Value.Split('.');
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++) if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return null;
        return numbers;
    }

    /// <summary>Without capitals, repeated spaces and words that only say that a version follows.</summary>
    private static string Clean(string text) => Spaces().Replace(Words().Replace(text.ToLowerInvariant(), " "), " ").Trim();

    [GeneratedRegex(@"\b(?:firmware|fw|software|sw|device|revisions?|rev\.?|releases?|versions?|ver\.?)(?=[\s\d:v]|$):?")] private static partial Regex Words();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\s*(?:[,;]|\bor\b(?!\s+(?:later|newer|higher|above|up|earlier|older|lower|below))|\band\b(?!\s+(?:later|newer|higher|above|up|earlier|older|lower|below)))\s*")] private static partial Regex Separators();
    [GeneratedRegex(@"^v?\.?\s*(\d{1,9}(?:\.\d{1,9}){0,5})$")] private static partial Regex Number();
    [GeneratedRegex(@"^(v?\s*\d[\d.]*)\.[x*]$")] private static partial Regex Wild();
    [GeneratedRegex(@"^(?:from |between )?(v?\s*[\d.]+?)\s*(?:to|through|until|up to|-|–|—|\.\.\.?|…)\s*(v?\s*[\d.]+)$")] private static partial Regex Between();
    [GeneratedRegex(@"^(>=|≥|<=|≤|>|<|from|since|up to|until)\s*(.+)$")] private static partial Regex Compared();
    [GeneratedRegex(@"^(.+?)\s*(?:\+|(?:or|and)\s+(?:later|newer|higher|above|up))$")] private static partial Regex Later();
    [GeneratedRegex(@"^(.+?)\s*(?:or|and)\s+(?:earlier|older|lower|below)$")] private static partial Regex Earlier();
}
