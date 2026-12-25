using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Dokument.Domain.Audit;
using Dokument.Domain.Files;
using Dokument.Domain.Integrity;
using Dokument.Infrastructure.Files;
using Dokument.Infrastructure.Integrity;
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
/// The file check on the admin Storage page (docs/design.md §7): the automatic checks, "Check now" and Stop, what the
/// latest check found with the people's files it affects, and removing extra files.
/// </summary>
public static class FileCheckEndpoints
{
    /// <summary>How many checks the page lists.</summary>
    private const int Listed = 20;

    /// <summary>How many problems of each kind the page shows; the CSV has them all.</summary>
    private const int Shown = 100;

    public static RouteGroupBuilder MapFileCheckEndpoints(this RouteGroupBuilder admin)
    {
        admin
            .MapGet("/file-check", Get)
            .WithName("AdminGetFileCheck")
            .WithDescription(
                "The automatic checks, the running check if any, the latest check's findings and the recent checks."
            );
        admin
            .MapPut("/settings/file-check", PutSettings)
            .WithName("AdminPutFileCheckSettings")
            .WithDescription("Turns the weekly and monthly checks on or off.");
        admin
            .MapPost("/file-check", CheckNow)
            .WithName("AdminCheckFilesNow")
            .WithDescription(
                "Queues a check; the worker starts it within seconds. 409 when one is already queued or running."
            );
        admin
            .MapPost("/file-check/stop", Stop)
            .WithName("AdminStopFileCheck")
            .WithDescription("Stops the queued or running check. 404 when there is none.");
        admin
            .MapPost("/file-check/{id:guid}/dismiss", Dismiss)
            .WithName("AdminDismissFileCheck")
            .WithDescription("Hides the banner about what this check found.");
        admin
            .MapPost("/file-check/{id:guid}/remove-extra", RemoveExtra)
            .WithName("AdminRemoveExtraFiles")
            .WithDescription(
                "Deletes the extra files this check found that are still extra and at least a day old. Only for the latest finished check."
            );
        admin
            .MapGet("/file-check/{id:guid}/problems.csv", Csv)
            .WithName("AdminFileCheckCsv")
            .WithDescription("Everything this check found, as CSV.");
        return admin;
    }

    private static async Task<Ok<FileCheckDto>> Get(
        DokumentDbContext db,
        SettingsStore settings,
        IntegrityService service,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var schedule = await settings.GetAsync(SettingKeys.FileCheck, ct);
        var backups = await settings.GetAsync(SettingKeys.Backups, ct);
        var recent = await ListAsync(db, db.IntegrityChecks.OrderByDescending(c => c.QueuedAt), ct);
        var latest = recent.FirstOrDefault(c => c.FinishedAt is not null);
        var lastFull = await db
            .IntegrityChecks.Where(c =>
                c.Kind == IntegrityCheckKind.Full && c.Status == IntegrityCheckStatus.Done
            )
            .MaxAsync(c => c.FinishedAt, ct);
        var next = schedule.NextDue(time.GetUtcNow(), backups);
        return TypedResults.Ok(
            new FileCheckDto(
                new FileCheckSettingsDto(schedule.Weekly, schedule.Monthly),
                next?.At,
                next?.Kind,
                await db.Blobs.CountAsync(ct),
                lastFull,
                latest is null ? null : await ReportAsync(db, service, latest, ct),
                recent
            )
        );
    }

    private static async Task<Ok<FileCheckSettingsDto>> PutSettings(
        FileCheckSettingsDto request,
        HttpContext context,
        SettingsStore settings,
        CancellationToken ct
    )
    {
        await settings.SetAsync(
            SettingKeys.FileCheck,
            new FileCheckSettings(request.Weekly, request.Monthly),
            context.Actor(),
            ct
        );
        return TypedResults.Ok(request);
    }

