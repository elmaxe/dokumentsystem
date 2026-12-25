using System.Text.Json.Nodes;
using Dokument.Domain.Audit;
using Dokument.Domain.Backups;
using Dokument.Domain.Exports;
using Dokument.Domain.Files;
using Dokument.Infrastructure.Files;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Settings;
using Dokument.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dokument.Infrastructure.Exports;

/// <summary>
/// The export (docs/design.md §7.1): copies people's files out of the app as ordinary folders, one per person named by
/// their email, with their real names and modified times. It runs in the worker, which only reads originals, into the
/// export folder; the <c>exports</c> table is the list and the queue, as for backups.
/// </summary>
public sealed partial class ExportService(
    DokumentDbContext db,
    SettingsStore settings,
    AuditLog audit,
    IOptions<StorageOptions> storage,
    TimeProvider time,
    ILogger<ExportService> logger
)
{
    /// <summary>The claim is renewed with each progress update, so only a dead worker's lapses.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    /// <summary>Finished exports kept for the list on the admin page.</summary>
    private const int Kept = 30;

    /// <summary>The export folder, or null when none was given.</summary>
    public string? Folder =>
        string.IsNullOrWhiteSpace(storage.Value.ExportsPath) ? null : storage.Value.ExportsPath;

    /// <summary>Free space on the disk that holds the export folder, or null when it can't be told.</summary>
    public long? FreeBytes()
    {
        if (Folder is not { } folder || !Directory.Exists(folder))
        {
            return null;
        }

        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception e)
            when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Queues an export an admin asked for, or returns null when there is no export folder or one is already queued
    /// or running.
    /// </summary>
    public async Task<Export?> RequestAsync(
        Guid? userId,
        bool includeVersions,
        Guid adminId,
        CancellationToken ct
    )
    {
        if (
            Folder is not { } folder
            || await db.Exports.AnyAsync(
                e => e.Status == ExportStatus.Queued || e.Status == ExportStatus.Running,
                ct
            )
        )
        {
            return null;
        }

        var export = Export.Queue(
            ExportTrigger.Admin,
            folder,
            time.GetUtcNow(),
            userId,
            includeVersions,
            requestedBy: adminId
        );
        db.Exports.Add(export);
        await db.SaveChangesAsync(ct);
        return export;
    }

    /// <summary>
    /// With "after each backup" on, queues an export of everyone's current files for the newest finished backup, once.
    /// Backups that finished before the setting was last saved don't count.
    /// </summary>
    public async Task<Export?> QueueDueAsync(CancellationToken ct)
    {
        if (
            Folder is not { } folder
            || !(await settings.GetAsync(SettingKeys.Export, ct)).AfterBackup
        )
        {
            return null;
        }

        var savedAt = await db
            .Settings.Where(s => s.Key == SettingKeys.Export.Name)
            .Select(s => (DateTimeOffset?)s.UpdatedAt)
            .SingleOrDefaultAsync(ct);
        var backup = await db
            .Backups.Where(b => b.Status == BackupStatus.Done && b.FinishedAt > savedAt)
            .OrderByDescending(b => b.FinishedAt)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);
        if (
            backup is not { } backupId
            || await db.Exports.AnyAsync(e => e.AfterBackupId == backupId, ct)
        )
        {
            return null;
        }

        var export = Export.Queue(
            ExportTrigger.AfterBackup,
            folder,
            time.GetUtcNow(),
            afterBackupId: backupId
        );
        db.Exports.Add(export);
        try
        {
            await db.SaveChangesAsync(ct);
            return export;
        }
        catch (DbUpdateException e)
            when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Another worker queued it first.
            db.Entry(export).State = EntityState.Detached;
            return null;
        }
    }

    /// <summary>Takes the oldest queued export, or one whose worker died, unless another is running.</summary>
    public async Task<Export?> ClaimAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var lockedUntil = now + Lease;
        var claimed = await db
            .Exports.FromSql(
                $"""
                UPDATE exports SET status = 'running', locked_until = {lockedUntil}
                WHERE id = (
                    SELECT id FROM exports
                    WHERE (status = 'queued' OR (status = 'running' AND locked_until < {now}))
                      AND NOT EXISTS (
                          SELECT 1 FROM exports r WHERE r.status = 'running' AND r.locked_until >= {now})
                    ORDER BY queued_at
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """
            )
            .ToListAsync(ct);
        return claimed.SingleOrDefault();
    }

    /// <summary>
    /// Runs an export right here, for <c>dokument export</c>. Cancelling it (Ctrl+C) stops it, as Stop on the admin
    /// page would.
    /// </summary>
    public async Task<Export> RunNowAsync(
        Guid? userId,
        bool includeVersions,
        string folder,
        Action<Export>? onProgress,
        CancellationToken ct
    )
    {
        var export = Export.Queue(
            ExportTrigger.Command,
            Path.GetFullPath(folder),
            time.GetUtcNow(),
            userId,
            includeVersions
        );
        // Running from the start, so a worker doesn't claim it too.
        export.Start(time.GetUtcNow(), Lease);
        db.Exports.Add(export);
        await db.SaveChangesAsync(CancellationToken.None);
        await RunAsync(export, ct, onProgress);
        return export;
    }

    /// <summary>
    /// Exports everything a claimed export asks for. If <paramref name="ct"/> is cancelled (the worker is stopping),
    /// the export goes back to the queue and the exception is rethrown; what was written stays and isn't copied again.
    /// </summary>
    public async Task RunAsync(
        Export export,
        CancellationToken ct,
        Action<Export>? onProgress = null
    )
    {
        export.Start(time.GetUtcNow(), Lease);
        audit.AddSystem(AuditActions.ExportStart, details: Details(export));
        await db.SaveChangesAsync(ct);
        LogStarted(export.Trigger, export.UserId, export.IncludeVersions);

        var progress = new ExportProgress();
        var stopped = false;
        try
        {
            if (!Directory.Exists(export.Folder))
            {
                throw new ExportException($"The export folder {export.Folder} doesn't exist.");
            }

            var people = await db
                .Users.AsNoTracking()
                .Where(u => export.UserId == null || u.Id == export.UserId)
                .OrderBy(u => u.Email)
                .Select(u => new { u.Id, Email = u.Email ?? u.Id.ToString() })
                .ToListAsync(ct);
            var totals = await Versions(export.UserId, export.IncludeVersions)
                .GroupBy(_ => 1)
                .Select(g => new { Files = g.Count(), Bytes = g.Sum(x => x.Version.Size) })
                .SingleOrDefaultAsync(ct);
            progress.FilesTotal = totals?.Files ?? 0;
            progress.BytesTotal = totals?.Bytes ?? 0;
            export.Total(progress.FilesTotal, progress.BytesTotal);
            await db.SaveChangesAsync(ct);

            var writer = new ExportWriter(
                storage.Value.OriginalsPath,
                progress,
                () => ReportAsync(export, progress, onProgress, ct),
                time
            );
            foreach (var person in people)
            {
                var items = await ItemsAsync(person.Id, export.IncludeVersions, ct);
                var entries = ExportPlan.For(items, export.IncludeVersions);
                if (
                    !await writer.WriteAsync(
                        Path.Combine(export.Folder, ExportPlan.Escape(person.Email)),
                        person.Email,
                        entries,
                        ct
                    )
                )
                {
                    stopped = true;
                    break;
                }
            }

            Record(export, progress);
            export.Finish(time.GetUtcNow(), stopped);
        }
        catch (Exception e)
            when (e is ExportException or IOException or UnauthorizedAccessException)
        {
            Record(export, progress);
            export.Fail(time.GetUtcNow(), e.Message);
            LogFailed(e.Message);
        }
        catch (OperationCanceledException) when (export.Trigger == ExportTrigger.Command)
        {
            // Ctrl+C on the command line: a stop, as on the admin page.
            Record(export, progress);
            export.Finish(time.GetUtcNow(), stopped: true);
        }
        catch (OperationCanceledException)
        {
            export.Release();
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }

        audit.AddSystem(AuditActions.ExportFinish, details: Details(export));
        await db.SaveChangesAsync(CancellationToken.None);
        onProgress?.Invoke(export);
        LogDone(export.Status, export.Copied, export.Removed, export.Skipped);
        await PruneAsync(CancellationToken.None);
    }

    /// <summary>One person's files, with their folders, for <see cref="ExportPlan"/>.</summary>
    private async Task<List<ExportItem>> ItemsAsync(
        Guid ownerId,
        bool includeVersions,
        CancellationToken ct
    )
    {
        var folders = await db
            .Nodes.AsNoTracking()
            .Where(n => n.OwnerId == ownerId && n.Kind == NodeKind.Folder)
            .Select(n => new
            {
                n.Id,
                n.ParentId,
                n.Name,
            })
            .ToDictionaryAsync(n => n.Id, ct);
        var paths = new Dictionary<Guid, string[]>();
        string[] PathOf(Guid? folderId)
        {
            if (folderId is not { } id || !folders.TryGetValue(id, out var folder))
            {
                return [];
            }

            if (!paths.TryGetValue(id, out var path))
            {
                path = [.. PathOf(folder.ParentId), folder.Name.Value];
                paths[id] = path;
            }

            return path;
        }

        var versions = await Versions(ownerId, includeVersions)
            .Select(x => new
            {
                x.Node.ParentId,
                x.Node.Name,
                x.Version.Number,
                Current = x.Node.CurrentVersionId == x.Version.Id,
                x.Version.BlobHash,
                x.Version.Size,
                ModifiedAt = x.Version.ClientModifiedAt ?? x.Version.UploadedAt,
            })
            .ToListAsync(ct);
        return
        [
            .. versions.Select(v => new ExportItem(
                PathOf(v.ParentId),
                v.Name.Value,
                v.Number,
                v.Current,
                StorageKey.For(ownerId, v.BlobHash).Value,
                v.Size,
                v.ModifiedAt
            )),
        ];
    }

    /// <summary>The versions an export writes: of files not in the trash, the current ones and maybe the older ones.</summary>
    private IQueryable<NodeVersion> Versions(Guid? ownerId, bool includeVersions) =>
        db
            .FileVersions.AsNoTracking()
            .Join(
                db.Nodes,
                v => v.NodeId,
                n => n.Id,
                (v, n) => new NodeVersion { Version = v, Node = n }
            )
            .Where(x =>
                (ownerId == null || x.Node.OwnerId == ownerId)
                && x.Node.TrashedAt == null
                && (includeVersions || x.Node.CurrentVersionId == x.Version.Id)
            );

    private async Task<bool> ReportAsync(
        Export export,
        ExportProgress progress,
        Action<Export>? onProgress,
        CancellationToken ct
    )
    {
        Record(export, progress);
        await db.SaveChangesAsync(ct);
        onProgress?.Invoke(export);
        return await db
            .Exports.Where(e => e.Id == export.Id)
            .Select(e => e.StopRequested)
            .SingleAsync(ct);
    }

    private void Record(Export export, ExportProgress progress)
    {
        export.Progress(
            progress.Files,
            progress.Bytes,
            progress.Copied,
            progress.Removed,
            time.GetUtcNow(),
            Lease
        );
        foreach (var file in progress.Skipped.Skip(export.Skipped))
        {
            export.Skip(file);
        }
    }

    private static JsonObject Details(Export export)
    {
        var details = new JsonObject
        {
            ["export"] = export.Id,
            ["trigger"] = export.Trigger.ToString().ToLowerInvariant(),
            ["user"] = export.UserId,
            ["versions"] = export.IncludeVersions,
            ["status"] = export.Status.ToString().ToLowerInvariant(),
        };
        if (export.RequestedBy is { } admin)
        {
            details["requestedBy"] = admin;
        }

        if (!export.IsActive)
        {
            details["files"] = export.FilesDone;
            details["copied"] = export.Copied;
            details["removed"] = export.Removed;
            details["skipped"] = export.Skipped;
        }

        return details;
    }

    private async Task PruneAsync(CancellationToken ct)
    {
        var old = await db
            .Exports.Where(e => e.FinishedAt != null)
            .OrderByDescending(e => e.FinishedAt)
            .Skip(Kept)
            .Select(e => e.Id)
            .ToListAsync(ct);
        if (old.Count > 0)
        {
            await db.Exports.Where(e => old.Contains(e.Id)).ExecuteDeleteAsync(ct);
        }
    }

    private sealed class NodeVersion
    {
        public required FileVersion Version { get; init; }
        public required Node Node { get; init; }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Export started ({Trigger}, user {UserId}, old versions {IncludeVersions})"
    )]
    private partial void LogStarted(ExportTrigger trigger, Guid? userId, bool includeVersions);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Export {Status}: {Copied} copied, {Removed} removed, {Skipped} skipped"
    )]
    private partial void LogDone(ExportStatus status, int copied, int removed, int skipped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Export failed: {Error}")]
    private partial void LogFailed(string error);
}
