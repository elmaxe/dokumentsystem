using Dokument.Domain.Exports;
using Dokument.Infrastructure.Exports;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Settings;
using Dokument.Server.Files;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Dokument.Server.Admin;

/// <summary>
/// The export on the admin Storage page (docs/design.md §7.1): the export folder, "Export now" and Stop, "after each
/// backup", and the recent exports. The worker does the exporting.
/// </summary>
public static class ExportEndpoints
{
    /// <summary>How many exports the page lists.</summary>
    private const int Listed = 20;

    public static RouteGroupBuilder MapExportEndpoints(this RouteGroupBuilder admin)
    {
        admin
            .MapGet("/export", Get)
            .WithName("AdminGetExport")
            .WithDescription(
                "The export folder and its free space, whether to export after each backup, and the recent exports."
            );
        admin
            .MapPut("/settings/export", PutSettings)
            .WithName("AdminPutExportSettings")
            .WithDescription(
                "Turns exporting everyone's current files after each backup on or off."
            );
        admin
            .MapPost("/export", ExportNow)
            .WithName("AdminExportNow")
            .WithDescription(
                "Queues an export of one person's files or everyone's; the worker starts it within seconds. 409 when there is no export folder or an export is already queued or running."
            );
        admin
            .MapPost("/export/stop", Stop)
            .WithName("AdminStopExport")
            .WithDescription("Stops the queued or running export. 404 when there is none.");
        return admin;
    }

    private static async Task<Ok<ExportDto>> Get(
        DokumentDbContext db,
        SettingsStore settings,
        ExportService service,
        CancellationToken ct
    )
    {
        var current = await db
            .FileVersions.Join(db.Nodes, v => v.NodeId, n => n.Id, (v, n) => new { v, n })
            .Where(x => x.n.TrashedAt == null && x.n.CurrentVersionId == x.v.Id)
            .SumAsync(x => (long?)x.v.Size, ct);
        var latest = await db
            .Exports.Where(e => e.Status == ExportStatus.Done)
            .OrderByDescending(e => e.FinishedAt)
            .Select(e => (long?)e.BytesTotal)
            .FirstOrDefaultAsync(ct);
        return TypedResults.Ok(
            new ExportDto(
                new ExportSettingsDto(
                    (await settings.GetAsync(SettingKeys.Export, ct)).AfterBackup
                ),
                service.Folder,
                service.Folder is { } folder && Directory.Exists(folder),
                service.FreeBytes(),
                await db.Users.CountAsync(ct),
                current ?? 0,
                latest,
                await ListAsync(db, db.Exports.OrderByDescending(e => e.QueuedAt), ct)
            )
        );
    }

    private static async Task<Ok<ExportSettingsDto>> PutSettings(
        ExportSettingsDto request,
        HttpContext context,
        SettingsStore settings,
        CancellationToken ct
    )
    {
        await settings.SetAsync(
            SettingKeys.Export,
            new ExportSettings(request.AfterBackup),
            context.Actor(),
            ct
        );
        return TypedResults.Ok(request);
    }

    private static async Task<Results<Accepted<ExportRunDto>, NotFound, Conflict>> ExportNow(
        ExportRequest request,
        HttpContext context,
        ExportService service,
        DokumentDbContext db,
        CancellationToken ct
    )
    {
        if (request.UserId is { } userId && !await db.Users.AnyAsync(u => u.Id == userId, ct))
        {
            return TypedResults.NotFound();
        }

        if (
            await service.RequestAsync(
                request.UserId,
                request.IncludeVersions,
                context.Actor().UserId,
                ct
            )
            is not { } export
        )
        {
            return TypedResults.Conflict();
        }

        return TypedResults.Accepted(
            (string?)null,
            (await ListAsync(db, db.Exports.Where(e => e.Id == export.Id), ct)).Single()
        );
    }

