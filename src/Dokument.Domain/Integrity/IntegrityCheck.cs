namespace Dokument.Domain.Integrity;

/// <summary>
/// How thorough a file check is (docs/design.md §7): <see cref="Quick"/> makes sure every stored file is there at the
/// right size, <see cref="Full"/> also reads each one and compares its SHA-256 with the one recorded at upload.
/// </summary>
public enum IntegrityCheckKind
{
    Quick,
    Full,
}

public enum IntegrityCheckStatus
{
    Queued,
    Running,

    /// <summary>Checked everything; the counts say what was found.</summary>
    Done,

    /// <summary>An admin stopped it. The counts cover what was checked before that.</summary>
    Stopped,

    /// <summary>It couldn't run, e.g. the originals folder can't be read. <see cref="IntegrityCheck.Error"/> says why.</summary>
    Failed,
}

/// <summary>What started a check: its schedule, an admin's "Check now", or <c>dokument integrity-check</c>.</summary>
public enum IntegrityCheckTrigger
{
    Schedule,
    Admin,
    Command,
}

/// <summary>
/// One run of the file check (docs/design.md §7). The table is also its queue, like backups (§19): the worker claims a
/// queued row, and "Check now" and the schedule need nothing else. A check never changes a file; the only thing it
/// fixes is a wrong reference count, which is in the database and always safe to count again.
/// </summary>
public sealed class IntegrityCheck
{
    public const int MaxErrorLength = 2000;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public IntegrityCheckKind Kind { get; init; }
    public IntegrityCheckTrigger Trigger { get; init; }

    /// <summary>The admin who asked for it, for <see cref="IntegrityCheckTrigger.Admin"/>.</summary>
    public Guid? RequestedBy { get; init; }

    /// <summary>The scheduled time this check is for. Unique, so two workers queue it once.</summary>
    public DateTimeOffset? ScheduledFor { get; init; }
    public IntegrityCheckStatus Status { get; private set; } = IntegrityCheckStatus.Queued;
    public DateTimeOffset QueuedAt { get; init; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>While running: when the worker's claim lapses. The worker renews it as it goes.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>An admin pressed Stop; the worker stops at the next file.</summary>
    public bool StopRequested { get; private set; }

    public int FilesTotal { get; private set; }
    public int FilesChecked { get; private set; }
    public long BytesTotal { get; private set; }
    public long BytesChecked { get; private set; }

    /// <summary>Stored files the database knows that aren't on the disk.</summary>
    public int Missing { get; private set; }

    /// <summary>Stored files whose size, or for a full check whose content, isn't what was uploaded.</summary>
    public int Changed { get; private set; }

    /// <summary>Files in the blobs folder that no stored file in the database is, at least a day old.</summary>
    public int ExtraFiles { get; private set; }
    public long ExtraBytes { get; private set; }

    /// <summary>Reference counts that were wrong and were counted again.</summary>
    public int CountsFixed { get; private set; }

    /// <summary>The admin who removed the extra files this check found, and when.</summary>
    public Guid? ExtraRemovedBy { get; private set; }
    public DateTimeOffset? ExtraRemovedAt { get; private set; }

    public string? Error { get; private set; }

    /// <summary>An admin closed the banner about what this check found.</summary>
    public bool Dismissed { get; private set; }

    public bool IsActive => Status is IntegrityCheckStatus.Queued or IntegrityCheckStatus.Running;

    /// <summary>Files people can't open as they were: the banner shows for these, not for extra files.</summary>
    public bool FoundProblems => Missing + Changed > 0;

    public static IntegrityCheck Queue(
        IntegrityCheckKind kind,
        IntegrityCheckTrigger trigger,
        DateTimeOffset now,
        Guid? requestedBy = null,
        DateTimeOffset? scheduledFor = null
    ) =>
        new()
        {
            Kind = kind,
            Trigger = trigger,
            RequestedBy = requestedBy,
            ScheduledFor = scheduledFor,
            QueuedAt = now,
        };

    /// <summary>Starts (or, after a worker died, starts over) the check.</summary>
    public void Start(DateTimeOffset now, TimeSpan lease)
    {
        Status = IntegrityCheckStatus.Running;
        StartedAt = now;
        LockedUntil = now + lease;
        FilesTotal = FilesChecked = Missing = Changed = ExtraFiles = CountsFixed = 0;
        BytesTotal = BytesChecked = ExtraBytes = 0;
        Error = null;
    }

    public void Total(int files, long bytes)
    {
        FilesTotal = files;
        BytesTotal = bytes;
    }

    /// <summary>Records progress and renews the claim.</summary>
    public void Progress(int filesChecked, long bytesChecked, DateTimeOffset now, TimeSpan lease)
    {
        FilesChecked = filesChecked;
        BytesChecked = bytesChecked;
        LockedUntil = now + lease;
    }

    public void Found(int missing, int changed, int extraFiles, long extraBytes, int countsFixed)
    {
        Missing = missing;
        Changed = changed;
        ExtraFiles = extraFiles;
        ExtraBytes = extraBytes;
        CountsFixed = countsFixed;
    }

    public void Finish(DateTimeOffset now, bool stopped)
    {
        Status = stopped ? IntegrityCheckStatus.Stopped : IntegrityCheckStatus.Done;
        FinishedAt = now;
        LockedUntil = null;
    }

    public void Fail(DateTimeOffset now, string error)
    {
        Status = IntegrityCheckStatus.Failed;
        FinishedAt = now;
        LockedUntil = null;
        Error = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
    }

    /// <summary>Hands a started check back to the queue, e.g. when the worker shuts down; it starts over later.</summary>
    public void Release()
    {
        Status = IntegrityCheckStatus.Queued;
        LockedUntil = null;
    }

    /// <summary>Stops a queued check at once; a running one stops at the worker's next file.</summary>
    public void RequestStop(DateTimeOffset now)
    {
        if (Status == IntegrityCheckStatus.Queued)
        {
            Finish(now, stopped: true);
        }
        else
        {
            StopRequested = true;
        }
    }

    public void ExtraRemoved(Guid adminId, DateTimeOffset now)
    {
        ExtraRemovedBy = adminId;
        ExtraRemovedAt = now;
    }

    public void Dismiss() => Dismissed = true;
}

public enum IntegrityProblemKind
{
    Missing,
    Changed,
    Extra,
}

/// <summary>
/// One thing a check found. Missing and changed files name their blob, so the page can say which people's files and
/// versions use it; extra files only have their place on the disk.
/// </summary>
public sealed class IntegrityProblem
{
    public long Id { get; init; }
    public required Guid CheckId { get; init; }
    public required IntegrityProblemKind Kind { get; init; }

    /// <summary>The blob's owner, for missing and changed files.</summary>
    public Guid? OwnerId { get; init; }
    public byte[]? Hash { get; init; }

    /// <summary>Where the file is or should be, relative to the originals folder: <c>blobs/{owner id}/ab/cd/…</c>.</summary>
    public required string Path { get; init; }

    /// <summary>The recorded size, or an extra file's size on the disk.</summary>
    public required long Size { get; init; }

    /// <summary>The size on the disk, when it differs from <see cref="Size"/>.</summary>
    public long? ActualSize { get; init; }

    /// <summary>An extra file's modified time on the disk.</summary>
    public DateTimeOffset? ModifiedAt { get; init; }
}
