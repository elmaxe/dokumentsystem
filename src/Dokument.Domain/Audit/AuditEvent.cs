using System.Text.Json.Nodes;

namespace Dokument.Domain.Audit;

/// <summary>An append-only record of something a user or the system did (docs/design.md §18), written in the same transaction as the change.</summary>
public sealed class AuditEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset At { get; init; }
    public Guid? ActorUserId { get; init; }
    public AuditActorKind ActorKind { get; init; }
    public string? Ip { get; init; }
    public string? UserAgent { get; init; }
    public required string Action { get; init; }
    public Guid? TargetNodeId { get; init; }
    public Guid? TargetVersionId { get; init; }
    public JsonObject? Details { get; init; }
}

public enum AuditActorKind
{
    User,
    Link,
    System,
    ApiKey,
}

/// <summary>The audited actions. Preview opens are deliberately absent (§18, decision 3).</summary>
public static class AuditActions
{
    public const string FolderCreate = "folder.create";
    public const string FileUpload = "file.upload";
    public const string FileCopy = "file.copy";

    /// <summary>A new file made by merging PDFs (§8.4), naming its sources.</summary>
    public const string PdfMerge = "file.pdf_merge";

    /// <summary>A new file made by splitting a PDF (§8.4), naming the source and its pages.</summary>
    public const string PdfSplit = "file.pdf_split";
    public const string VersionUpload = "version.upload";
    public const string VersionRestore = "version.restore";
    public const string VersionKeepForever = "version.keep_forever";
    public const string NodeRename = "node.rename";
    public const string NodeMove = "node.move";
    public const string FileDetailsEdit = "file.details_edit";
    public const string FileTextEdit = "file.text_edit";
    public const string FileDownload = "file.download";
    public const string NodeTrash = "node.trash";
    public const string NodeRestore = "node.restore";
    public const string NodeDeleteForever = "node.delete_forever";
    public const string TrashEmpty = "trash.empty";

    /// <summary>Tags added to or removed from a file (§13.4), naming the tags.</summary>
    public const string FileTagsChange = "file.tags_change";

    /// <summary>The purge job removed trash past its retention (§12). Written by the system.</summary>
    public const string NodePurge = "node.purge";

    /// <summary>The purge job removed a version past the retention policy (§8.2). Written by the system.</summary>
    public const string VersionPurge = "version.purge";
    public const string SettingsChange = "settings.change";

    /// <summary>An admin clicked "Back up now" (§19). Scheduled backups aren't audited; the Storage page lists them.</summary>
    public const string BackupRequest = "backup.request";

    /// <summary>An admin clicked "Check now" on the file check (§7). Scheduled checks aren't audited.</summary>
    public const string FileCheckRequest = "file_check.request";

    /// <summary>An admin removed the extra files a file check found (§7), naming how many and their size.</summary>
    public const string FileCheckRemoveExtra = "file_check.remove_extra";

    /// <summary>An export started (§7.1), naming whose files and who asked. Written by the system, as is the finish.</summary>
    public const string ExportStart = "export.start";

    /// <summary>An export finished, stopped or failed, with how many files it copied, removed and skipped.</summary>
    public const string ExportFinish = "export.finish";
    public const string QuotaChange = "user.quota_change";

    /// <summary>An admin added, changed or deleted a keyword rule (§13.4).</summary>
    public const string TagRuleChange = "admin.tag_rule";

    /// <summary>The owner shared a file or folder with someone (§9), naming the person and the role.</summary>
    public const string ShareGrant = "share.grant";

    /// <summary>The owner changed someone's role on a share.</summary>
    public const string ShareChange = "share.change";

    /// <summary>The owner stopped sharing with someone.</summary>
    public const string ShareRevoke = "share.revoke";

    /// <summary>Someone left a share from Shared with me.</summary>
    public const string ShareLeave = "share.leave";

    /// <summary>The owner turned on a public link to a file or folder (§9), naming its settings.</summary>
    public const string LinkCreate = "link.create";

    /// <summary>The owner changed a public link's expiry, password or download setting.</summary>
    public const string LinkChange = "link.change";

    /// <summary>The owner turned a public link off.</summary>
    public const string LinkRevoke = "link.revoke";

    /// <summary>Someone opened a public link. Written with the link as the actor, never a person.</summary>
    public const string LinkAccess = "link.access";

    /// <summary>A person added, changed, reordered or deleted one of their own filing rules (§13.6).</summary>
    public const string FilingRuleChange = "filing_rule.change";
}
