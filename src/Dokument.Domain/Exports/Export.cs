namespace Dokument.Domain.Exports;

public enum ExportStatus
{
    Queued,
    Running,

    /// <summary>Everything was written; files whose stored copy is missing are counted in <see cref="Export.Skipped"/>.</summary>
    Done,

    /// <summary>An admin stopped it. What was written so far stays, and the next export carries on from there.</summary>
    Stopped,

    /// <summary>It couldn't go on, e.g. the export folder is full. <see cref="Export.Error"/> says which file and why.</summary>
    Failed,
}

/// <summary>What started an export: a finished backup (when "after each backup" is on), an admin, or <c>dokument export</c>.</summary>
public enum ExportTrigger
{
    AfterBackup,
    Admin,
    Command,
}

/// <summary>
/// One run of the export (docs/design.md §7.1): people's files copied out as ordinary folders, one per person. Like
/// backups and file checks, the table is also the queue; the worker claims a queued row and runs one at a time.
/// </summary>
public sealed class Export
{
    public const int MaxErrorLength = 2000;

    /// <summary>How many files whose stored copy is missing are named; the count goes on past it.</summary>
    public const int MaxSkippedListed = 20;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public ExportTrigger Trigger { get; init; }

    /// <summary>The admin who asked for it, for <see cref="ExportTrigger.Admin"/>.</summary>
    public Guid? RequestedBy { get; init; }

    /// <summary>Whose files; null is everyone's.</summary>
    public Guid? UserId { get; init; }

    /// <summary>Also old versions, in a <c>.versions</c> folder beside each file.</summary>
    public bool IncludeVersions { get; init; }

    /// <summary>The backup this export followed. Unique, so two workers queue it once.</summary>
    public Guid? AfterBackupId { get; init; }

    /// <summary>Where it writes, inside the container.</summary>
    public required string Folder { get; init; }

    public ExportStatus Status { get; private set; } = ExportStatus.Queued;
    public DateTimeOffset QueuedAt { get; init; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>While running: when the worker's claim lapses. The worker renews it as it goes.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>An admin pressed Stop; the worker stops at the next file.</summary>
    public bool StopRequested { get; private set; }

    public int FilesTotal { get; private set; }
    public int FilesDone { get; private set; }
    public long BytesTotal { get; private set; }
    public long BytesDone { get; private set; }

    /// <summary>Files written this time; the rest were already up to date.</summary>
    public int Copied { get; private set; }

    /// <summary>Files an earlier export wrote that are gone from the app, removed from the export.</summary>
    public int Removed { get; private set; }

    /// <summary>Files whose stored copy is missing, so they couldn't be exported (the file check lists them too).</summary>
    public int Skipped { get; private set; }

    /// <summary>The first few of those, as a person's email and the file's path in their export.</summary>
    public List<string> SkippedFiles { get; private set; } = [];

    public string? Error { get; private set; }

    public bool IsActive => Status is ExportStatus.Queued or ExportStatus.Running;

    public static Export Queue(
        ExportTrigger trigger,
        string folder,
        DateTimeOffset now,
        Guid? userId = null,
        bool includeVersions = false,
        Guid? requestedBy = null,
        Guid? afterBackupId = null
    ) =>
        new()
        {
            Trigger = trigger,
            Folder = folder,
            UserId = userId,
            IncludeVersions = includeVersions,
            RequestedBy = requestedBy,
            AfterBackupId = afterBackupId,
            QueuedAt = now,
        };

    /// <summary>Starts (or, after a worker died, starts over) the export.</summary>
    public void Start(DateTimeOffset now, TimeSpan lease)
    {
        Status = ExportStatus.Running;
        StartedAt = now;
        LockedUntil = now + lease;
        FilesTotal = FilesDone = Copied = Removed = Skipped = 0;
        BytesTotal = BytesDone = 0;
        SkippedFiles = [];
        Error = null;
    }

    public void Total(int files, long bytes)
    {
        FilesTotal = files;
        BytesTotal = bytes;
    }

    /// <summary>Records progress and renews the claim.</summary>
    public void Progress(
        int filesDone,
        long bytesDone,
        int copied,
        int removed,
        DateTimeOffset now,
        TimeSpan lease
    )
    {
        FilesDone = filesDone;
        BytesDone = bytesDone;
        Copied = copied;
        Removed = removed;
        LockedUntil = now + lease;
    }

    public void Skip(string file)
    {
        Skipped++;
        if (SkippedFiles.Count < MaxSkippedListed)
        {
            SkippedFiles = [.. SkippedFiles, file];
        }
    }

    public void Finish(DateTimeOffset now, bool stopped)
    {
        Status = stopped ? ExportStatus.Stopped : ExportStatus.Done;
        FinishedAt = now;
        LockedUntil = null;
    }

    public void Fail(DateTimeOffset now, string error)
    {
        Status = ExportStatus.Failed;
        FinishedAt = now;
        LockedUntil = null;
        Error = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
    }

    /// <summary>Hands a started export back to the queue, e.g. when the worker shuts down; it starts over later.</summary>
    public void Release()
    {
        Status = ExportStatus.Queued;
        LockedUntil = null;
    }

    /// <summary>Stops a queued export at once; a running one stops at the worker's next file.</summary>
    public void RequestStop(DateTimeOffset now)
    {
        if (Status == ExportStatus.Queued)
        {
            Finish(now, stopped: true);
        }
        else
        {
            StopRequested = true;
        }
    }
}

/// <summary>
/// The export's settings (docs/design.md §7.1): whether to export everyone's current files again after each backup.
/// Off by default, since an export is a full second copy and needs as much space as the library.
/// </summary>
public sealed record ExportSettings(bool AfterBackup)
{
    public static readonly ExportSettings Default = new(false);
}
