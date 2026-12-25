using System.Globalization;
using Dokument.Domain.Exports;
using Dokument.Infrastructure;
using Dokument.Infrastructure.Exports;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dokument.Host;

/// <summary>
/// <c>dokument export [--user EMAIL] [--to FOLDER] [--versions] [--manifest FILE]</c>: copies people's files out as
/// ordinary folders with the same code as the admin page's export (docs/design.md §7.1), e.g.
/// <c>docker compose exec worker dotnet /app/dokument.dll export --user maria@example.com</c>. With
/// <c>--manifest</c> it reads names from a backup's name manifest instead of the database, so files can be put back
/// when the database is lost. Exits 0 when every file was written, 1 when some couldn't be because their stored copy
/// is missing (each is listed), and 2 when the export couldn't run.
/// </summary>
internal static class ExportCommand
{
    private const string Usage =
        "Usage: dokument export [--user EMAIL] [--to FOLDER] [--versions] [--manifest FILE]";

    public static async Task<int> RunAsync(string[] args)
    {
        string? user = null,
            to = null,
            manifest = null;
        var versions = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--versions":
                    versions = true;
                    break;
                case "--user" when i + 1 < args.Length:
                    user = args[++i];
                    break;
                case "--to" when i + 1 < args.Length:
                    to = args[++i];
                    break;
                case "--manifest" when i + 1 < args.Length:
                    manifest = args[++i];
                    break;
                default:
                    await Console.Error.WriteLineAsync($"Unknown option {args[i]}. {Usage}");
                    return 2;
            }
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder([]);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        if (manifest is not null)
        {
            var storage =
                builder.Configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>()
                ?? new StorageOptions();
            return await FromManifestAsync(
                manifest,
                user,
                versions,
                to ?? NonEmpty(storage.ExportsPath),
                storage.OriginalsPath,
                cancel.Token
            );
        }

        builder.Services.AddInfrastructure(builder.Configuration);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ExportService>();
        var db = scope.ServiceProvider.GetRequiredService<DokumentDbContext>();
        if ((to ?? service.Folder) is not { } folder)
        {
            await Console.Error.WriteLineAsync(
                "There is no export folder. Give one with --to, or set Storage__ExportsPath (EXPORT_LOCATION with the Compose file)."
            );
            return 2;
        }

        Guid? userId = null;
        if (user is not null)
        {
            var person = await db
                .Users.AsNoTracking()
                .Where(u => u.Email == user)
                .Select(u => new { u.Id, u.DisplayName })
                .SingleOrDefaultAsync();
            if (person is null)
            {
                await Console.Error.WriteLineAsync($"Nobody has the email {user}.");
                return 2;
            }

            userId = person.Id;
            Console.WriteLine($"Exporting {person.DisplayName}'s files to {folder}…");
        }
        else
        {
            Console.WriteLine($"Exporting everyone's files to {folder}…");
        }

        var export = await service.RunNowAsync(userId, versions, folder, Progress, cancel.Token);
        ClearProgress();
        if (export.Status == ExportStatus.Failed)
        {
            await Console.Error.WriteLineAsync($"The export couldn't finish: {export.Error}");
            return 2;
        }

        var took = export.FinishedAt - export.StartedAt;
        Console.WriteLine(
            export.Status == ExportStatus.Stopped
                ? $"Stopped after {N(export.FilesDone)} of {N(export.FilesTotal)} files: {N(export.Copied)} copied."
                : $"Done in {took:hh\\:mm\\:ss}: {N(export.FilesDone)} files, {N(export.Copied)} copied, {N(export.FilesDone - export.Copied - export.Skipped)} up to date, {N(export.Removed)} removed."
        );
        return Skipped(export.Skipped, export.SkippedFiles);

