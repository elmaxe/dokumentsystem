using Dokument.Infrastructure.Audit;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dokument.Worker.Audit;

/// <summary>
/// Looks after the audit log's months (docs/design.md §18) once an hour: makes the next months ahead of time and drops
/// the months past how long the admin keeps the log.
/// </summary>
internal sealed partial class AuditMaintenanceRunner(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<AuditMaintenanceRunner> logger
) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<DokumentDbContext>();
                    var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
                    var now = time.GetUtcNow();
                    await AuditPartitions.EnsureAsync(db, now, stoppingToken);
                    if (
                        (await settings.GetAsync(SettingKeys.Audit, stoppingToken)).KeepMonths is
                        { } keep
                    )
                    {
                        foreach (
                            var month in await AuditPartitions.PruneAsync(
                                db,
                                now,
                                keep,
                                stoppingToken
                            )
                        )
                        {
                            LogDropped(month);
                        }
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogFailed(e);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the audit log's month {Month}")]
    private partial void LogDropped(string month);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Looking after the audit log's months failed"
    )]
    private partial void LogFailed(Exception e);
}
