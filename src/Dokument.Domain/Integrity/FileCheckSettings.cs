using Dokument.Domain.Backups;

namespace Dokument.Domain.Integrity;

/// <summary>
/// The automatic file checks (docs/design.md §7): a quick one every Sunday and a full one on the first Sunday of the
/// month, in its place, both an hour after the backup time in the backups' time zone, so they don't compete with the
/// dump for the disk. Either can be turned off; admins can still check by hand.
/// </summary>
public sealed record FileCheckSettings(bool Weekly, bool Monthly)
{
    public static readonly FileCheckSettings Default = new(true, true);

    /// <summary>How long after the backup time the checks start.</summary>
    public static readonly TimeSpan AfterBackup = TimeSpan.FromHours(1);

    /// <summary>The latest scheduled check at or before <paramref name="now"/>, at most a week back, and its kind.</summary>
    public (DateTimeOffset At, IntegrityCheckKind Kind)? LatestDue(
        DateTimeOffset now,
        BackupSettings backups
    )
    {
        var zone = backups.Zone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        for (var day = today.AddDays(1); day >= today.AddDays(-8); day = day.AddDays(-1))
        {
            if (Due(day, backups, zone) is { } due && due.At <= now)
            {
                return due;
            }
        }

        return null;
    }

    /// <summary>The next scheduled check after <paramref name="now"/>, for the admin page.</summary>
    public (DateTimeOffset At, IntegrityCheckKind Kind)? NextDue(
        DateTimeOffset now,
        BackupSettings backups
    )
    {
        var zone = backups.Zone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        for (var day = today.AddDays(-1); day <= today.AddDays(40); day = day.AddDays(1))
        {
            if (Due(day, backups, zone) is { } due && due.At > now)
            {
                return due;
            }
        }

        return null;
    }

    private (DateTimeOffset At, IntegrityCheckKind Kind)? Due(
        DateOnly day,
        BackupSettings backups,
        TimeZoneInfo zone
    )
    {
        if (day.DayOfWeek != DayOfWeek.Sunday)
        {
            return null;
        }

        IntegrityCheckKind? kind = (day.Day <= 7 && Monthly, Weekly) switch
        {
            (true, _) => IntegrityCheckKind.Full,
            (false, true) => IntegrityCheckKind.Quick,
            _ => null,
        };
        return kind is { } k
            ? (BackupSettings.ToInstant(day.ToDateTime(backups.At), zone) + AfterBackup, k)
            : null;
    }
}
