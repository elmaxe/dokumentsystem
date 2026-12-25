import type {
  AdminAlerts,
  AdminSettings,
  Backups,
  BackupSettings,
  FileCheck,
  FileCheckSettings,
  ExportOverview,
  ExportSettings,
  AuditCategory,
  AuditPage,
  SystemStatus,
  AdminUser,
  CopyStats,
  MlEndpointStatus,
  StorageReport,
  TagRule,
  TagRulePreview,
  TextProgress,
  TranscriptionProgress,
} from "@dokument/api";
import { queryOptions } from "@tanstack/react-query";
import { api } from "../api";
import { send, unwrap } from "../files/drive";

export const adminSettingsQuery = queryOptions({
  queryKey: ["admin", "settings"],
  queryFn: (): Promise<AdminSettings> => unwrap(api.GET("/api/v1/admin/settings")),
});

export const adminUsersQuery = queryOptions({
  queryKey: ["admin", "users"],
  queryFn: (): Promise<AdminUser[]> => unwrap(api.GET("/api/v1/admin/users")),
});

export const storageReportQuery = queryOptions({
  queryKey: ["admin", "storage"],
  queryFn: (): Promise<StorageReport> => unwrap(api.GET("/api/v1/admin/storage")),
});

/** Checks every saved ML service on the server; slow ones take up to 5 s. */
export const mlStatusQuery = queryOptions({
  queryKey: ["admin", "ml", "status"],
  queryFn: (): Promise<MlEndpointStatus[]> => unwrap(api.GET("/api/v1/admin/ml/status")),
  refetchInterval: 60_000,
});

/** How far the worker is with reading text, refreshed while it has files waiting. */
export const textProgressQuery = queryOptions({
  queryKey: ["admin", "text-progress"],
  queryFn: (): Promise<TextProgress> => unwrap(api.GET("/api/v1/admin/text-recognition/progress")),
  refetchInterval: (query) => ((query.state.data?.waiting ?? 0) + (query.state.data?.running ?? 0) > 0 ? 5_000 : false),
});

/** Keyword rules (§13.4). Polled while one runs over every file, so its count fills in. */
export const tagRulesQuery = queryOptions({
  queryKey: ["admin", "tag-rules"],
  queryFn: async (): Promise<TagRule[]> => (await unwrap(api.GET("/api/v1/admin/tag-rules"))).rules,
  refetchInterval: (query) => (query.state.data?.some((rule) => rule.running) ? 2_000 : false),
});

/** Files per page in the rule preview. */
export const tagRulePreviewPage = 50;

/** Playable copies of videos, refreshed while some are still to make. */
export const videoCopiesQuery = queryOptions({
  queryKey: ["admin", "video-copies"],
  queryFn: (): Promise<CopyStats> => unwrap(api.GET("/api/v1/admin/videos/copies")),
  refetchInterval: (query) => ((query.state.data?.waiting ?? 0) > 0 ? 10_000 : false),
});

/** How far speech to text has come, refreshed while recordings are waiting or being listened to. */
export const transcriptionProgressQuery = queryOptions({
  queryKey: ["admin", "transcription-progress"],
  queryFn: (): Promise<TranscriptionProgress> => unwrap(api.GET("/api/v1/admin/transcription/progress")),
  refetchInterval: (query) => ((query.state.data?.waiting ?? 0) + (query.state.data?.running ?? 0) > 0 ? 10_000 : false),
});

/** Backups (§19), refreshed every few seconds while one is waiting or running. */
export const backupsQuery = queryOptions({
  queryKey: ["admin", "backups"],
  queryFn: (): Promise<Backups> => unwrap(api.GET("/api/v1/admin/backups")),
  refetchInterval: (query) =>
    query.state.data?.backups.some((b) => b.status === "queued" || b.status === "running") ? 2_000 : false,
});

/** The file check (§7), refreshed every few seconds while one is waiting or running. */
export const fileCheckQuery = queryOptions({
  queryKey: ["admin", "file-check"],
  queryFn: (): Promise<FileCheck> => unwrap(api.GET("/api/v1/admin/file-check")),
  refetchInterval: (query) =>
    query.state.data?.checks.some((c) => c.status === "queued" || c.status === "running") ? 2_000 : false,
});

/** The export (§7.1), refreshed every few seconds while one is waiting or running. */
export const exportQuery = queryOptions({
  queryKey: ["admin", "export"],
  queryFn: (): Promise<ExportOverview> => unwrap(api.GET("/api/v1/admin/export")),
  refetchInterval: (query) =>
    query.state.data?.exports.some((e) => e.status === "queued" || e.status === "running") ? 2_000 : false,
});

/** The System page (§22). */
export const systemQuery = queryOptions({
  queryKey: ["admin", "system"],
  queryFn: (): Promise<SystemStatus> => unwrap(api.GET("/api/v1/admin/system")),
  refetchInterval: 30_000,
});

/** The audit log's filters (§18). */
export type AuditFilters = { person: string; what: AuditCategory | ""; days: number | null; q: string };

export function auditParams(filters: AuditFilters, now: number) {
  return {
    person: filters.person || undefined,
    what: filters.what ? [filters.what] : undefined,
    from: filters.days ? new Date(now - filters.days * 86_400_000).toISOString() : undefined,
    q: filters.q.trim() || undefined,
  };
}

export function fetchAuditPage(filters: AuditFilters, now: number, before?: { at: string; id: string }): Promise<AuditPage> {
  return unwrap(
    api.GET("/api/v1/admin/audit", {
      params: { query: { ...auditParams(filters, now), before: before?.at, beforeId: before?.id } },
    }),
  );
}

