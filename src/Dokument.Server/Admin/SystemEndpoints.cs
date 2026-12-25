using System.Reflection;
using Dokument.Domain.Backups;
using Dokument.Domain.Exports;
using Dokument.Domain.Integrity;
using Dokument.Domain.Jobs;
using Dokument.Infrastructure.Backups;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Dokument.Server.Admin;

/// <summary>
/// The admin System page (docs/design.md §22): how the install is doing at a glance. It only shows status; backups,
/// the file check and the export are managed on the Storage page, and services on the Settings page.
/// </summary>
public static class SystemEndpoints
{
    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder admin)
    {
        admin
            .MapGet("/system", Get)
            .WithName("AdminGetSystem")
            .WithDescription(
                "Versions, the latest backup, file check and export, job counts, sizes, and whether Office previews and virus scanning answer. Machine learning has its own status endpoint."
            );
        return admin;
    }

    private static async Task<Ok<SystemDto>> Get(
        DokumentDbContext db,
        SettingsStore settings,
        OfficeAddress officeAddress,
        ServiceProbe probe,
        BackupService backups,
        CancellationToken ct
    )
    {
        var postgres = await db
            .Database.SqlQuery<string>($"SELECT current_setting('server_version') AS \"Value\"")
            .SingleAsync(ct);
        var extensions = await db
            .Database.SqlQuery<ExtensionDto>(
                $"""SELECT extname AS "Name", extversion AS "Version" FROM pg_extension WHERE extname <> 'plpgsql' ORDER BY extname"""
            )
            .ToListAsync(ct);
        var databaseBytes = await db
            .Database.SqlQuery<long>($"SELECT pg_database_size(current_database()) AS \"Value\"")
            .SingleAsync(ct);

        var backup = await db
            .Backups.AsNoTracking()
            .Where(b => b.FinishedAt != null)
            .OrderByDescending(b => b.FinishedAt)
            .FirstOrDefaultAsync(ct);
        var lastGoodBackup = await db
            .Backups.Where(b => b.Status == BackupStatus.Done)
            .MaxAsync(b => b.FinishedAt, ct);
        var check = await db
            .IntegrityChecks.AsNoTracking()
            .Where(c => c.FinishedAt != null)
            .OrderByDescending(c => c.FinishedAt)
            .FirstOrDefaultAsync(ct);
        var export = await db
            .Exports.AsNoTracking()
            .Where(e => e.FinishedAt != null)
            .OrderByDescending(e => e.FinishedAt)
            .FirstOrDefaultAsync(ct);
        var jobs = await db
            .Jobs.GroupBy(j => j.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count, ct);

        var office = (await officeAddress.GetAsync(settings, ct)).GotenbergUrl;
        var scanner = (await settings.GetAsync(SettingKeys.Scanner, ct)).Address;
        var officeProbe = office is null ? null : probe.CheckGotenbergAsync(office, ct);
        var scannerProbe = scanner is null ? null : probe.CheckClamdAsync(scanner, ct);

        return TypedResults.Ok(
            new SystemDto(
                typeof(SystemEndpoints)
                    .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion
                    ?? "dev",
                postgres,
                extensions,
                await db.Blobs.SumAsync(b => (long?)b.Size, ct) ?? 0,
                databaseBytes,
                BackupsBytes(backups.Folder),
                backup is null ? null : Latest(backup.FinishedAt!.Value, backup.Status, 0, 0),
                lastGoodBackup,
                check is null
                    ? null
                    : Latest(
                        check.FinishedAt!.Value,
                        check.Status,
                        check.Missing + check.Changed,
                        check.ExtraFiles
                    ),
                export is null
                    ? null
                    : Latest(
                        export.FinishedAt!.Value,
                        export.Status,
                        export.Skipped,
                        export.FilesDone
                    ),
                jobs.GetValueOrDefault(JobStatus.Running),
                jobs.GetValueOrDefault(JobStatus.Queued),
                jobs.GetValueOrDefault(JobStatus.Failed),
                office is null ? null : new ServiceStatusDto(office.Value, await officeProbe!),
                scanner is null
                    ? null
                    : new ServiceStatusDto(scanner.ToString(), await scannerProbe!)
            )
        );
    }

    private static LatestDto Latest<T>(DateTimeOffset at, T status, int problems, int count)
        where T : struct, Enum => new(at, status.ToString().ToLowerInvariant(), problems, count);

    /// <summary>The size of the backups folder, or null when it can't be read.</summary>
    private static long? BackupsBytes(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? new DirectoryInfo(folder).EnumerateFiles().Sum(f => f.Length)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

public sealed record ExtensionDto(string Name, string Version);

/// <param name="Status">The run's status, e.g. done or failed.</param>
/// <param name="Problems">For a file check, missing and changed files; for an export, files it skipped.</param>
/// <param name="Count">For a file check, extra files; for an export, the files it went through.</param>
public sealed record LatestDto(DateTimeOffset At, string Status, int Problems, int Count);

public sealed record ServiceStatusDto(string Address, ProbeResult Probe);

/// <param name="Version">This build of Dokumentsystem.</param>
/// <param name="StoredBytes">Everyone's stored files, each person's copy counted once.</param>
/// <param name="BackupsBytes">What the backups folder holds, when the server can read it.</param>
/// <param name="LastBackup">The latest backup that finished, good or not.</param>
/// <param name="LastGoodBackupAt">When the latest successful backup finished.</param>
/// <param name="Office">Office previews (Gotenberg), when set up.</param>
/// <param name="Scanner">Virus scanning (ClamAV), when set up.</param>
public sealed record SystemDto(
    string Version,
    string PostgresVersion,
    List<ExtensionDto> Extensions,
    long StoredBytes,
    long DatabaseBytes,
    long? BackupsBytes,
    LatestDto? LastBackup,
    DateTimeOffset? LastGoodBackupAt,
    LatestDto? LastFileCheck,
    LatestDto? LastExport,
    int JobsRunning,
    int JobsWaiting,
    int JobsFailed,
    ServiceStatusDto? Office,
    ServiceStatusDto? Scanner
);
