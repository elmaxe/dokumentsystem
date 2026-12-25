using System.Globalization;
using Dokument.Domain.Audit;
using Dokument.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dokument.Infrastructure.Audit;

/// <summary>
/// Keeps the audit log's monthly partitions (docs/design.md §18): <c>audit_events_2026_12</c> holds December 2026 in
/// UTC. Months are made ahead of time, and months wholly older than the retention are dropped, which is quick however
/// big the log is. A default partition catches anything outside the made months, so a write never fails; its rows move
/// into their month when that month's partition is made.
/// </summary>
public static class AuditPartitions
{
    /// <summary>How many months after the current one are made ahead of time.</summary>
    public const int Ahead = 2;

    /// <summary>One lock for this work, so the server and workers don't make the same month at once.</summary>
    private const long LockKey = 0x6175646974; // "audit"

    /// <summary>The partition's name for the month that holds <paramref name="month"/>.</summary>
    public static string NameOf(DateOnly month) =>
        $"audit_events_{month.Year:0000}_{month.Month:00}";

    /// <summary>Makes the partitions for this month and the next <see cref="Ahead"/> months, if they aren't there.</summary>
    public static async Task<int> EnsureAsync(
        DokumentDbContext db,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var first = MonthOf(now);
        var made = 0;
        for (var i = 0; i <= Ahead; i++)
        {
            if (await MakeAsync(db, first.AddMonths(i), ct))
            {
                made++;
            }
        }

        return made;
    }

    /// <summary>
    /// Drops the months that ended before <paramref name="keepMonths"/> months ago, and removes such old rows from the
    /// default partition. Returns the names of the dropped months.
    /// </summary>
    public static async Task<List<string>> PruneAsync(
        DokumentDbContext db,
        DateTimeOffset now,
        int keepMonths,
        CancellationToken ct
    )
    {
        // The oldest month that still has events inside the limit is kept whole.
        var oldestKept = MonthOf(now.AddMonths(-keepMonths));
        var cutoff = Start(oldestKept);
        var dropped = new List<string>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);
        foreach (var name in await ListAsync(db, ct))
        {
            if (ParseMonth(name) is { } month && month < oldestKept)
            {
                // Names come from the catalog and match audit_events_YYYY_MM, so they are safe to quote.
                var drop = $"DROP TABLE \"{name}\"";
                await db.Database.ExecuteSqlRawAsync(drop, ct);
                dropped.Add(name);
            }
        }

        await db.Database.ExecuteSqlAsync(
            $"DELETE FROM audit_events_default WHERE at < {cutoff}",
            ct
        );
        await tx.CommitAsync(ct);
        return dropped;
    }

    /// <summary>The month partitions there are now, by name.</summary>
    public static async Task<List<string>> ListAsync(DokumentDbContext db, CancellationToken ct) =>
        await db
            .Database.SqlQuery<string>(
                $"""
                SELECT c.relname AS "Value"
                FROM pg_inherits i
                JOIN pg_class c ON c.oid = i.inhrelid
                JOIN pg_class p ON p.oid = i.inhparent
                WHERE p.relname = 'audit_events' AND c.relname <> 'audit_events_default'
                ORDER BY c.relname
                """
            )
            .ToListAsync(ct);

    private static async Task<bool> MakeAsync(
        DokumentDbContext db,
        DateOnly month,
        CancellationToken ct
    )
    {
        var name = NameOf(month);
        var from = Start(month);
        var to = Start(month.AddMonths(1));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);
        if (
            await db
                .Database.SqlQuery<int>(
                    $"SELECT 1 AS \"Value\" FROM pg_class WHERE relname = {name}"
                )
                .AnyAsync(ct)
        )
        {
            return false;
        }

        // Postgres won't make a month while the default partition has rows for it, so they move across.
        await db.Database.ExecuteSqlAsync(
            $"CREATE TEMP TABLE audit_events_moving ON COMMIT DROP AS SELECT * FROM audit_events_default WHERE at >= {from} AND at < {to}",
            ct
        );
        await db.Database.ExecuteSqlAsync(
            $"DELETE FROM audit_events_default WHERE at >= {from} AND at < {to}",
            ct
        );
        // DDL takes no parameters; the name and bounds are made here from a date.
        var create =
            $"CREATE TABLE \"{name}\" PARTITION OF audit_events FOR VALUES FROM ('{Literal(from)}') TO ('{Literal(to)}')";
        await db.Database.ExecuteSqlRawAsync(create, ct);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO audit_events SELECT * FROM audit_events_moving",
            ct
        );
        await tx.CommitAsync(ct);
        return true;
    }

    private static DateOnly MonthOf(DateTimeOffset at)
    {
        var utc = at.UtcDateTime;
        return new DateOnly(utc.Year, utc.Month, 1);
    }

    private static DateTimeOffset Start(DateOnly month) =>
        new(month.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private static string Literal(DateTimeOffset at) =>
        at.ToString("yyyy-MM-dd HH:mm:ss+00", CultureInfo.InvariantCulture);

    private static DateOnly? ParseMonth(string name) =>
        name.Length == "audit_events_0000_00".Length
        && name.StartsWith("audit_events_", StringComparison.Ordinal)
        && int.TryParse(name.AsSpan(13, 4), CultureInfo.InvariantCulture, out var year)
        && int.TryParse(name.AsSpan(18, 2), CultureInfo.InvariantCulture, out var month)
        && month is >= 1 and <= 12
            ? new DateOnly(year, month, 1)
            : null;
}
