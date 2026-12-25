using System.Globalization;
using Dokument.Domain.Integrity;
using Dokument.Infrastructure;
using Dokument.Infrastructure.Integrity;
using Dokument.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dokument.Host;

/// <summary>
/// <c>dokument integrity-check [--content]</c>: runs the file check now, with the same code as the worker's scheduled
/// checks (docs/design.md §7), e.g. after restoring a backup:
/// <c>docker compose exec worker dotnet /app/dokument.dll integrity-check</c>. Without <c>--content</c> it makes sure
/// every file is there at the right size; with it, it also reads every file. Prints what it found and exits 0 when
/// nothing is missing or changed, 1 when something is, and 2 when it couldn't run. The admin Storage page lists it
/// too, and is where extra files are removed.
/// </summary>
internal static class IntegrityCheckCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var unknown = args.Where(a => a is not "--content").ToList();
        if (unknown.Count > 0)
        {
            await Console.Error.WriteLineAsync(
                $"Unknown option {unknown[0]}. Usage: dokument integrity-check [--content]"
            );
            return 2;
        }

        var kind = args.Contains("--content") ? IntegrityCheckKind.Full : IntegrityCheckKind.Quick;
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder([]);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddInfrastructure(builder.Configuration);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IntegrityService>();
        var db = scope.ServiceProvider.GetRequiredService<DokumentDbContext>();
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        Console.WriteLine(
            kind == IntegrityCheckKind.Full
                ? "Checking every stored file and reading its content…"
                : "Checking that every stored file is there at the right size…"
        );
        var check = await service.RunNowAsync(kind, Progress, cancel.Token);
        if (!Console.IsErrorRedirected)
        {
            Console.Error.Write("\r" + new string(' ', 72) + "\r");
        }

        if (check.Status == IntegrityCheckStatus.Failed)
        {
            await Console.Error.WriteLineAsync($"The check couldn't run: {check.Error}");
            return 2;
        }

        var took = check.FinishedAt - check.StartedAt;
        Console.WriteLine(
            check.Status == IntegrityCheckStatus.Stopped
                ? $"Stopped after {N(check.FilesChecked)} of {N(check.FilesTotal)} files."
                : $"Checked {N(check.FilesChecked)} files in {took:hh\\:mm\\:ss}."
        );

        var problems = await db
            .IntegrityProblems.AsNoTracking()
            .Where(p => p.CheckId == check.Id && p.Kind != IntegrityProblemKind.Extra)
            .OrderBy(p => p.Kind)
            .ThenBy(p => p.Path)
            .ToListAsync();
        var affected = await service.AffectedAsync(problems, CancellationToken.None);
        foreach (
            var group in problems
                .GroupBy(p => p.Kind)
                .OrderBy(g => g.Key != IntegrityProblemKind.Missing)
        )
        {
            Console.WriteLine();
            Console.WriteLine(
                group.Key == IntegrityProblemKind.Missing
                    ? $"Missing ({N(check.Missing)})"
                    : $"Content changed ({N(check.Changed)})"
            );
            foreach (var problem in group)
            {
                var blob = affected.GetValueOrDefault(problem.Id);
                var files = blob?.Files ?? [];
                var first = files.FirstOrDefault();
                var name = first is null
                    ? "(no file uses it any more)"
                    : string.Join('/', [.. first.Folders, first.Name])
                        + (first.Current ? "" : $" (version {first.Version})")
                        + (first.Trashed ? " (in the trash)" : "")
                        + (files.Count > 1 ? $" and {files.Count - 1} more" : "");
                Console.WriteLine($"  {blob?.OwnerEmail ?? "?"}   {name}");
                Console.WriteLine($"      {problem.Path}   {Bytes(problem.Size)}");
            }
        }

        if (check.ExtraFiles > 0)
        {
            Console.WriteLine();
            Console.WriteLine(
                $"Extra files on the disk ({N(check.ExtraFiles)}, {Bytes(check.ExtraBytes)}): not removed. Remove them on Admin › Storage."
            );
        }

        if (check.CountsFixed > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"Fixed {N(check.CountsFixed)} wrong counts in the database.");
        }

        Console.WriteLine();
        Console.WriteLine("The result is also on Admin › Storage.");
        return check.FoundProblems ? 1 : 0;

        static void Progress(IntegrityCheck c)
        {
            if (Console.IsErrorRedirected)
            {
                return;
            }

            var left = c.BytesTotal > 0 ? $"  {Bytes(c.BytesChecked)} / {Bytes(c.BytesTotal)}" : "";
            Console.Error.Write($"\r  {N(c.FilesChecked)} / {N(c.FilesTotal)} files{left}   ");
        }
    }

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static string Bytes(long bytes) =>
        bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
            < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
            < 1024L * 1024 * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.#} GB",
            _ => $"{bytes / 1024.0 / 1024 / 1024 / 1024:0.#} TB",
        };
}