    private static async Task<Results<Accepted<FileCheckRunDto>, Conflict>> CheckNow(
        CheckFilesRequest request,
        HttpContext context,
        IntegrityService service,
        AuditLog audit,
        DokumentDbContext db,
        CancellationToken ct
    )
    {
        var actor = context.Actor();
        if (await service.RequestAsync(request.Kind, actor.UserId, ct) is not { } check)
        {
            return TypedResults.Conflict();
        }

        audit.Add(
            actor,
            AuditActions.FileCheckRequest,
            details: new JsonObject
            {
                ["check"] = check.Id,
                ["kind"] = check.Kind.ToString().ToLowerInvariant(),
            }
        );
        await db.SaveChangesAsync(ct);
        return TypedResults.Accepted(
            (string?)null,
            (await ListAsync(db, db.IntegrityChecks.Where(c => c.Id == check.Id), ct)).Single()
        );
    }

    private static async Task<Results<NoContent, NotFound>> Stop(
        DokumentDbContext db,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var active = await db
            .IntegrityChecks.Where(c =>
                c.Status == IntegrityCheckStatus.Queued || c.Status == IntegrityCheckStatus.Running
            )
            .ToListAsync(ct);
        if (active.Count == 0)
        {
            return TypedResults.NotFound();
        }

        foreach (var check in active)
        {
            check.RequestStop(time.GetUtcNow());
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> Dismiss(
        Guid id,
        DokumentDbContext db,
        CancellationToken ct
    )
    {
        var check = await db.IntegrityChecks.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (check is null)
        {
            return TypedResults.NotFound();
        }

        check.Dismiss();
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<RemovedExtraDto>, NotFound, Conflict>> RemoveExtra(
        Guid id,
        HttpContext context,
        DokumentDbContext db,
        IntegrityService service,
        AuditLog audit,
        CancellationToken ct
    )
    {
        var check = await db.IntegrityChecks.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (check is null)
        {
            return TypedResults.NotFound();
        }

        var latest = await db
            .IntegrityChecks.Where(c => c.FinishedAt != null)
            .OrderByDescending(c => c.FinishedAt)
            .Select(c => c.Id)
            .FirstOrDefaultAsync(ct);
        if (latest != id || check.ExtraFiles == 0 || check.ExtraRemovedAt is not null)
        {
            return TypedResults.Conflict();
        }

        var actor = context.Actor();
        var (files, bytes) = await service.RemoveExtraAsync(check, actor.UserId, ct);
        audit.Add(
            actor,
            AuditActions.FileCheckRemoveExtra,
            details: new JsonObject
            {
                ["check"] = check.Id,
                ["files"] = files,
                ["bytes"] = bytes,
            }
        );
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new RemovedExtraDto(files, bytes));
    }

    private static async Task<Results<FileContentHttpResult, NotFound>> Csv(
        Guid id,
        DokumentDbContext db,
        IntegrityService service,
        CancellationToken ct
    )
    {
        if (!await db.IntegrityChecks.AnyAsync(c => c.Id == id, ct))
        {
            return TypedResults.NotFound();
        }

        var problems = await db
            .IntegrityProblems.AsNoTracking()
            .Where(p => p.CheckId == id)
            .OrderBy(p => p.Kind)
            .ThenBy(p => p.Path)
            .ToListAsync(ct);
        var files = await service.AffectedAsync(problems, ct);
        var csv = new StringBuilder(
            "problem,owner,file,version,current,trashed,size,size_on_disk,path\n"
        );
        foreach (var p in problems)
        {
            var kind = p.Kind.ToString().ToLowerInvariant();
            var affected = files.GetValueOrDefault(p.Id);
            if (affected is null or { Files.Count: 0 })
            {
                csv.AppendJoin(
                        ',',
                        kind,
                        Cell(affected?.OwnerEmail),
                        "",
                        "",
                        "",
                        "",
                        p.Size,
                        p.ActualSize,
                        Cell(p.Path)
                    )
                    .Append('\n');
                continue;
            }

            foreach (var f in affected.Files)
            {
                csv.AppendJoin(
                        ',',
                        kind,
                        Cell(affected.OwnerEmail),
                        Cell(string.Join('/', [.. f.Folders, f.Name])),
                        f.Version,
                        f.Current ? "yes" : "no",
                        f.Trashed ? "yes" : "no",
                        p.Size,
                        p.ActualSize,
                        Cell(p.Path)
                    )
                    .Append('\n');
            }
        }

        return TypedResults.File(
            Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(),
            "text/csv",
            $"file-check-{id:N}.csv"
        );
    }

    /// <summary>Quotes a CSV cell, and keeps a spreadsheet from reading it as a formula.</summary>
    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var safe = value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }

    private static async Task<FileCheckReportDto> ReportAsync(
        DokumentDbContext db,
        IntegrityService service,
        FileCheckRunDto check,
        CancellationToken ct
    )
    {
        var damaged = await db
            .IntegrityProblems.AsNoTracking()
            .Where(p => p.CheckId == check.Id && p.Kind != IntegrityProblemKind.Extra)
            .OrderBy(p => p.Kind)
            .ThenBy(p => p.Path)
            .Take(Shown)
            .ToListAsync(ct);
        var extra = await db
            .IntegrityProblems.AsNoTracking()
            .Where(p => p.CheckId == check.Id && p.Kind == IntegrityProblemKind.Extra)
            .OrderBy(p => p.Path)
            .Take(Shown)
            .Select(p => new ExtraFileDto(p.Path, p.Size, p.ModifiedAt))
            .ToListAsync(ct);
        var affected = await service.AffectedAsync(damaged, ct);
        return new FileCheckReportDto(
            check,
            damaged
                .Select(p => new DamagedFileDto(
                    p.Kind,
                    p.Path,
                    p.Size,
                    p.ActualSize,
                    affected.GetValueOrDefault(p.Id)?.OwnerName,
                    affected.GetValueOrDefault(p.Id)?.OwnerEmail,
                    affected
                        .GetValueOrDefault(p.Id)
                        ?.Files.Select(f => new AffectedFileDto(
                            f.NodeId,
                            f.Folders,
                            f.Name,
                            f.Version,
                            f.Current,
                            f.Trashed
                        ))
                        .ToList()
                        ?? []
                ))
                .ToList(),
            extra
        );
    }

    private static async Task<List<FileCheckRunDto>> ListAsync(
        DokumentDbContext db,
        IQueryable<IntegrityCheck> query,
        CancellationToken ct
    )
    {
        var rows = await query
            .Take(Listed)
            .GroupJoin(db.Users, c => c.RequestedBy, u => u.Id, (c, users) => new { c, users })
            .SelectMany(
                x => x.users.DefaultIfEmpty(),
                (x, u) => new { Check = x.c, Name = u == null ? null : u.DisplayName }
            )
            .GroupJoin(
                db.Users,
                x => x.Check.ExtraRemovedBy,
                u => u.Id,
                (x, users) =>
                    new
                    {
                        x.Check,
                        x.Name,
                        users,
                    }
            )
            .SelectMany(
                x => x.users.DefaultIfEmpty(),
                (x, u) =>
                    new
                    {
                        x.Check,
                        x.Name,
                        RemovedBy = u == null ? null : u.DisplayName,
                    }
            )
            .AsNoTracking()
            .ToListAsync(ct);
        return rows.Select(r => Dto(r.Check, r.Name, r.RemovedBy))
            .OrderByDescending(c => c.QueuedAt)
            .ToList();
    }

    internal static FileCheckRunDto Dto(
        IntegrityCheck c,
        string? requestedBy,
        string? extraRemovedBy
    ) =>
        new(
            c.Id,
            c.Kind,
            c.Status,
            c.Trigger,
            requestedBy,
            c.QueuedAt,
            c.StartedAt,
            c.FinishedAt,
            c.StopRequested,
            c.FilesTotal,
            c.FilesChecked,
            c.BytesTotal,
            c.BytesChecked,
            c.Missing,
            c.Changed,
            c.ExtraFiles,
            c.ExtraBytes,
            c.CountsFixed,
            extraRemovedBy,
            c.ExtraRemovedAt,
            c.Error,
            c.Dismissed
        );
}

public sealed record FileCheckSettingsDto(bool Weekly, bool Monthly);

public sealed record CheckFilesRequest(IntegrityCheckKind Kind);

/// <param name="NextAt">When the next automatic check starts; null when both are off.</param>
/// <param name="NextKind">Whether that one reads content (full) or not (quick).</param>
/// <param name="StoredFiles">How many stored files there are now, each person's copy counted.</param>
/// <param name="LastFullAt">When a full check last finished, so the page can say when content was last read.</param>
/// <param name="Latest">What the latest finished check found.</param>
/// <param name="Checks">The newest first, at most 20, the queued or running one included.</param>
public sealed record FileCheckDto(
    FileCheckSettingsDto Settings,
    DateTimeOffset? NextAt,
    IntegrityCheckKind? NextKind,
    int StoredFiles,
    DateTimeOffset? LastFullAt,
    FileCheckReportDto? Latest,
    List<FileCheckRunDto> Checks
);

/// <param name="StopRequested">Stop was pressed; the worker stops at its next file.</param>
/// <param name="Missing">Stored files that aren't on the disk.</param>
/// <param name="Changed">Stored files whose size or content isn't what was uploaded.</param>
/// <param name="ExtraFiles">Files on the disk that belong to no file in the library.</param>
/// <param name="CountsFixed">Wrong reference counts that were counted again.</param>
/// <param name="ExtraRemovedBy">The admin who removed this check's extra files.</param>
/// <param name="Error">Why it couldn't run, for a failed check (English).</param>
public sealed record FileCheckRunDto(
    Guid Id,
    IntegrityCheckKind Kind,
    IntegrityCheckStatus Status,
    IntegrityCheckTrigger Trigger,
    string? RequestedBy,
    DateTimeOffset QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    bool StopRequested,
    int FilesTotal,
    int FilesChecked,
    long BytesTotal,
    long BytesChecked,
    int Missing,
    int Changed,
    int ExtraFiles,
    long ExtraBytes,
    int CountsFixed,
    string? ExtraRemovedBy,
    DateTimeOffset? ExtraRemovedAt,
    string? Error,
    bool Dismissed
);

/// <param name="Damaged">Missing and changed files, at most 100; the CSV has them all.</param>
/// <param name="Extra">Extra files, at most 100.</param>
public sealed record FileCheckReportDto(
    FileCheckRunDto Check,
    List<DamagedFileDto> Damaged,
    List<ExtraFileDto> Extra
);

/// <param name="Path">Where the file is or should be, under the originals folder.</param>
/// <param name="Size">The size recorded at upload.</param>
/// <param name="ActualSize">The size on the disk, when it differs.</param>
/// <param name="Files">The owner's files and versions with these bytes; none if they were deleted since.</param>
public sealed record DamagedFileDto(
    IntegrityProblemKind Kind,
    string Path,
    long Size,
    long? ActualSize,
    string? OwnerName,
    string? OwnerEmail,
    List<AffectedFileDto> Files
);

/// <param name="Folders">The folders above it in the owner's My files, top first.</param>
public sealed record AffectedFileDto(
    Guid NodeId,
    List<string> Folders,
    string Name,
    int Version,
    bool Current,
    bool Trashed
);

public sealed record ExtraFileDto(string Path, long Size, DateTimeOffset? ModifiedAt);

public sealed record RemovedExtraDto(int Files, long Bytes);

/// <param name="Id">The check, for dismissing.</param>
public sealed record FileCheckAlertDto(
    Guid Id,
    DateTimeOffset FinishedAt,
    int Missing,
    int Changed
);
