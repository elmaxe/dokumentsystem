using Dokument.Infrastructure.Exports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dokument.Worker.Exports;

/// <summary>
/// Runs exports in the worker (docs/design.md §7.1): every few seconds it queues the export that follows a finished
/// backup when "after each backup" is on, then runs whatever is queued, including an admin's "Export now". The worker
/// reads originals and writes only into the export folder.
/// </summary>
internal sealed partial class ExportRunner(
    IServiceScopeFactory scopes,
    ILogger<ExportRunner> logger
) : BackgroundService
{
    /// <summary>How long "Export now" waits at most before the worker picks it up.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var exports = scope.ServiceProvider.GetRequiredService<ExportService>();
                    await exports.QueueDueAsync(stoppingToken);
                    if (await exports.ClaimAsync(stoppingToken) is { } export)
                    {
                        await exports.RunAsync(export, stoppingToken);
                        continue;
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogFailed(e);
                }

                await Task.Delay(PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for exports to run failed")]
    private partial void LogFailed(Exception e);
}
