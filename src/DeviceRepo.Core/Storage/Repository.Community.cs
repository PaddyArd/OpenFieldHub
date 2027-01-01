using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>
/// Community numbers, such as 1.0, for files that were edited here. In each line, the edits of one version of the vendor's file are counted
/// together, and no number is given to two different contents. A revision that brings back earlier contents carries their number.
/// </summary>
public sealed partial class Repository
{
    /// <summary>The other revisions of the same line, deleted ones included, so that no number is used again.</summary>
    private static List<Revision> OthersInLine(SqliteConnection db, SqliteTransaction tx, Revision revision) =>
        [.. Query(db, tx, "SELECT * FROM revisions WHERE device_id = $d AND language = $l AND id <> $id", ReadRevision, ("$d", revision.DeviceId), ("$l", revision.Language), ("$id", revision.Id))
            .Where(r => r.Variant.Equals(revision.Variant, StringComparison.OrdinalIgnoreCase))];

    private static readonly Comparer<Revision> VendorOrder = Comparer<Revision>.Create(CompareVendorVersions);

    /// <summary>
    /// Which of two files the vendor released later. The numbers in the version decide, part by part, so 2.10 is after 2.9. A file that
    /// states no version comes before all that do. Next are the date in the file and the time it was added. GSDML files go by their date
    /// first, because the version there is that of the GSDML language.
    /// </summary>
    internal static int CompareVendorVersions(Revision a, Revision b)
    {
        var order = string.CompareOrdinal(Dated(a), Dated(b));
        if (order == 0) order = CompareNumbers(Numbers(a), Numbers(b));
        if (order == 0) order = string.CompareOrdinal(a.FileDate ?? "", b.FileDate ?? "");
        if (order == 0) order = a.CreatedAt.CompareTo(b.CreatedAt);
        return order != 0 ? order : string.CompareOrdinal(b.Id, a.Id);

        static string Dated(Revision r) => r.FileDate is not null && r.VendorRevision?.Contains(r.FileDate, StringComparison.Ordinal) == true ? r.FileDate : "";
        static List<System.Numerics.BigInteger> Numbers(Revision r) => r.VendorRevision is null || r.VendorRevision.StartsWith(DateLabel, StringComparison.Ordinal) ? []
            : [.. VersionNumber().Matches(r.VendorRevision).Select(m => m.Groups[1].Success ? System.Numerics.BigInteger.Parse("0" + m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber) : System.Numerics.BigInteger.Parse(m.Value))];
        static int CompareNumbers(List<System.Numerics.BigInteger> x, List<System.Numerics.BigInteger> y)
        {
            for (var i = 0; i < Math.Min(x.Count, y.Count); i++) if (x[i].CompareTo(y[i]) is not 0 and var n) return n;
            return x.Count.CompareTo(y.Count);
        }
    }

    internal const string DateLabel = "file of ";
    [System.Text.RegularExpressions.GeneratedRegex("0x([0-9a-f]+)|[0-9]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex VersionNumber();

    private static (int Major, int Minor) NumberOf(Revision r) => (r.CommunityMajor, r.CommunityMinor);

    /// <summary>The version of the vendor's file that this edit goes back to.</summary>
    private static string? FindSource(List<Revision> others, Revision revision)
    {
        // A file that was edited elsewhere and then added need not come from the current one. It may say itself which version it is.
        if (revision.VendorRevision is not null && revision.Id == Identity.ImportedRevisionId(revision.DeviceId, revision.Variant, revision.Language, revision.Sha256)
            && others.FirstOrDefault(r => r.Origin != Origins.Modified && r.VendorRevision == revision.VendorRevision) is { } stated) return stated.SourceVersion;
        var seen = new HashSet<string>();
        for (var id = revision.ParentId; id is not null && seen.Add(id);)
        {
            var parent = others.FirstOrDefault(r => r.Id == id);
            if (parent?.SourceVersion is { } source) return source;
            id = parent?.ParentId;
        }
        return (revision with { Origin = Origins.Vendor }).SourceVersion;
    }

    private static Revision WithNextNumber(SqliteConnection db, SqliteTransaction tx, Revision revision, bool major)
    {
        var others = OthersInLine(db, tx, revision);
        return WithNextNumber(others, revision with { CommunityBase = FindSource(others, revision) }, major);
    }

    private static Revision WithNextNumber(List<Revision> others, Revision revision, bool major)
    {
        var numbers = others.Where(r => r.CommunityMajor > 0 && r.CommunityBase == revision.CommunityBase).Select(NumberOf).ToList();
        var (first, second) = NextNumber(numbers.Count == 0 ? null : numbers.Max(), major);
        return revision with { CommunityMajor = first, CommunityMinor = second };
    }

    /// <summary>
    /// For a revision from elsewhere. It keeps its number, unless another file has it: two people who edit offline both start from the same
    /// one. An app from before these numbers sends none.
    /// </summary>
    private static Revision WithFreeNumber(SqliteConnection db, SqliteTransaction tx, Revision revision)
    {
        if (revision.Origin != Origins.Modified) return revision with { CommunityMajor = 0, CommunityMinor = 0, CommunityBase = null };
        var others = OthersInLine(db, tx, revision);
        var number = NumberOf(revision);
        var valid = number is { Major: >= 1 and < 1_000_000, Minor: >= 0 and < 1_000_000 } && revision.CommunityBase is { Length: > 0 and <= 100 };
        if (valid && !others.Any(r => NumberOf(r) == number && r.CommunityBase == revision.CommunityBase && r.Sha256 != revision.Sha256)) return revision;
        // The same contents may have been given another number on their way here.
        if (others.FirstOrDefault(r => r.CommunityMajor > 0 && r.Sha256 == revision.Sha256 && (!valid || r.CommunityBase == revision.CommunityBase)) is { } same)
            return revision with { CommunityMajor = same.CommunityMajor, CommunityMinor = same.CommunityMinor, CommunityBase = same.CommunityBase };
        // 1.0 is the first number of every file and says nothing about a major change.
        return WithNextNumber(others, valid ? revision : revision with { CommunityBase = FindSource(others, revision) }, valid && number is { Major: > 1, Minor: 0 });
    }

    /// <summary>6 to 7: files that were edited before get their numbers in the order of their dates.</summary>
    private void AddCommunityNumbers(SqliteConnection db, SqliteTransaction tx)
    {
        Execute(db, tx, "ALTER TABLE revisions ADD COLUMN community_major INTEGER NOT NULL DEFAULT 0; ALTER TABLE revisions ADD COLUMN community_minor INTEGER NOT NULL DEFAULT 0; ALTER TABLE revisions ADD COLUMN community_base TEXT");
        foreach (var revision in Query(db, tx, "SELECT * FROM revisions WHERE origin = $o ORDER BY created_at, id", ReadRevision, ("$o", Origins.Modified)))
        {
            var numbered = WithFreeNumber(db, tx, revision);
            // On a server they count as changes, so that every app gets the server's numbers, also one that was updated first.
            Execute(db, tx, $"UPDATE revisions SET community_major = $a, community_minor = $b, community_base = $v{(_isServer ? $", seq = {NextSeq(db, tx)}" : "")} WHERE id = $id",
                ("$a", numbered.CommunityMajor), ("$b", numbered.CommunityMinor), ("$v", numbered.CommunityBase), ("$id", revision.Id));
        }
    }
}
