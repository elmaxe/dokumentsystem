using Dokument.Domain.Backups;
using Dokument.Domain.Integrity;

namespace Dokument.UnitTests;

public class FileCheckTests
{
    private static readonly BackupSettings Backups = BackupSettings.Default with
    {
        TimeZone = "Europe/Stockholm",
    };

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) =>
        new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void Checks_run_on_sundays_an_hour_after_the_backup_and_the_first_of_the_month_reads_content()
    {
        var both = FileCheckSettings.Default;

        // 6 December 2026 is the first Sunday of the month; 04:00 in Stockholm is 03:00 UTC.
        Assert.Equal(
            (Utc(12, 6, 3), IntegrityCheckKind.Full),
            both.LatestDue(Utc(12, 10, 12), Backups)
        );
        Assert.Equal(
            (Utc(12, 13, 3), IntegrityCheckKind.Quick),
            both.NextDue(Utc(12, 10, 12), Backups)
        );
        Assert.Equal(
            (Utc(12, 13, 3), IntegrityCheckKind.Quick),
            both.LatestDue(Utc(12, 13, 3), Backups)
        );
        Assert.Equal(
            (Utc(11, 29, 3), IntegrityCheckKind.Quick),
            both.LatestDue(Utc(12, 6, 2, 59), Backups)
        );
    }

    [Fact]
    public void Either_check_can_be_turned_off()
    {
        var weeklyOnly = new FileCheckSettings(Weekly: true, Monthly: false);
        Assert.Equal(
            (Utc(12, 6, 3), IntegrityCheckKind.Quick),
            weeklyOnly.LatestDue(Utc(12, 10, 12), Backups)
        );

        // Only monthly: the next one is the first Sunday of January, 3 January 2027.
        var monthlyOnly = new FileCheckSettings(Weekly: false, Monthly: true);
        Assert.Equal(
            (new DateTimeOffset(2027, 1, 3, 3, 0, 0, TimeSpan.Zero), IntegrityCheckKind.Full),
            monthlyOnly.NextDue(Utc(12, 10, 12), Backups)
        );
        Assert.Null(monthlyOnly.LatestDue(Utc(12, 20, 12), Backups));

        var off = new FileCheckSettings(false, false);
        Assert.Null(off.LatestDue(Utc(12, 10, 12), Backups));
        Assert.Null(off.NextDue(Utc(12, 10, 12), Backups));
    }

    [Fact]
    public void A_queued_check_stops_at_once_and_a_running_one_at_its_next_file()
    {
        var queued = IntegrityCheck.Queue(
            IntegrityCheckKind.Quick,
            IntegrityCheckTrigger.Admin,
            Utc(12, 10, 12)
        );
        queued.RequestStop(Utc(12, 10, 13));
        Assert.Equal(IntegrityCheckStatus.Stopped, queued.Status);

        var running = IntegrityCheck.Queue(
            IntegrityCheckKind.Full,
            IntegrityCheckTrigger.Admin,
            Utc(12, 10, 12)
        );
        running.Start(Utc(12, 10, 12), TimeSpan.FromMinutes(10));
        running.RequestStop(Utc(12, 10, 13));
        Assert.Equal(IntegrityCheckStatus.Running, running.Status);
        Assert.True(running.StopRequested);
    }
}
