using Dokument.Infrastructure.Integrity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dokument.Worker.Integrity;

/// <summary>
/// Runs file checks in the worker (docs/design.md §7): every few seconds it queues the scheduled check when one is due,
/// then runs whatever is queued, including an admin's "Check now". The worker reads originals, which is all a check
/// does.
/// </summary>
internal sealed partial class IntegrityRunner(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<IntegrityRunner> logger
) : BackgroundService
{
    /// <summary>How long "Check now" waits at most before the worker picks it up.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = time.GetUtcNow();
        try
        {
            while (true)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var checks = scope.ServiceProvider.GetRequiredService<IntegrityService>();
                    await checks.QueueDueAsync(started, stoppingToken);
                    if (await checks.ClaimAsync(stoppingToken) is { } check)
                    {
                        await checks.RunAsync(check, stoppingToken);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for file checks to run failed")]
    private partial void LogFailed(Exception e);
}