    private static async Task<Results<NoContent, NotFound>> Stop(
        DokumentDbContext db,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var active = await db
            .Exports.Where(e => e.Status == ExportStatus.Queued || e.Status == ExportStatus.Running)
            .ToListAsync(ct);
        if (active.Count == 0)
        {
            return TypedResults.NotFound();
        }

        foreach (var export in active)
        {
            export.RequestStop(time.GetUtcNow());
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<List<ExportRunDto>> ListAsync(
        DokumentDbContext db,
        IQueryable<Export> query,
        CancellationToken ct
    )
    {
        var rows = await query
            .Take(Listed)
            .GroupJoin(db.Users, e => e.RequestedBy, u => u.Id, (e, users) => new { e, users })
            .SelectMany(
                x => x.users.DefaultIfEmpty(),
                (x, u) => new { Export = x.e, RequestedBy = u == null ? null : u.DisplayName }
            )
            .GroupJoin(
                db.Users,
                x => x.Export.UserId,
                u => u.Id,
                (x, users) =>
                    new
                    {
                        x.Export,
                        x.RequestedBy,
                        users,
                    }
            )
            .SelectMany(
                x => x.users.DefaultIfEmpty(),
                (x, u) =>
                    new
                    {
                        x.Export,
                        x.RequestedBy,
                        Name = u == null ? null : u.DisplayName,
                        Email = u == null ? null : u.Email,
                    }
            )
            .AsNoTracking()
            .ToListAsync(ct);
        return rows.Select(r => new ExportRunDto(
                r.Export.Id,
                r.Export.Status,
                r.Export.Trigger,
                r.RequestedBy,
                r.Export.UserId,
                r.Name,
                r.Email,
                r.Export.IncludeVersions,
                r.Export.Folder,
                r.Export.QueuedAt,
                r.Export.StartedAt,
                r.Export.FinishedAt,
                r.Export.StopRequested,
                r.Export.FilesTotal,
                r.Export.FilesDone,
                r.Export.BytesTotal,
                r.Export.BytesDone,
                r.Export.Copied,
                r.Export.Removed,
                r.Export.Skipped,
                r.Export.SkippedFiles,
                r.Export.Error
            ))
            .OrderByDescending(e => e.QueuedAt)
            .ToList();
    }
}

public sealed record ExportSettingsDto(bool AfterBackup);

/// <param name="UserId">Whose files; leave out for everyone's.</param>
/// <param name="IncludeVersions">Also old versions, in a <c>.versions</c> folder beside each file.</param>
public sealed record ExportRequest(Guid? UserId, bool IncludeVersions);

/// <param name="Folder">The export folder inside the containers; null when none was given.</param>
/// <param name="FolderExists">Whether the server can see that folder.</param>
/// <param name="FreeBytes">Free space on the disk the folder is on, when the server can tell.</param>
/// <param name="People">How many people there are.</param>
/// <param name="CurrentBytes">The size of everyone's current files outside the trash: about what an export takes.</param>
/// <param name="LastExportBytes">The size of the latest finished export.</param>
/// <param name="Exports">The newest first, at most 20, the queued or running one included.</param>
public sealed record ExportDto(
    ExportSettingsDto Settings,
    string? Folder,
    bool FolderExists,
    long? FreeBytes,
    int People,
    long CurrentBytes,
    long? LastExportBytes,
    List<ExportRunDto> Exports
);

/// <param name="RequestedBy">The admin who asked for it.</param>
/// <param name="UserId">Whose files; null for everyone's.</param>
/// <param name="StopRequested">Stop was pressed; the worker stops at its next file.</param>
/// <param name="Copied">Files written; the rest were already up to date.</param>
/// <param name="Removed">Files an earlier export wrote that are gone from the app.</param>
/// <param name="Skipped">Files whose stored copy is missing.</param>
/// <param name="SkippedFiles">The first 20 of those, as the person's folder and the file's path in it.</param>
/// <param name="Error">Why it stopped, naming the file (English).</param>
public sealed record ExportRunDto(
    Guid Id,
    ExportStatus Status,
    ExportTrigger Trigger,
    string? RequestedBy,
    Guid? UserId,
    string? UserName,
    string? UserEmail,
    bool IncludeVersions,
    string Folder,
    DateTimeOffset QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    bool StopRequested,
    int FilesTotal,
    int FilesDone,
    long BytesTotal,
    long BytesDone,
    int Copied,
    int Removed,
    int Skipped,
    List<string> SkippedFiles,
    string? Error
);
