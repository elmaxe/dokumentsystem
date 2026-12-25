using Dokument.Application.Files;
using Dokument.Domain.Audit;
using Dokument.Domain.Backups;
using Dokument.Domain.Exports;
using Dokument.Domain.Files;
using Dokument.Domain.Filing;
using Dokument.Domain.Identity;
using Dokument.Domain.Integrity;
using Dokument.Domain.Jobs;
using Dokument.Domain.Previews;
using Dokument.Domain.Search;
using Dokument.Domain.Sharing;
using Dokument.Domain.Tags;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Dokument.Infrastructure.Persistence;

public sealed class DokumentDbContext(DbContextOptions<DokumentDbContext> options)
    : DbContext(options)
{
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Node> Nodes => Set<Node>();
    public DbSet<FileVersion> FileVersions => Set<FileVersion>();
    public DbSet<Blob> Blobs => Set<Blob>();
    public DbSet<Upload> Uploads => Set<Upload>();
    public DbSet<PdfOperation> PdfOperations => Set<PdfOperation>();
    public DbSet<FileOrigin> FileOrigins => Set<FileOrigin>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<BlobPreview> BlobPreviews => Set<BlobPreview>();
    public DbSet<Rendition> Renditions => Set<Rendition>();
    public DbSet<BlobMedia> BlobMedia => Set<BlobMedia>();
    public DbSet<Star> Stars => Set<Star>();
    public DbSet<RecentFile> RecentFiles => Set<RecentFile>();
    public DbSet<BlobContent> BlobContents => Set<BlobContent>();
    public DbSet<ContentPage> ContentPages => Set<ContentPage>();
    public DbSet<BlobMetadata> BlobMetadata => Set<BlobMetadata>();
    public DbSet<VersionDetails> VersionDetails => Set<VersionDetails>();
    public DbSet<NodeTag> NodeTags => Set<NodeTag>();
    public DbSet<NodeTagRemoval> NodeTagRemovals => Set<NodeTagRemoval>();
    public DbSet<BlobTag> BlobTags => Set<BlobTag>();
    public DbSet<TagRule> TagRules => Set<TagRule>();
    public DbSet<EffectiveTag> EffectiveTags => Set<EffectiveTag>();
    public DbSet<FilingRule> FilingRules => Set<FilingRule>();
    public DbSet<NodeFiling> NodeFilings => Set<NodeFiling>();
    public DbSet<Share> Shares => Set<Share>();
    public DbSet<Link> Links => Set<Link>();
    public DbSet<BlobTranscript> BlobTranscripts => Set<BlobTranscript>();
    public DbSet<Backup> Backups => Set<Backup>();
    public DbSet<IntegrityCheck> IntegrityChecks => Set<IntegrityCheck>();
    public DbSet<IntegrityProblem> IntegrityProblems => Set<IntegrityProblem>();
    public DbSet<Export> Exports => Set<Export>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("ltree");

        // NodeAccess's predicate, created in the AddSharing migration (docs/design.md §9).
        modelBuilder
            .HasDbFunction(typeof(NodeAccess).GetMethod(nameof(NodeAccess.SharedRole))!)
            .HasName("shared_role")
            .HasSchema("public")
            .HasParameter("path")
            .HasStoreType("ltree");

        modelBuilder.Entity<Share>(e =>
        {
            e.ToTable("shares");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.NodeId).HasColumnName("node_id");
            e.Property(s => s.GranteeUserId).HasColumnName("grantee_user_id");
            e.Property(s => s.Role).HasColumnName("role").HasConversion(LowercaseEnum<ShareRole>());
            e.Property(s => s.CreatedBy).HasColumnName("created_by");
            e.Property(s => s.CreatedAt).HasColumnName("created_at");
            e.Property(s => s.SeenAt).HasColumnName("seen_at");
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(s => s.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(s => s.GranteeUserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(s => s.CreatedBy)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(s => new { s.NodeId, s.GranteeUserId }).IsUnique();
            e.HasIndex(s => s.GranteeUserId);
        });

        modelBuilder.Entity<Link>(e =>
        {
            e.ToTable("links");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id");
            e.Property(l => l.NodeId).HasColumnName("node_id");
            e.Property(l => l.Token)
                .HasColumnName("token")
                .HasConversion(t => t.Value, v => LinkToken.Parse(v));
            e.Property(l => l.AllowDownload).HasColumnName("allow_download");
            e.Property(l => l.PasswordHash)
                .HasColumnName("password_hash")
                .HasConversion(h => h!.ToBytes(), b => PasswordHash.FromBytes(b));
            e.Property(l => l.ExpiresAt).HasColumnName("expires_at");
            e.Property(l => l.CreatedBy).HasColumnName("created_by");
            e.Property(l => l.CreatedAt).HasColumnName("created_at");
            e.Property(l => l.RevokedAt).HasColumnName("revoked_at");
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(l => l.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(l => l.CreatedBy)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(l => l.Token).IsUnique();

            // One working link per node; turned-off ones stay for the audit trail.
            e.HasIndex(l => l.NodeId).IsUnique().HasFilter("revoked_at IS NULL");
        });

        modelBuilder.Entity<Setting>(e =>
        {
            e.ToTable("settings");
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasColumnName("key");
            e.Property(s => s.Value).HasColumnName("value").HasColumnType("jsonb");
            e.Property(s => s.UpdatedBy).HasColumnName("updated_by");
            e.Property(s => s.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("users");
            e.HasKey(u => u.Id);
            e.Property(u => u.Id).HasColumnName("id");
            e.Property(u => u.OidcIssuer).HasColumnName("oidc_issuer");
            e.Property(u => u.OidcSubject).HasColumnName("oidc_subject");
            e.Property(u => u.Email).HasColumnName("email");
            e.Property(u => u.DisplayName).HasColumnName("display_name");
            e.Property(u => u.Role).HasColumnName("role").HasConversion(LowercaseEnum<UserRole>());
            e.Property(u => u.QuotaBytes).HasColumnName("quota_bytes");
            e.Property(u => u.QuotaUnlimited).HasColumnName("quota_unlimited");
            e.Property(u => u.QuotaSource)
                .HasColumnName("quota_source")
                .HasConversion(LowercaseEnum<QuotaSource>());
            e.Ignore(u => u.Quota);
            e.Property(u => u.UsedBytes).HasColumnName("used_bytes");
            e.Property(u => u.ReservedBytes).HasColumnName("reserved_bytes");
            e.Property(u => u.Locale)
                .HasColumnName("locale")
                .HasConversion(l => l!.Code, v => UiLanguage.TryParse(v));
            e.Property(u => u.ShowSeconds).HasColumnName("show_seconds");
            e.Property(u => u.PictureUrl).HasColumnName("picture_url");
            e.Property(u => u.AvatarVersion).HasColumnName("avatar_version");
            e.Property(u => u.AvatarSource).HasColumnName("avatar_source");
            e.Property(u => u.AvatarETag).HasColumnName("avatar_etag");
            e.Ignore(u => u.Avatar);
            e.Property(u => u.CreatedAt).HasColumnName("created_at");
            e.Property(u => u.LastLoginAt).HasColumnName("last_login_at");
            e.Property(u => u.DisabledAt).HasColumnName("disabled_at");
            e.HasIndex(u => new { u.OidcIssuer, u.OidcSubject }).IsUnique();
        });

        modelBuilder.Entity<Session>(e =>
        {
            e.ToTable("sessions");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.UserId).HasColumnName("user_id");
            e.Property(s => s.Kind)
                .HasColumnName("kind")
                .HasConversion(LowercaseEnum<SessionKind>());
            e.Property(s => s.TokenHash).HasColumnName("token_hash");
            e.Property(s => s.DeviceName)
                .HasColumnName("device_name")
                .HasConversion(d => d!.Value, v => DeviceName.From(v));
            e.Property(s => s.CreatedAt).HasColumnName("created_at");
            e.Property(s => s.LastSeenAt).HasColumnName("last_seen_at");
            e.Property(s => s.ExpiresAt).HasColumnName("expires_at");
            e.Property(s => s.RevokedAt).HasColumnName("revoked_at");
            e.Property(s => s.IdToken).HasColumnName("id_token");
            e.HasIndex(s => s.TokenHash).IsUnique();
            e.HasIndex(s => s.UserId);
            e.HasOne(s => s.User)
                .WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        ConfigureFiles(modelBuilder);
        ConfigureJobs(modelBuilder);
        ConfigureBackups(modelBuilder);
        ConfigureIntegrity(modelBuilder);
        ConfigureExports(modelBuilder);
        ConfigurePreviews(modelBuilder);
        ConfigureSearch(modelBuilder);
        ConfigureTags(modelBuilder);
        ConfigureFiling(modelBuilder);
    }

    private static readonly ValueConverter<ContentHash, byte[]> ContentHashConverter = new(
        h => h.ToArray(),
        v => ContentHash.FromBytes(v)
    );

    private static void ConfigureJobs(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Job>(e =>
        {
            e.ToTable("jobs");
            e.HasKey(j => j.Id);
            e.Property(j => j.Id).HasColumnName("id");
            e.Property(j => j.Type)
                .HasColumnName("type")
                .HasConversion(t => t.Name, v => JobType.From(v));
            e.Property(j => j.Subject).HasColumnName("subject");
            e.Property(j => j.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<JobStatus>());
            e.Property(j => j.Priority).HasColumnName("priority").HasConversion<int>();
            e.Property(j => j.Attempts).HasColumnName("attempts");
            e.Property(j => j.RunAfter).HasColumnName("run_after");
            e.Property(j => j.LockedBy).HasColumnName("locked_by");
            e.Property(j => j.LockedUntil).HasColumnName("locked_until");
            e.Property(j => j.LastError).HasColumnName("last_error");
            e.Property(j => j.CreatedAt).HasColumnName("created_at");
            e.Property(j => j.FinishedAt).HasColumnName("finished_at");
            e.Property(j => j.StartedAt).HasColumnName("started_at");
            e.Property(j => j.TraceParent).HasColumnName("trace_parent");

            // The claim query's index: what is due, best first. Finished jobs stay out of it.
            e.HasIndex(j => new
                {
                    j.Type,
                    j.Priority,
                    j.RunAfter,
                })
                .HasFilter("status IN ('queued', 'running')")
                .HasDatabaseName("ix_jobs_due");
            e.HasIndex(j => new { j.Type, j.Subject });
        });
    }

    private static void ConfigureBackups(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Backup>(e =>
        {
            e.ToTable("backups");
            e.HasKey(b => b.Id);
            e.Property(b => b.Id).HasColumnName("id");
            e.Property(b => b.Trigger)
                .HasColumnName("trigger")
                .HasConversion(LowercaseEnum<BackupTrigger>());
            e.Property(b => b.RequestedBy).HasColumnName("requested_by");
            e.Property(b => b.ScheduledFor).HasColumnName("scheduled_for");
            e.Property(b => b.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<BackupStatus>());
            e.Property(b => b.QueuedAt).HasColumnName("queued_at");
            e.Property(b => b.StartedAt).HasColumnName("started_at");
            e.Property(b => b.FinishedAt).HasColumnName("finished_at");
            e.Property(b => b.LockedUntil).HasColumnName("locked_until");
            e.Property(b => b.Name).HasColumnName("name");
            e.Property(b => b.DatabaseBytes).HasColumnName("database_bytes");
            e.Property(b => b.ManifestBytes).HasColumnName("manifest_bytes");
            e.Property(b => b.Error)
                .HasColumnName("error")
                .HasConversion(
                    new ValueConverter<BackupError?, string?>(
                        v => v == null ? null : SnakeCase(v.Value.ToString()),
                        v => v == null ? null : Enum.Parse<BackupError>(v.Replace("_", ""), true)
                    )
                );
            e.Property(b => b.ErrorDetail).HasColumnName("error_detail");
            e.Property(b => b.Dismissed).HasColumnName("dismissed");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(b => b.RequestedBy)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(b => b.ScheduledFor).IsUnique();
            e.HasIndex(b => b.QueuedAt);
        });
    }

    private static void ConfigureIntegrity(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IntegrityCheck>(e =>
        {
            e.ToTable("integrity_checks");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Kind)
                .HasColumnName("kind")
                .HasConversion(LowercaseEnum<IntegrityCheckKind>());
            e.Property(c => c.Trigger)
                .HasColumnName("trigger")
                .HasConversion(LowercaseEnum<IntegrityCheckTrigger>());
            e.Property(c => c.RequestedBy).HasColumnName("requested_by");
            e.Property(c => c.ScheduledFor).HasColumnName("scheduled_for");
            e.Property(c => c.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<IntegrityCheckStatus>());
            e.Property(c => c.QueuedAt).HasColumnName("queued_at");
            e.Property(c => c.StartedAt).HasColumnName("started_at");
            e.Property(c => c.FinishedAt).HasColumnName("finished_at");
            e.Property(c => c.LockedUntil).HasColumnName("locked_until");
            e.Property(c => c.StopRequested).HasColumnName("stop_requested");
            e.Property(c => c.FilesTotal).HasColumnName("files_total");
            e.Property(c => c.FilesChecked).HasColumnName("files_checked");
            e.Property(c => c.BytesTotal).HasColumnName("bytes_total");
            e.Property(c => c.BytesChecked).HasColumnName("bytes_checked");
            e.Property(c => c.Missing).HasColumnName("missing");
            e.Property(c => c.Changed).HasColumnName("changed");
            e.Property(c => c.ExtraFiles).HasColumnName("extra_files");
            e.Property(c => c.ExtraBytes).HasColumnName("extra_bytes");
            e.Property(c => c.CountsFixed).HasColumnName("counts_fixed");
            e.Property(c => c.ExtraRemovedBy).HasColumnName("extra_removed_by");
            e.Property(c => c.ExtraRemovedAt).HasColumnName("extra_removed_at");
            e.Property(c => c.Error).HasColumnName("error");
            e.Property(c => c.Dismissed).HasColumnName("dismissed");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(c => c.RequestedBy)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(c => c.ExtraRemovedBy)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(c => c.ScheduledFor).IsUnique();
            e.HasIndex(c => c.QueuedAt);
        });

        modelBuilder.Entity<IntegrityProblem>(e =>
        {
            e.ToTable("integrity_problems");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(p => p.CheckId).HasColumnName("check_id");
            e.Property(p => p.Kind)
                .HasColumnName("kind")
                .HasConversion(LowercaseEnum<IntegrityProblemKind>());
            e.Property(p => p.OwnerId).HasColumnName("owner_id");
            e.Property(p => p.Hash).HasColumnName("hash");
            e.Property(p => p.Path).HasColumnName("path");
            e.Property(p => p.Size).HasColumnName("size");
            e.Property(p => p.ActualSize).HasColumnName("actual_size");
            e.Property(p => p.ModifiedAt).HasColumnName("modified_at");
            e.HasOne<IntegrityCheck>()
                .WithMany()
                .HasForeignKey(p => p.CheckId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(p => new { p.CheckId, p.Kind });
        });
    }

    private static void ConfigureExports(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Export>(e =>
        {
            e.ToTable("exports");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Trigger)
                .HasColumnName("trigger")
                .HasConversion(LowercaseEnum<ExportTrigger>());
            e.Property(x => x.RequestedBy).HasColumnName("requested_by");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.IncludeVersions).HasColumnName("include_versions");
            e.Property(x => x.AfterBackupId).HasColumnName("after_backup_id");
            e.Property(x => x.Folder).HasColumnName("folder");
            e.Property(x => x.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<ExportStatus>());
            e.Property(x => x.QueuedAt).HasColumnName("queued_at");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.FinishedAt).HasColumnName("finished_at");
            e.Property(x => x.LockedUntil).HasColumnName("locked_until");
            e.Property(x => x.StopRequested).HasColumnName("stop_requested");
            e.Property(x => x.FilesTotal).HasColumnName("files_total");
            e.Property(x => x.FilesDone).HasColumnName("files_done");
            e.Property(x => x.BytesTotal).HasColumnName("bytes_total");
            e.Property(x => x.BytesDone).HasColumnName("bytes_done");
            e.Property(x => x.Copied).HasColumnName("copied");
            e.Property(x => x.Removed).HasColumnName("removed");
            e.Property(x => x.Skipped).HasColumnName("skipped");
            e.Property(x => x.SkippedFiles).HasColumnName("skipped_files");
            e.Property(x => x.Error).HasColumnName("error");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(x => x.RequestedBy)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Backup>()
                .WithMany()
                .HasForeignKey(x => x.AfterBackupId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.AfterBackupId).IsUnique();
            e.HasIndex(x => x.QueuedAt);
        });
    }

    private static string SnakeCase(string name) =>
        string.Concat(
            name.Select(
                (c, i) =>
                    i > 0 && char.IsUpper(c)
                        ? "_" + char.ToLowerInvariant(c)
                        : char.ToLowerInvariant(c).ToString()
            )
        );

    private static void ConfigurePreviews(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BlobPreview>(e =>
        {
            e.ToTable("blob_previews");
            e.HasKey(p => p.BlobHash);
            e.Property(p => p.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(p => p.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<PreviewStatus>());
            e.Property(p => p.PipelineVersion).HasColumnName("pipeline_version");
            e.Property(p => p.Width).HasColumnName("width");
            e.Property(p => p.Height).HasColumnName("height");
            e.Property(p => p.PageCount).HasColumnName("page_count");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<Rendition>(e =>
        {
            e.ToTable("renditions");
            e.HasKey(r => new { r.BlobHash, r.Kind });
            e.Property(r => r.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(r => r.Kind)
                .HasColumnName("kind")
                .HasConversion(k => k.Key(), v => RenditionKinds.FromKey(v));
            e.Property(r => r.StorageKey)
                .HasColumnName("storage_key")
                .HasConversion(k => k.Value, v => DerivedKey.From(v));
            e.Property(r => r.MimeType).HasColumnName("mime_type");
            e.Property(r => r.Width).HasColumnName("width");
            e.Property(r => r.Height).HasColumnName("height");
            e.Property(r => r.Count).HasColumnName("count");
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<BlobMedia>(e =>
        {
            e.ToTable("blob_media");
            e.HasKey(m => m.BlobHash);
            e.Property(m => m.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(m => m.Container).HasColumnName("container");
            e.Property(m => m.DurationSeconds).HasColumnName("duration_seconds");
            e.Property(m => m.HasVideo).HasColumnName("has_video");
            e.Property(m => m.HasAudio).HasColumnName("has_audio");
            e.Property(m => m.VideoCodec).HasColumnName("video_codec");
            e.Property(m => m.AudioCodec).HasColumnName("audio_codec");
            e.Property(m => m.Width).HasColumnName("width");
            e.Property(m => m.Height).HasColumnName("height");
            e.Property(m => m.Plan)
                .HasColumnName("plan")
                .HasConversion(LowercaseEnum<PlaybackPlan>());
            e.Property(m => m.HasCover).HasColumnName("has_cover");
            e.Property(m => m.HasWaveform).HasColumnName("has_waveform");
            e.Property(m => m.CopyStatus)
                .HasColumnName("copy_status")
                .HasConversion(LowercaseEnum<CopyStatus>());
            e.Property(m => m.CopyProgress).HasColumnName("copy_progress");
            e.Property(m => m.CopyError).HasColumnName("copy_error");
            e.Property(m => m.UpdatedAt).HasColumnName("updated_at");
        });
    }

    private static void ConfigureSearch(ModelBuilder modelBuilder)
    {
        // Text and metadata belong to the bytes, like renditions, so they are keyed by hash with no foreign key; the
        // purge removes them with the last copy (§12). The BM25 indexes are created in SQL by the migration (§13.1).
        modelBuilder.Entity<BlobContent>(e =>
        {
            e.ToTable("blob_contents");
            e.HasKey(c => c.BlobHash);
            e.Property(c => c.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(c => c.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<ContentStatus>());
            e.Property(c => c.PipelineVersion).HasColumnName("pipeline_version");
            e.Property(c => c.PageCount).HasColumnName("page_count");
            e.Property(c => c.OcrSkipped).HasColumnName("ocr_skipped");
            e.Property(c => c.OcrEngine).HasColumnName("ocr_engine");
            e.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<ContentPage>(e =>
        {
            e.ToTable("content_pages");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(p => p.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(p => p.PageNo).HasColumnName("page_no");
            e.Property(p => p.Source)
                .HasColumnName("source")
                .HasConversion(LowercaseEnum<PageSource>());
            e.Property(p => p.VersionId).HasColumnName("version_id");
            e.Property(p => p.Text).HasColumnName("text");
            e.Property(p => p.Words).HasColumnName("words").HasColumnType("jsonb");
            e.Property(p => p.StartMs).HasColumnName("start_ms");
            e.Property(p => p.EndMs).HasColumnName("end_ms");
            e.Property(p => p.EditedBy).HasColumnName("edited_by");
            e.Property(p => p.EditedAt).HasColumnName("edited_at");

            // Read pages are one per blob and number; corrections one per version and number (§13.5). A correction
            // goes with its version when the purge removes it.
            e.HasIndex(p => new { p.BlobHash, p.PageNo })
                .IsUnique()
                .HasFilter("version_id IS NULL");
            e.HasIndex(p => new { p.VersionId, p.PageNo })
                .IsUnique()
                .HasFilter("version_id IS NOT NULL");
            e.HasOne<FileVersion>()
                .WithMany()
                .HasForeignKey(p => p.VersionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VersionDetails>(e =>
        {
            e.ToTable("version_details");
            e.HasKey(d => d.VersionId);
            e.Property(d => d.VersionId).HasColumnName("version_id");
            e.Property(d => d.Title).HasColumnName("title");
            e.Property(d => d.Description).HasColumnName("description");
            e.Property(d => d.TakenAt).HasColumnName("taken_at");
            e.Property(d => d.TakenPrecision)
                .HasColumnName("taken_precision")
                .HasConversion(LowercaseEnum<DatePrecision>());
            e.Ignore(d => d.Taken);
            e.Property(d => d.EditedBy).HasColumnName("edited_by");
            e.Property(d => d.EditedAt).HasColumnName("edited_at");
            e.Ignore(d => d.IsEmpty);
            e.Ignore(d => d.SearchText);
            e.HasOne<FileVersion>()
                .WithOne()
                .HasForeignKey<VersionDetails>(d => d.VersionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BlobTranscript>(e =>
        {
            e.ToTable("blob_transcripts");
            e.HasKey(t => t.BlobHash);
            e.Property(t => t.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(t => t.Status)
                .HasColumnName("status")
                .HasConversion(LowercaseEnum<TranscriptStatus>());
            e.Property(t => t.Language).HasColumnName("language");
            e.Property(t => t.Model).HasColumnName("model");
            e.Property(t => t.Engine).HasColumnName("engine");
            e.Property(t => t.DurationMs).HasColumnName("duration_ms");
            e.Property(t => t.DoneMs).HasColumnName("done_ms");
            e.Property(t => t.Error).HasColumnName("error");
            e.Property(t => t.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<BlobMetadata>(e =>
        {
            e.ToTable("blob_metadata");
            e.HasKey(m => m.BlobHash);
            e.Property(m => m.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(m => m.PipelineVersion).HasColumnName("pipeline_version");
            e.Property(m => m.TakenAt).HasColumnName("taken_at");
            e.Property(m => m.TakenOffsetMinutes).HasColumnName("taken_offset_minutes");
            e.Property(m => m.Camera).HasColumnName("camera");
            e.Property(m => m.DurationSeconds).HasColumnName("duration_seconds");
            e.Property(m => m.Latitude).HasColumnName("latitude");
            e.Property(m => m.Longitude).HasColumnName("longitude");
            e.Property(m => m.Tags).HasColumnName("tags").HasColumnType("jsonb");
            e.Property(m => m.Readable).HasColumnName("readable");
            e.Property(m => m.UpdatedAt).HasColumnName("updated_at");
        });
    }

    private static void ConfigureTags(ModelBuilder modelBuilder)
    {
        // Tags (docs/design.md §13.4). People's tags and removals belong to the file; automatic tags belong to the
        // bytes, keyed by hash with no foreign key, like text. The effective_node_tags view (created in SQL by the
        // migration) is what a file shows.
        var tagName = new ValueConverter<TagName, string>(t => t.Value, v => TagName.From(v));

        modelBuilder.Entity<NodeTag>(e =>
        {
            e.ToTable("node_tags");
            e.HasKey(t => new { t.NodeId, t.TagKey });
            e.Property(t => t.NodeId).HasColumnName("node_id");
            e.Property(t => t.Tag).HasColumnName("tag").HasConversion(tagName);
            e.Property(t => t.TagKey).HasColumnName("tag_key");
            e.Property(t => t.AddedBy).HasColumnName("added_by");
            e.Property(t => t.AddedAt).HasColumnName("added_at");
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(t => t.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => t.TagKey);
        });

        modelBuilder.Entity<NodeTagRemoval>(e =>
        {
            e.ToTable("node_tag_removals");
            e.HasKey(t => new { t.NodeId, t.TagKey });
            e.Property(t => t.NodeId).HasColumnName("node_id");
            e.Property(t => t.Tag).HasColumnName("tag").HasConversion(tagName);
            e.Property(t => t.TagKey).HasColumnName("tag_key");
            e.Property(t => t.RemovedBy).HasColumnName("removed_by");
            e.Property(t => t.RemovedAt).HasColumnName("removed_at");
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(t => t.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BlobTag>(e =>
        {
            e.ToTable("blob_tags");
            e.HasKey(t => new { t.BlobHash, t.TagKey });
            e.Property(t => t.BlobHash)
                .HasColumnName("blob_hash")
                .HasConversion(ContentHashConverter);
            e.Property(t => t.Tag).HasColumnName("tag").HasConversion(tagName);
            e.Property(t => t.TagKey).HasColumnName("tag_key");
            e.Property(t => t.Source)
                .HasColumnName("source")
                .HasConversion(LowercaseEnum<TagSource>());
            e.Property(t => t.RuleId).HasColumnName("rule_id");
            e.Property(t => t.CreatedAt).HasColumnName("created_at");
            e.HasIndex(t => t.RuleId);
            e.HasIndex(t => t.TagKey);
        });

        modelBuilder.Entity<TagRule>(e =>
        {
            e.ToTable("tag_rules");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Tag).HasColumnName("tag").HasConversion(tagName);
            e.Property(r => r.TagKey).HasColumnName("tag_key");
            e.Property(r => r.Words)
                .HasColumnName("words")
                .HasConversion(w => w.Value, v => TagRuleWords.From(v));
            e.Property(r => r.Enabled).HasColumnName("enabled");
            e.Property(r => r.CreatedBy).HasColumnName("created_by");
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.Property(r => r.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(r => r.TagKey).IsUnique();
        });

        modelBuilder.Entity<EffectiveTag>(e =>
        {
            e.ToView("effective_node_tags");
            e.HasNoKey();
            e.Property(t => t.NodeId).HasColumnName("node_id");
            e.Property(t => t.Tag).HasColumnName("tag");
            e.Property(t => t.TagKey).HasColumnName("tag_key");
            e.Property(t => t.Source)
                .HasColumnName("source")
                .HasConversion(LowercaseEnum<TagSource>());
            e.Property(t => t.RuleId).HasColumnName("rule_id");
            e.Property(t => t.Since).HasColumnName("since");
        });
    }

    private static void ConfigureFiling(ModelBuilder modelBuilder)
    {
        // Filing rules (docs/design.md §13.6): each person's own, and one row per file a rule moved, so it moves once.
        modelBuilder.Entity<FilingRule>(e =>
        {
            e.ToTable("filing_rules");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.OwnerId).HasColumnName("owner_id");
            e.Property(r => r.Tag)
                .HasColumnName("tag")
                .HasConversion(t => t.Value, v => TagName.From(v));
            e.Property(r => r.TagKey).HasColumnName("tag_key");
            e.Property(r => r.Folder)
                .HasColumnName("folder_template")
                .HasConversion(f => f.Value, v => FolderTemplate.From(v));
            e.Property(r => r.Position).HasColumnName("position");
            e.Property(r => r.Enabled).HasColumnName("enabled");
            e.Property(r => r.ActiveSince).HasColumnName("active_since");
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.Property(r => r.UpdatedAt).HasColumnName("updated_at");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(r => r.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.OwnerId, r.TagKey }).IsUnique();
        });

        modelBuilder.Entity<NodeFiling>(e =>
        {
            e.ToTable("node_filings");
            e.HasKey(f => f.NodeId);
            e.Property(f => f.NodeId).HasColumnName("node_id");
            e.Property(f => f.RuleId).HasColumnName("rule_id");
            e.Property(f => f.Tag).HasColumnName("tag");
            e.Property(f => f.FromFolderId).HasColumnName("from_folder_id");
            e.Property(f => f.ToFolderId).HasColumnName("to_folder_id");
            e.Property(f => f.FiledAt).HasColumnName("filed_at");
            e.Property(f => f.UndoneAt).HasColumnName("undone_at");
            e.Property(f => f.Skipped).HasColumnName("skipped");
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(f => f.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FilingRule>()
                .WithMany()
                .HasForeignKey(f => f.RuleId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(f => f.RuleId);
            e.HasIndex(f => f.FiledAt);
        });
    }

    private static void ConfigureFiles(ModelBuilder modelBuilder)
    {
        var nodeName = new ValueConverter<NodeName, string>(n => n.Value, v => NodeName.From(v));
        var contentHash = ContentHashConverter;

        modelBuilder.Entity<Node>(e =>
        {
            e.ToTable("nodes");
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id");
            e.Property(n => n.OwnerId).HasColumnName("owner_id");
            e.Property(n => n.ParentId).HasColumnName("parent_id");
            e.Property(n => n.Kind).HasColumnName("kind").HasConversion(LowercaseEnum<NodeKind>());
            e.Property(n => n.Name).HasColumnName("name").HasConversion(nodeName);
            e.Property(n => n.NameKey).HasColumnName("name_key");
            e.Property(n => n.Path).HasColumnName("path").HasColumnType("ltree");
            e.Property(n => n.CurrentVersionId).HasColumnName("current_version_id");
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
            e.Property(n => n.ModifiedAt).HasColumnName("modified_at");
            e.Property(n => n.TrashedAt).HasColumnName("trashed_at");
            e.Property(n => n.TrashedRootId).HasColumnName("trashed_root_id");
            e.Property(n => n.TrashedBy).HasColumnName("trashed_by");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(n => n.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(n => n.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(n => n.CurrentVersion)
                .WithOne()
                .HasForeignKey<Node>(n => n.CurrentVersionId)
                .OnDelete(DeleteBehavior.Restrict);

            // Names are unique among the live children of a folder; the root (parent null) counts as one folder per owner.
            e.HasIndex(n => new
                {
                    n.OwnerId,
                    n.ParentId,
                    n.NameKey,
                })
                .IsUnique()
                .AreNullsDistinct(false)
                .HasFilter("trashed_at IS NULL");
            e.HasIndex(n => n.Path).HasMethod("gist");
        });

        modelBuilder.Entity<FileVersion>(e =>
        {
            e.ToTable("file_versions");
            e.HasKey(v => v.Id);
            e.Property(v => v.Id).HasColumnName("id");
            e.Property(v => v.NodeId).HasColumnName("node_id");
            e.Property(v => v.Number).HasColumnName("version_no");
            e.Property(v => v.BlobHash).HasColumnName("blob_hash").HasConversion(contentHash);
            e.Property(v => v.Size).HasColumnName("size");
            e.Property(v => v.MimeType).HasColumnName("mime_type");
            e.Property(v => v.OriginalName).HasColumnName("original_name").HasConversion(nodeName);
            e.Property(v => v.UploadedBy).HasColumnName("uploaded_by");
            e.Property(v => v.UploadedAt).HasColumnName("uploaded_at");
            e.Property(v => v.ClientModifiedAt).HasColumnName("client_modified_at");
            e.Property(v => v.RestoredFrom).HasColumnName("restored_from");
            e.Property(v => v.KeepForever).HasColumnName("keep_forever");
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(v => v.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(v => v.UploadedBy)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(v => new { v.NodeId, v.Number }).IsUnique();
            e.HasIndex(v => v.BlobHash);
        });

        modelBuilder.Entity<Blob>(e =>
        {
            // One row per owner's copy (§7). Versions, previews and renditions refer to blobs by hash alone, so they
            // have no foreign key here; the purge removes the renditions with the last copy.
            e.ToTable("blobs");
            e.HasKey(b => new { b.OwnerId, b.Hash });
            e.Property(b => b.OwnerId).HasColumnName("owner_id");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(b => b.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(b => b.Hash);
            e.Property(b => b.Hash).HasColumnName("hash").HasConversion(contentHash);
            e.Property(b => b.Size).HasColumnName("size");
            e.Property(b => b.StorageKey)
                .HasColumnName("storage_key")
                .HasConversion(k => k.Value, v => StorageKey.From(v));
            e.Property(b => b.RefCount).HasColumnName("ref_count");
            e.Property(b => b.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<Upload>(e =>
        {
            e.ToTable("uploads");
            e.HasKey(u => u.Id);
            e.Property(u => u.Id).HasColumnName("id");
            e.Property(u => u.UserId).HasColumnName("user_id");
            e.Property(u => u.OwnerId).HasColumnName("owner_id");
            e.Property(u => u.ParentId).HasColumnName("parent_id");
            e.Property(u => u.TargetNodeId).HasColumnName("target_node_id");
            e.Property(u => u.Name).HasColumnName("name").HasConversion(nodeName);
            e.Property(u => u.Size).HasColumnName("size");
            e.Property(u => u.Offset).HasColumnName("upload_offset");
            e.Property(u => u.ClaimedHash)
                .HasColumnName("claimed_hash")
                .HasConversion(contentHash!);
            e.Property(u => u.MimeType).HasColumnName("mime_type");
            e.Property(u => u.ClientModifiedAt).HasColumnName("client_modified_at");
            e.Property(u => u.OnConflict)
                .HasColumnName("on_conflict")
                .HasConversion(LowercaseEnum<NameConflictPolicy>());
            e.Property(u => u.CreatedAt).HasColumnName("created_at");
            e.Property(u => u.ExpiresAt).HasColumnName("expires_at");
            e.Property(u => u.ResultNodeId).HasColumnName("result_node_id");
            e.Property(u => u.CompletedAt).HasColumnName("completed_at");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(u => u.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(u => u.UserId);
            e.HasIndex(u => u.ExpiresAt);
        });

        modelBuilder.Entity<PdfOperation>(e =>
        {
            e.ToTable("pdf_operations");
            e.HasKey(o => o.Id);
            e.Property(o => o.Id).HasColumnName("id");
            e.Property(o => o.Kind)
                .HasColumnName("kind")
                .HasConversion(LowercaseEnum<PdfOperationKind>());
            e.Property(o => o.UserId).HasColumnName("user_id");
            e.Property(o => o.OwnerId).HasColumnName("owner_id");
            e.Property(o => o.FolderId).HasColumnName("folder_id");
            e.Property(o => o.NewFolderName)
                .HasColumnName("new_folder_name")
                .HasConversion(nodeName!);
            e.Property(o => o.TrashSources).HasColumnName("trash_sources");
            e.Property(o => o.Sources).HasColumnName("sources").AsJson();
            e.Property(o => o.Parts).HasColumnName("parts").AsJson();
            e.Property(o => o.State)
                .HasColumnName("state")
                .HasConversion(LowercaseEnum<PdfOperationState>());
            e.Property(o => o.PagesDone).HasColumnName("pages_done");
            e.Property(o => o.PagesTotal).HasColumnName("pages_total");
            e.Property(o => o.ReservedBytes).HasColumnName("reserved_bytes");
            e.Property(o => o.Made).HasColumnName("made").AsJson();
            e.Property(o => o.Results).HasColumnName("results").AsJson();
            e.Property(o => o.Error).HasColumnName("error");
            e.Property(o => o.CreatedAt).HasColumnName("created_at");
            e.Property(o => o.FinishedAt).HasColumnName("finished_at");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(o => o.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(o => new { o.UserId, o.CreatedAt });
        });

        modelBuilder.Entity<FileOrigin>(e =>
        {
            e.ToTable("file_origins");
            e.HasKey(o => new { o.VersionId, o.Position });
            e.Property(o => o.VersionId).HasColumnName("version_id");
            e.Property(o => o.Position).HasColumnName("position");
            e.Property(o => o.Kind)
                .HasColumnName("kind")
                .HasConversion(LowercaseEnum<PdfOperationKind>());
            e.Property(o => o.SourceNodeId).HasColumnName("source_node_id");
            e.Property(o => o.SourceName).HasColumnName("source_name").HasConversion(nodeName);
            e.Property(o => o.SourceFirst).HasColumnName("source_first");
            e.Property(o => o.SourceLast).HasColumnName("source_last");
            e.Property(o => o.First).HasColumnName("first_page");
            e.HasOne<FileVersion>()
                .WithMany()
                .HasForeignKey(o => o.VersionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Star>(e =>
        {
            e.ToTable("stars");
            e.HasKey(s => new { s.UserId, s.NodeId });
            e.Property(s => s.UserId).HasColumnName("user_id");
            e.Property(s => s.NodeId).HasColumnName("node_id");
            e.Property(s => s.StarredAt).HasColumnName("starred_at");
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(s => s.NodeId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.NodeId);
        });

        modelBuilder.Entity<RecentFile>(e =>
        {
            e.ToTable("recent_files");
            e.HasKey(r => new { r.UserId, r.NodeId });
            e.Property(r => r.UserId).HasColumnName("user_id");
            e.Property(r => r.NodeId).HasColumnName("node_id");
            e.Property(r => r.At).HasColumnName("at");
            e.Property(r => r.Action)
                .HasColumnName("action")
                .HasConversion(LowercaseEnum<RecentAction>());
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Node>()
                .WithMany()
                .HasForeignKey(r => r.NodeId)
                .OnDelete(DeleteBehavior.Cascade);

            // The Recent page reads one person's newest rows.
            e.HasIndex(r => new { r.UserId, r.At }).IsDescending(false, true);
            e.HasIndex(r => r.NodeId);
        });

        modelBuilder.Entity<AuditEvent>(e =>
        {
            // Partitioned by month on "at" (§18), so the key has to include it.
            e.ToTable("audit_events");
            e.HasKey(a => new { a.Id, a.At });
            e.Property(a => a.Id).HasColumnName("id");
            e.Property(a => a.At).HasColumnName("at");
            e.Property(a => a.ActorUserId).HasColumnName("actor_user_id");
            e.Property(a => a.ActorKind)
                .HasColumnName("actor_kind")
                .HasConversion(LowercaseEnum<AuditActorKind>());
            e.Property(a => a.Ip).HasColumnName("ip");
            e.Property(a => a.UserAgent).HasColumnName("user_agent");
            e.Property(a => a.Action).HasColumnName("action");
            e.Property(a => a.TargetNodeId).HasColumnName("target_node_id");
            e.Property(a => a.TargetVersionId).HasColumnName("target_version_id");
            e.Property(a => a.Details).HasColumnName("details").HasColumnType("jsonb");
            e.HasIndex(a => a.At);
            e.HasIndex(a => new { a.TargetNodeId, a.At });
        });
    }

    private static ValueConverter<T, string> LowercaseEnum<T>()
        where T : struct, Enum =>
        new(v => v.ToString().ToLowerInvariant(), v => Enum.Parse<T>(v, ignoreCase: true));
}