/** The banners at the top of every admin page. */
export const adminAlertsQuery = queryOptions({
  queryKey: ["admin", "alerts"],
  queryFn: (): Promise<AdminAlerts> => unwrap(api.GET("/api/v1/admin/alerts")),
  refetchInterval: 60_000,
});

export const admin = {
  putBackups: (settings: BackupSettings) => unwrap(api.PUT("/api/v1/admin/settings/backups", { body: settings })),
  backUpNow: () => send(api.POST("/api/v1/admin/backups")),
  dismissBackup: (id: string) => send(api.POST("/api/v1/admin/backups/{id}/dismiss", { params: { path: { id } } })),
  putFileCheck: (settings: FileCheckSettings) => unwrap(api.PUT("/api/v1/admin/settings/file-check", { body: settings })),
  checkFilesNow: (kind: "quick" | "full") => send(api.POST("/api/v1/admin/file-check", { body: { kind } })),
  stopFileCheck: () => send(api.POST("/api/v1/admin/file-check/stop")),
  dismissFileCheck: (id: string) => send(api.POST("/api/v1/admin/file-check/{id}/dismiss", { params: { path: { id } } })),
  removeExtraFiles: (id: string) => unwrap(api.POST("/api/v1/admin/file-check/{id}/remove-extra", { params: { path: { id } } })),
  putExport: (settings: ExportSettings) => unwrap(api.PUT("/api/v1/admin/settings/export", { body: settings })),
  exportNow: (userId: string | null, includeVersions: boolean) =>
    send(api.POST("/api/v1/admin/export", { body: { userId, includeVersions } })),
  stopExport: () => send(api.POST("/api/v1/admin/export/stop")),
  putAudit: (keepMonths: number | null) => unwrap(api.PUT("/api/v1/admin/settings/audit", { body: { keepMonths } })),
  createTagRule: (tag: string, words: string, enabled: boolean) =>
    unwrap(api.POST("/api/v1/admin/tag-rules", { body: { tag, words, enabled } })),
  updateTagRule: (id: string, tag: string, words: string, enabled: boolean) =>
    unwrap(api.PUT("/api/v1/admin/tag-rules/{id}", { params: { path: { id } }, body: { tag, words, enabled } })),
  deleteTagRule: (id: string) => send(api.DELETE("/api/v1/admin/tag-rules/{id}", { params: { path: { id } } })),
  previewTagRule: (tag: string, words: string, offset: number): Promise<TagRulePreview> =>
    unwrap(
      api.POST("/api/v1/admin/tag-rules/preview", {
        body: { tag: tag || null, words, offset, limit: tagRulePreviewPage },
      }),
    ),
  putStorage: (defaultQuotaBytes: number | null) =>
    unwrap(api.PUT("/api/v1/admin/settings/storage", { body: { defaultQuotaBytes } })),
  putVersions: (keepDays: number, maxVersions: number) =>
    unwrap(api.PUT("/api/v1/admin/settings/versions", { body: { keepDays, maxVersions } })),
  putTrash: (keepDays: number) => unwrap(api.PUT("/api/v1/admin/settings/trash", { body: { keepDays } })),
  putMl: (endpoints: { url: string; apiKey: string | null; keepApiKey: boolean }[]) =>
    unwrap(api.PUT("/api/v1/admin/settings/ml", { body: { endpoints } })),
  putTextRecognition: (enabled: boolean) =>
    unwrap(api.PUT("/api/v1/admin/settings/text-recognition", { body: { enabled } })),
  putTranscription: (enabled: boolean, model: string, videos: boolean) =>
    unwrap(api.PUT("/api/v1/admin/settings/transcription", { body: { enabled, model, videos } })),
  rereadText: () => unwrap(api.POST("/api/v1/admin/text-recognition/reread")),
  redoTranscripts: () => unwrap(api.POST("/api/v1/admin/transcription/redo")),
  putVideos: (videos: AdminSettings["videos"]) => unwrap(api.PUT("/api/v1/admin/settings/videos", { body: videos })),
  putOffice: (gotenbergUrl: string | null) => unwrap(api.PUT("/api/v1/admin/settings/office", { body: { gotenbergUrl } })),
  testOffice: (url: string) => unwrap(api.POST("/api/v1/admin/office/test", { body: { url } })),
  deleteVideoCopies: () => unwrap(api.DELETE("/api/v1/admin/videos/copies")),
  putScanner: (address: string | null) => unwrap(api.PUT("/api/v1/admin/settings/scanner", { body: { address } })),
  testMl: (url: string, apiKey: string | null) => unwrap(api.POST("/api/v1/admin/ml/test", { body: { url, apiKey } })),
  testScanner: (address: string) => unwrap(api.POST("/api/v1/admin/scanner/test", { body: { address } })),
  putQuota: (id: string, kind: AdminUser["quota"]["kind"], bytes: number | null) =>
    unwrap(api.PUT("/api/v1/admin/users/{id}/quota", { params: { path: { id } }, body: { kind, bytes } })),
};

export const GiB = 1024 ** 3;

/** Bytes as the GiB number shown in a field: up to two decimals, no trailing zeros. */
export const toGib = (bytes: number) => String(Math.round((bytes / GiB) * 100) / 100);

/** The GiB a person typed, as bytes; null when it isn't a size above 0. */
export function parseGib(value: string): number | null {
  const number = Number(value.trim().replace(",", "."));
  return Number.isFinite(number) && number > 0 ? Math.round(number * GiB) : null;
}