        static void Progress(Export e) =>
            ShowProgress(e.FilesDone, e.FilesTotal, e.BytesDone, e.BytesTotal);
    }

    private static async Task<int> FromManifestAsync(
        string manifest,
        string? user,
        bool versions,
        string? to,
        string originals,
        CancellationToken ct
    )
    {
        if (to is null)
        {
            await Console.Error.WriteLineAsync($"Say where to write with --to. {Usage}");
            return 2;
        }

        Dictionary<string, List<ExportItem>> people;
        try
        {
            people = await ManifestReader.ReadAsync(manifest, ct);
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or ExportException
                        or InvalidDataException
                        or ArgumentException
            )
        {
            await Console.Error.WriteLineAsync($"Couldn't read {manifest}: {e.Message}");
            return 2;
        }

        if (user is not null)
        {
            if (!people.TryGetValue(user, out var items))
            {
                await Console.Error.WriteLineAsync($"Nobody in the manifest has the email {user}.");
                return 2;
            }

            people = new() { [user] = items };
        }

        var plans = people
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => (Email: p.Key, Entries: ExportPlan.For(p.Value, versions)))
            .ToList();
        var progress = new ExportProgress
        {
            FilesTotal = plans.Sum(p => p.Entries.Count),
            BytesTotal = plans.Sum(p => p.Entries.Sum(e => e.Item.Size)),
        };
        Console.WriteLine(
            $"Exporting {N(progress.FilesTotal)} files of {N(plans.Count)} {(plans.Count == 1 ? "person" : "people")} from the manifest to {to}…"
        );
        var started = DateTimeOffset.UtcNow;
        var writer = new ExportWriter(
            originals,
            progress,
            () =>
            {
                ShowProgress(
                    progress.Files,
                    progress.FilesTotal,
                    progress.Bytes,
                    progress.BytesTotal
                );
                return Task.FromResult(false);
            },
            TimeProvider.System
        );
        try
        {
            foreach (var (email, entries) in plans)
            {
                await writer.WriteAsync(
                    Path.Combine(to, ExportPlan.Escape(email)),
                    email,
                    entries,
                    ct
                );
            }
        }
        catch (ExportException e)
        {
            ClearProgress();
            await Console.Error.WriteLineAsync($"The export couldn't finish: {e.Message}");
            return 2;
        }
        catch (OperationCanceledException)
        {
            ClearProgress();
            Console.WriteLine(
                $"Stopped after {N(progress.Files)} of {N(progress.FilesTotal)} files: {N(progress.Copied)} copied."
            );
            return Skipped(progress.Skipped.Count, progress.Skipped);
        }

        ClearProgress();
        Console.WriteLine(
            $"Done in {DateTimeOffset.UtcNow - started:hh\\:mm\\:ss}: {N(progress.Files)} files, {N(progress.Copied)} copied, {N(progress.Removed)} removed."
        );
        return Skipped(progress.Skipped.Count, progress.Skipped);
    }

    private static int Skipped(int count, IReadOnlyList<string> files)
    {
        if (count == 0)
        {
            return 0;
        }

        Console.WriteLine();
        Console.WriteLine($"Not exported, because the stored file is missing ({N(count)}):");
        foreach (var file in files)
        {
            Console.WriteLine($"  {file}");
        }

        if (count > files.Count)
        {
            Console.WriteLine($"  and {N(count - files.Count)} more");
        }

        Console.WriteLine("The file check on Admin › Storage says more about missing files.");
        return 1;
    }

    private static void ShowProgress(int files, int filesTotal, long bytes, long bytesTotal)
    {
        if (!Console.IsErrorRedirected)
        {
            Console.Error.Write(
                $"\r  {N(files)} / {N(filesTotal)} files  {Bytes(bytes)} / {Bytes(bytesTotal)}   "
            );
        }
    }

    private static void ClearProgress()
    {
        if (!Console.IsErrorRedirected)
        {
            Console.Error.Write("\r" + new string(' ', 72) + "\r");
        }
    }

    private static string? NonEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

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
