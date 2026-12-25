using Dokument.Domain.Files;
using Dokument.Domain.Integrity;
using Dokument.Infrastructure.Files;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Settings;
using Dokument.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dokument.Infrastructure.Integrity;

/// <summary>
/// The file check (docs/design.md §7): makes sure every stored file the database knows is on the disk, at the right
/// size and, for a full check, with the right content, and lists files in the blobs folder nothing knows. It never
/// changes a file. The one thing it fixes is a wrong reference count, which lives in the database and is counted again
/// under the blob's lock, so the purge can't delete a file that is still in use. Checks run in the worker, which only
/// reads originals; removing extra files is the server's, which owns them (<see cref="RemoveExtraAsync"/>).
/// </summary>
public sealed partial class IntegrityService(
    DokumentDbContext db,
    SettingsStore settings,
    BlobStore blobs,
    DriveService drive,
    IOptions<StorageOptions> storage,
    TimeProvider time,
    ILogger<IntegrityService> logger
)
{
    /// <summary>The claim is renewed with each progress update, so only a dead worker's lapses.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    /// <summary>Files changed more recently than this are never extra: an upload may be finishing.</summary>
    public static readonly TimeSpan ExtraMinAge = TimeSpan.FromDays(1);

    /// <summary>How many problems of each kind are listed; the counts go on past it.</summary>
    public const int MaxListed = 10_000;

    /// <summary>Finished checks kept for the list on the admin page.</summary>
    private const int Kept = 30;

    private const int BatchSize = 1000;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(2);

    private string Root => storage.Value.OriginalsPath;
    private string BlobsFolder => Path.Combine(Root, "blobs");

    /// <summary>Queues a check an admin asked for, or returns null when one is already queued or running.</summary>
    public async Task<IntegrityCheck?> RequestAsync(
        IntegrityCheckKind kind,
        Guid adminId,
        CancellationToken ct
    )
    {
        if (
            await db.IntegrityChecks.AnyAsync(
                c =>
                    c.Status == IntegrityCheckStatus.Queued
                    || c.Status == IntegrityCheckStatus.Running,
                ct
            )
        )
        {
            return null;
        }

        var check = IntegrityCheck.Queue(
            kind,
            IntegrityCheckTrigger.Admin,
            time.GetUtcNow(),
            requestedBy: adminId
        );
        db.IntegrityChecks.Add(check);
        await db.SaveChangesAsync(ct);
        return check;
    }

    /// <summary>
    /// Queues the scheduled check that is due, if it isn't queued yet, with the same rules as backups (§19): a time
    /// missed while the server was off is caught up, but not on a new install, not one before the schedule was last
    /// saved, and not one with any check queued after it.
    /// </summary>
    public async Task<IntegrityCheck?> QueueDueAsync(
        DateTimeOffset workerStarted,
        CancellationToken ct
    )
    {
        var schedule = await settings.GetAsync(SettingKeys.FileCheck, ct);
        var backups = await settings.GetAsync(SettingKeys.Backups, ct);
        var now = time.GetUtcNow();
        if (schedule.LatestDue(now, backups) is not { } due)
        {
            return null;
        }

        var savedAt = await db
            .Settings.Where(s =>
                s.Key == SettingKeys.FileCheck.Name || s.Key == SettingKeys.Backups.Name
            )
            .MaxAsync(s => (DateTimeOffset?)s.UpdatedAt, ct);
        if (
            savedAt > due.At
            || (due.At < workerStarted && !await db.IntegrityChecks.AnyAsync(ct))
            || await db.IntegrityChecks.AnyAsync(
                c => c.ScheduledFor == due.At || c.QueuedAt >= due.At,
                ct
            )
        )
        {
            return null;
        }

        var check = IntegrityCheck.Queue(
            due.Kind,
            IntegrityCheckTrigger.Schedule,
            now,
            scheduledFor: due.At
        );
        db.IntegrityChecks.Add(check);
        try
        {
            await db.SaveChangesAsync(ct);
            return check;
        }
        catch (DbUpdateException e)
            when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Another worker queued it first.
            db.Entry(check).State = EntityState.Detached;
            return null;
        }
    }

    /// <summary>Takes the oldest queued check, or one whose worker died, unless another is running.</summary>
    public async Task<IntegrityCheck?> ClaimAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var lockedUntil = now + Lease;
        var claimed = await db
            .IntegrityChecks.FromSql(
                $"""
                UPDATE integrity_checks SET status = 'running', locked_until = {lockedUntil}
                WHERE id = (
                    SELECT id FROM integrity_checks
                    WHERE (status = 'queued' OR (status = 'running' AND locked_until < {now}))
                      AND NOT EXISTS (
                          SELECT 1 FROM integrity_checks r WHERE r.status = 'running' AND r.locked_until >= {now})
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
    /// Runs a check right here, for <c>dokument integrity-check</c>. Cancelling it (Ctrl+C) stops it, as Stop on the
    /// admin page would.
    /// </summary>
    public async Task<IntegrityCheck> RunNowAsync(
        IntegrityCheckKind kind,
        Action<IntegrityCheck>? onProgress,
        CancellationToken ct
    )
    {
        var check = IntegrityCheck.Queue(kind, IntegrityCheckTrigger.Command, time.GetUtcNow());
        // Running from the start, so a worker doesn't claim it too.
        check.Start(time.GetUtcNow(), Lease);
        db.IntegrityChecks.Add(check);
        await db.SaveChangesAsync(CancellationToken.None);
        try
        {
            await RunAsync(check, ct, onProgress);
        }
        catch (OperationCanceledException)
        {
            check.RequestStop(time.GetUtcNow());
            await db.SaveChangesAsync(CancellationToken.None);
        }

        return check;
    }

    /// <summary>
    /// Checks everything for a claimed check and records what it found. If <paramref name="ct"/> is cancelled (the
    /// worker is stopping), the check goes back to the queue and the exception is rethrown.
    /// </summary>
    public async Task RunAsync(
        IntegrityCheck check,
        CancellationToken ct,
        Action<IntegrityCheck>? onProgress = null
    )
    {
        check.Start(time.GetUtcNow(), Lease);
        await db.IntegrityProblems.Where(p => p.CheckId == check.Id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        LogStarted(check.Kind, check.Trigger);

        var run = new Run(check);
        try
        {
            if (!Directory.Exists(Root))
            {
                Fail(check, $"{Root} doesn't exist or can't be read.");
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }

            run.CountsFixed = await FixCountsAsync(ct);
            await CheckBlobsAsync(run, ct, onProgress);
            if (!run.Stopped)
            {
                await FindExtraAsync(run, ct, onProgress);
            }

            await SaveProblemsAsync(run, CancellationToken.None);
            check.Found(run.Missing, run.Changed, run.ExtraFiles, run.ExtraBytes, run.CountsFixed);
            check.Finish(time.GetUtcNow(), run.Stopped);
            await db.SaveChangesAsync(CancellationToken.None);
            LogDone(check.Kind, check.Status, check.Missing, check.Changed, check.ExtraFiles);
            await PruneAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(check, e.Message);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            ForgetOtherChanges(check);
            check.Release();
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Counts again the reference counts that don't match the versions using each blob, one blob at a time under its
    /// lock (the one uploads and the purge take), so a version being added or removed meanwhile is counted right.
    /// </summary>
    private async Task<int> FixCountsAsync(CancellationToken ct)
    {
        var wrong = await db
            .Database.SqlQuery<BlobRef>(
                $"""
                SELECT b.owner_id AS "OwnerId", b.hash AS "Hash"
                FROM blobs b
                LEFT JOIN (
                    SELECT n.owner_id, v.blob_hash, count(*)::int AS n
                    FROM file_versions v JOIN nodes n ON n.id = v.node_id
                    GROUP BY n.owner_id, v.blob_hash
                ) used ON used.owner_id = b.owner_id AND used.blob_hash = b.hash
                WHERE b.ref_count <> coalesce(used.n, 0)
                """
            )
            .ToListAsync(ct);
        var fixedCount = 0;
        foreach (var blob in wrong)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await PurgeService.LockBlobAsync(db, ContentHash.FromBytes(blob.Hash), ct);
            var changed = await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE blobs b SET ref_count = x.n
                FROM (
                    SELECT count(*)::int AS n FROM file_versions v JOIN nodes n ON n.id = v.node_id
                    WHERE n.owner_id = {blob.OwnerId} AND v.blob_hash = {blob.Hash}
                ) x
                WHERE b.owner_id = {blob.OwnerId} AND b.hash = {blob.Hash} AND b.ref_count <> x.n
                """,
                ct
            );
            await tx.CommitAsync(ct);
            if (changed > 0)
            {
                fixedCount++;
                LogCountFixed(ContentHash.FromBytes(blob.Hash).Hex, blob.OwnerId);
            }
        }

        return fixedCount;
    }

    /// <summary>
    /// Goes through every blob in the database, in order, a batch at a time, and looks at its file. Versions whose blob
    /// has no row at all count as missing too.
    /// </summary>
    private async Task CheckBlobsAsync(
        Run run,
        CancellationToken ct,
        Action<IntegrityCheck>? onProgress
    )
    {
        var check = run.Check;
        check.Total(
            await db.Blobs.CountAsync(ct),
            await db.Blobs.SumAsync(b => (long?)b.Size, ct) ?? 0
        );
        await db.SaveChangesAsync(ct);

        foreach (
            var orphan in await db
                .Database.SqlQuery<VersionWithoutBlob>(
                    $"""
                    SELECT DISTINCT n.owner_id AS "OwnerId", v.blob_hash AS "Hash", v.size AS "Size"
                    FROM file_versions v JOIN nodes n ON n.id = v.node_id
                    WHERE NOT EXISTS (
                        SELECT 1 FROM blobs b WHERE b.owner_id = n.owner_id AND b.hash = v.blob_hash)
                    """
                )
                .ToListAsync(ct)
        )
        {
            var hash = ContentHash.FromBytes(orphan.Hash);
            run.Add(
                new IntegrityProblem
                {
                    CheckId = check.Id,
                    Kind = IntegrityProblemKind.Missing,
                    OwnerId = orphan.OwnerId,
                    Hash = orphan.Hash,
                    Path = StorageKey.For(orphan.OwnerId, hash).Value,
                    Size = orphan.Size,
                }
            );
        }

        var lastReport = time.GetUtcNow();
        Guid? afterOwner = null;
        byte[]? afterHash = null;
        while (true)
        {
            var query =
                afterOwner is { } owner && afterHash is { } hash
                    ? db.Blobs.FromSql(
                        $"SELECT * FROM blobs WHERE (owner_id, hash) > ({owner}, {hash})"
                    )
                    : db.Blobs;
            var batch = await query
                .AsNoTracking()
                .OrderBy(b => b.OwnerId)
                .ThenBy(b => b.Hash)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                return;
            }

            foreach (var blob in batch)
            {
                if (await CheckBlobAsync(run, blob, ct) is { } problem)
                {
                    run.Add(problem);
                }

                run.FilesChecked++;
                run.BytesChecked += blob.Size;
                if (time.GetUtcNow() - lastReport >= ProgressInterval)
                {
                    lastReport = time.GetUtcNow();
                    if (await ReportAsync(run, ct, onProgress))
                    {
                        return;
                    }
                }
            }

            afterOwner = batch[^1].OwnerId;
            afterHash = batch[^1].Hash.ToArray();
        }
    }

    private async Task<IntegrityProblem?> CheckBlobAsync(Run run, Blob blob, CancellationToken ct)
    {
        var path = blobs.PathOf(blob.StorageKey);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            // The purge may have deleted it, row and all, since this batch was read.
            return
                await db.Blobs.AnyAsync(b => b.OwnerId == blob.OwnerId && b.Hash == blob.Hash, ct)
                && !File.Exists(path)
                ? Problem(IntegrityProblemKind.Missing)
                : null;
        }

        if (file.Length != blob.Size)
        {
            return Problem(IntegrityProblemKind.Changed, file.Length);
        }

        if (run.Check.Kind == IntegrityCheckKind.Full)
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1 << 20,
                useAsync: true
            );
            if (await ContentHash.ComputeAsync(stream, ct) != blob.Hash)
            {
                return Problem(IntegrityProblemKind.Changed);
            }
        }

        return null;

        IntegrityProblem Problem(IntegrityProblemKind kind, long? actualSize = null) =>
            new()
            {
                CheckId = run.Check.Id,
                Kind = kind,
                OwnerId = blob.OwnerId,
                Hash = blob.Hash.ToArray(),
                Path = blob.StorageKey.Value,
                Size = blob.Size,
                ActualSize = actualSize,
            };
    }

    /// <summary>
    /// Lists files under <c>blobs/</c> that no blob row names and that haven't changed for a day, a batch at a time.
    /// </summary>
    private async Task FindExtraAsync(
        Run run,
        CancellationToken ct,
        Action<IntegrityCheck>? onProgress
    )
    {
        if (!Directory.Exists(BlobsFolder))
        {
            return;
        }

        var cutoff = time.GetUtcNow() - ExtraMinAge;
        var lastReport = time.GetUtcNow();
        var batch = new List<FileInfo>(BatchSize);
        foreach (
            var path in Directory.EnumerateFiles(
                BlobsFolder,
                "*",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = false,
                    AttributesToSkip = 0,
                }
            )
        )
        {
            batch.Add(new FileInfo(path));
            if (batch.Count == BatchSize)
            {
                await FindExtraAsync(run, batch, cutoff, ct);
                batch.Clear();
                if (time.GetUtcNow() - lastReport >= ProgressInterval)
                {
                    lastReport = time.GetUtcNow();
                    if (await ReportAsync(run, ct, onProgress))
                    {
                        return;
                    }
                }
            }
        }

        await FindExtraAsync(run, batch, cutoff, ct);
    }

    private async Task FindExtraAsync(
        Run run,
        List<FileInfo> files,
        DateTimeOffset cutoff,
        CancellationToken ct
    )
    {
        var keys = files.Select(KeyOf).ToList();
        var known = (
            await db
                .Database.SqlQuery<string>(
                    $"""SELECT storage_key AS "Value" FROM blobs WHERE storage_key = ANY({keys.ToArray()})"""
                )
                .ToListAsync(ct)
        ).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (known.Contains(keys[i]) || file.LastWriteTimeUtc > cutoff.UtcDateTime)
            {
                continue;
            }

            run.Add(
                new IntegrityProblem
                {
                    CheckId = run.Check.Id,
                    Kind = IntegrityProblemKind.Extra,
                    Path = keys[i],
                    Size = file.Length,
                    ModifiedAt = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                }
            );
        }
    }

    /// <summary>Saves progress and returns whether an admin asked to stop.</summary>
    private async Task<bool> ReportAsync(
        Run run,
        CancellationToken ct,
        Action<IntegrityCheck>? onProgress
    )
    {
        var check = run.Check;
        check.Progress(run.FilesChecked, run.BytesChecked, time.GetUtcNow(), Lease);
        check.Found(run.Missing, run.Changed, run.ExtraFiles, run.ExtraBytes, run.CountsFixed);
        await db.SaveChangesAsync(ct);
        onProgress?.Invoke(check);
        run.Stopped = await db
            .IntegrityChecks.Where(c => c.Id == check.Id)
            .Select(c => c.StopRequested)
            .SingleAsync(ct);
        return run.Stopped;
    }

    private async Task SaveProblemsAsync(Run run, CancellationToken ct)
    {
        run.Check.Progress(run.FilesChecked, run.BytesChecked, time.GetUtcNow(), Lease);
        foreach (var chunk in run.Listed.Chunk(BatchSize))
        {
            db.IntegrityProblems.AddRange(chunk);
            await db.SaveChangesAsync(ct);
            foreach (var problem in chunk)
            {
                db.Entry(problem).State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// Deletes the extra files a check found that are still extra: no blob row names them (checked under the blob's
    /// lock, as the purge does) and they haven't changed for a day. Returns how many files and bytes went. For the
    /// server role, which owns the originals.
    /// </summary>
    public async Task<(int Files, long Bytes)> RemoveExtraAsync(
        IntegrityCheck check,
        Guid adminId,
        CancellationToken ct
    )
    {
        var extra = await db
            .IntegrityProblems.AsNoTracking()
            .Where(p => p.CheckId == check.Id && p.Kind == IntegrityProblemKind.Extra)
            .ToListAsync(ct);
        var root = Path.GetFullPath(BlobsFolder) + Path.DirectorySeparatorChar;
        var cutoff = time.GetUtcNow() - ExtraMinAge;
        var (files, bytes) = (0, 0L);
        foreach (var problem in extra)
        {
            var path = Path.GetFullPath(Path.Combine(Root, problem.Path));
            if (!path.StartsWith(root, StringComparison.Ordinal))
            {
                continue;
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (ContentHash.TryParse(Path.GetFileName(path), out var hash))
            {
                await PurgeService.LockBlobAsync(db, hash, ct);
            }

            var key = StorageKey.From(problem.Path);
            var file = new FileInfo(path);
            if (
                file.Exists
                && file.LastWriteTimeUtc <= cutoff.UtcDateTime
                && !await db.Blobs.AnyAsync(b => b.StorageKey == key, ct)
            )
            {
                var size = file.Length;
                file.Delete();
                files++;
                bytes += size;
            }

            await tx.CommitAsync(ct);
        }

        check.ExtraRemoved(adminId, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        LogExtraRemoved(files, bytes);
        return (files, bytes);
    }

    /// <summary>For each missing or changed blob, whose it is and which of their files and versions use it.</summary>
    public async Task<Dictionary<long, AffectedBlob>> AffectedAsync(
        List<IntegrityProblem> problems,
        CancellationToken ct
    )
    {
        var blobProblems = problems
            .Where(p => p.OwnerId is not null && p.Hash is not null)
            .ToList();
        if (blobProblems.Count == 0)
        {
            return [];
        }

        var owners = blobProblems.Select(p => p.OwnerId!.Value).Distinct().ToList();
        var hashes = blobProblems.Select(p => ContentHash.FromBytes(p.Hash)).Distinct().ToList();
        var versions = await db
            .FileVersions.AsNoTracking()
            .Where(v => hashes.Contains(v.BlobHash))
            .Join(db.Nodes.AsNoTracking(), v => v.NodeId, n => n.Id, (v, n) => new { v, n })
            .Where(x => owners.Contains(x.n.OwnerId))
            .ToListAsync(ct);
        var folders = await drive.AncestorsAsync(
            versions.Select(x => x.n).DistinctBy(n => n.Id).ToList(),
            ct
        );
        var people = await db
            .Users.AsNoTracking()
            .Where(u => owners.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, ct);
        return blobProblems.ToDictionary(
            p => p.Id,
            p =>
            {
                var hash = ContentHash.FromBytes(p.Hash);
                var person = people.GetValueOrDefault(p.OwnerId!.Value);
                return new AffectedBlob(
                    person?.DisplayName,
                    person?.Email,
                    versions
                        .Where(x => x.n.OwnerId == p.OwnerId && x.v.BlobHash == hash)
                        .OrderBy(x => x.n.Name.Value)
                        .ThenByDescending(x => x.v.Number)
                        .Select(x => new AffectedFile(
                            x.n.Id,
                            folders[x.n.Id].Select(f => f.Name.Value).ToList(),
                            x.n.Name.Value,
                            x.v.Number,
                            x.n.CurrentVersionId == x.v.Id,
                            x.n.TrashedAt is not null
                        ))
                        .ToList()
                );
            }
        );
    }

    /// <summary>Forgets finished checks past the newest <see cref="Kept"/>, with what they found.</summary>
    private async Task PruneAsync(CancellationToken ct)
    {
        var old = await db
            .IntegrityChecks.Where(c => c.FinishedAt != null)
            .OrderByDescending(c => c.FinishedAt)
            .Skip(Kept)
            .Select(c => c.Id)
            .ToListAsync(ct);
        if (old.Count > 0)
        {
            await db.IntegrityChecks.Where(c => old.Contains(c.Id)).ExecuteDeleteAsync(ct);
        }
    }

    private void Fail(IntegrityCheck check, string error)
    {
        ForgetOtherChanges(check);
        check.Fail(time.GetUtcNow(), error);
        LogFailed(error);
    }

    private void ForgetOtherChanges(IntegrityCheck check)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity != check).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>A file's path relative to the originals folder, with forward slashes, as storage keys are.</summary>
    private string KeyOf(FileInfo file) =>
        Path.GetRelativePath(Root, file.FullName).Replace(Path.DirectorySeparatorChar, '/');

    private sealed class Run(IntegrityCheck check)
    {
        public IntegrityCheck Check => check;
        public List<IntegrityProblem> Listed { get; } = [];
        public int FilesChecked { get; set; }
        public long BytesChecked { get; set; }
        public int Missing { get; private set; }
        public int Changed { get; private set; }
        public int ExtraFiles { get; private set; }
        public long ExtraBytes { get; private set; }
        public int CountsFixed { get; set; }
        public bool Stopped { get; set; }

        public void Add(IntegrityProblem problem)
        {
            var count = problem.Kind switch
            {
                IntegrityProblemKind.Missing => ++Missing,
                IntegrityProblemKind.Changed => ++Changed,
                _ => ++ExtraFiles,
            };
            if (problem.Kind == IntegrityProblemKind.Extra)
            {
                ExtraBytes += problem.Size;
            }

            if (count <= MaxListed)
            {
                Listed.Add(problem);
            }
        }
    }

    private sealed record BlobRef(Guid OwnerId, byte[] Hash);

    private sealed record VersionWithoutBlob(Guid OwnerId, byte[] Hash, long Size);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "File check started ({Kind}, {Trigger})"
    )]
    private partial void LogStarted(IntegrityCheckKind kind, IntegrityCheckTrigger trigger);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "File check {Kind} {Status}: {Missing} missing, {Changed} changed, {Extra} extra"
    )]
    private partial void LogDone(
        IntegrityCheckKind kind,
        IntegrityCheckStatus status,
        int missing,
        int changed,
        int extra
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "File check failed: {Error}")]
    private partial void LogFailed(string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Fixed the reference count of blob {Hash} of {OwnerId}"
    )]
    private partial void LogCountFixed(string hash, Guid ownerId);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Removed {Files} extra files ({Bytes} bytes)"
    )]
    private partial void LogExtraRemoved(int files, long bytes);
}

/// <summary>Whose a missing or changed blob is, and which of their files and versions use it.</summary>
public sealed record AffectedBlob(string? OwnerName, string? OwnerEmail, List<AffectedFile> Files);

/// <param name="Folders">The folders above it in the owner's My files, top first.</param>
public sealed record AffectedFile(
    Guid NodeId,
    List<string> Folders,
    string Name,
    int Version,
    bool Current,
    bool Trashed
);
