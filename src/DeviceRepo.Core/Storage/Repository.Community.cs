using Microsoft.Data.Sqlite;

namespace DeviceRepo.Core.Storage;

/// <summary>
/// Community numbers, such as 1.0, for files that were edited here. Each line counts by itself and never gives a number to two different
/// contents. A revision that brings back earlier contents carries their number.
/// </summary>
public sealed partial class Repository
{
    /// <summary>Other edited files of the same line, deleted ones included, so that no number is used again.</summary>
    private static List<Revision> Numbered(SqliteConnection db, SqliteTransaction tx, Revision revision) =>
        [.. Query(db, tx, "SELECT * FROM revisions WHERE device_id = $d AND language = $l AND community_major > 0 AND id <> $id", ReadRevision, ("$d", revision.DeviceId), ("$l", revision.Language), ("$id", revision.Id))
            .Where(r => r.Variant.Equals(revision.Variant, StringComparison.OrdinalIgnoreCase))];

    private static (int Major, int Minor) NumberOf(Revision r) => (r.CommunityMajor, r.CommunityMinor);

    private static Revision WithNextNumber(SqliteConnection db, SqliteTransaction tx, Revision revision, bool major) => WithNextNumber(Numbered(db, tx, revision), revision, major);

    private static Revision WithNextNumber(List<Revision> others, Revision revision, bool major)
    {
        var (first, second) = NextNumber(others.Count == 0 ? null : others.Max(NumberOf), major);
        return revision with { CommunityMajor = first, CommunityMinor = second };
    }

    /// <summary>
    /// For a revision from elsewhere. It keeps its number, unless another file has it: two people who edit offline both start from the same
    /// one. An app from before these numbers sends none.
    /// </summary>
    private static Revision WithFreeNumber(SqliteConnection db, SqliteTransaction tx, Revision revision)
    {
        if (revision.Origin != Origins.Modified) return revision with { CommunityMajor = 0, CommunityMinor = 0 };
        var others = Numbered(db, tx, revision);
        var number = NumberOf(revision);
        var valid = number is { Major: >= 1 and < 1_000_000, Minor: >= 0 and < 1_000_000 };
        if (valid && !others.Any(r => NumberOf(r) == number && r.Sha256 != revision.Sha256)) return revision;
        // The same contents may have been given another number on their way here.
        if (others.FirstOrDefault(r => r.Sha256 == revision.Sha256) is { } same) return revision with { CommunityMajor = same.CommunityMajor, CommunityMinor = same.CommunityMinor };
        // 1.0 is the first number of every file and says nothing about a major change.
        return WithNextNumber(others, revision, valid && number is { Major: > 1, Minor: 0 });
    }

    /// <summary>6 to 7: files that were edited before get their numbers in the order of their dates.</summary>
    private void AddCommunityNumbers(SqliteConnection db, SqliteTransaction tx)
    {
        Execute(db, tx, "ALTER TABLE revisions ADD COLUMN community_major INTEGER NOT NULL DEFAULT 0; ALTER TABLE revisions ADD COLUMN community_minor INTEGER NOT NULL DEFAULT 0");
        foreach (var revision in Query(db, tx, "SELECT * FROM revisions WHERE origin = $o ORDER BY created_at, id", ReadRevision, ("$o", Origins.Modified)))
        {
            var numbered = WithFreeNumber(db, tx, revision);
            // On a server they count as changes, so that every app gets the server's numbers, also one that was updated first.
            Execute(db, tx, $"UPDATE revisions SET community_major = $a, community_minor = $b{(_isServer ? $", seq = {NextSeq(db, tx)}" : "")} WHERE id = $id", ("$a", numbered.CommunityMajor), ("$b", numbered.CommunityMinor), ("$id", revision.Id));
        }
    }
}
