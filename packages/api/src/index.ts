import createClient, { type Middleware } from "openapi-fetch";
import { liveClientHeader } from "./live";
import type { components, paths } from "./schema";

export * from "./live";

export type { components, paths };
export type ServerInfo = components["schemas"]["ServerInfo"];
export type AuthConfig = components["schemas"]["AuthConfig"];
export type CurrentSession = components["schemas"]["CurrentSession"];
export type UserProfile = components["schemas"]["UserProfile"];
export type SessionInfo = components["schemas"]["SessionInfo"];
export type NodeDto = components["schemas"]["NodeDto"];
export type NodeKind = components["schemas"]["NodeKind"];
export type PathEntry = components["schemas"]["PathEntry"];
export type FolderListing = components["schemas"]["FolderListing"];
export type NodeDetails = components["schemas"]["NodeDetails"];
export type VersionDto = components["schemas"]["VersionDto"];
export type DuplicateMatch = components["schemas"]["DuplicateMatch"];
export type DuplicateCheckResult = components["schemas"]["DuplicateCheckResult"];
export type NameConflictPolicy = components["schemas"]["NameConflictPolicy"];
export type FolderConflictPolicy = components["schemas"]["FolderConflictPolicy"];
export type FolderTreeEntry = components["schemas"]["FolderTreeEntry"];
export type StorageUsage = components["schemas"]["StorageUsage"];
export type TrashListing = components["schemas"]["TrashListing"];
export type TrashItem = components["schemas"]["TrashItem"];
export type RestoredItem = components["schemas"]["RestoredItem"];
export type StarredListing = components["schemas"]["StarredListing"];
export type StarredItem = components["schemas"]["StarredItem"];
export type RecentListing = components["schemas"]["RecentListing"];
export type RecentItem = components["schemas"]["RecentItem"];
export type RecentAction = components["schemas"]["RecentAction"];
export type ThumbnailState = components["schemas"]["ThumbnailState"];
export type AdminSettings = components["schemas"]["AdminSettingsDto"];
export type AdminUser = components["schemas"]["AdminUser"];
export type StorageReport = components["schemas"]["StorageReport"];
export type Backups = components["schemas"]["BackupsDto"];
export type Backup = components["schemas"]["BackupDto"];
export type BackupSettings = components["schemas"]["BackupSettingsDto"];
export type AdminAlerts = components["schemas"]["AdminAlertsDto"];
export type FileCheck = components["schemas"]["FileCheckDto"];
export type FileCheckRun = components["schemas"]["FileCheckRunDto"];
export type ExportOverview = components["schemas"]["ExportDto"];
export type ExportRun = components["schemas"]["ExportRunDto"];
export type ExportSettings = components["schemas"]["ExportSettingsDto"];
export type AuditPage = components["schemas"]["AuditPageDto"];
export type AuditEntry = components["schemas"]["AuditEntryDto"];
/** The audit log's "What" filter. */
export type AuditCategory = "files" | "sharing" | "admin";
export type SystemStatus = components["schemas"]["SystemDto"];
export type FileCheckSettings = components["schemas"]["FileCheckSettingsDto"];
export type DamagedFile = components["schemas"]["DamagedFileDto"];
export type MlEndpointStatus = components["schemas"]["MlEndpointStatus"];
export type MlEndpointUpdate = components["schemas"]["MlEndpointUpdate"];
export type ProbeResult = components["schemas"]["ProbeResult"];
export type Quota = components["schemas"]["QuotaDto"];
export type SearchResponse = components["schemas"]["SearchResponse"];
export type SearchResult = components["schemas"]["SearchResultDto"];
export type SearchSort = components["schemas"]["SearchSort"];
export type MatchSource = components["schemas"]["MatchSource"];
export type Snippet = components["schemas"]["SnippetDto"];
export type JobKind = components["schemas"]["JobKind"];
export type JobStatus = components["schemas"]["JobStatus"];
export type JobQueue = components["schemas"]["JobQueueDto"];
export type JobList = components["schemas"]["JobList"];
export type Job = components["schemas"]["JobDto"];
export type JobFile = components["schemas"]["JobFileDto"];
export type ActiveStep = components["schemas"]["ActiveStepDto"];
export type FileProcessing = components["schemas"]["FileProcessing"];
export type ProcessingStep = components["schemas"]["ProcessingStepDto"];
export type FileDetailsDto = components["schemas"]["FileDetailsDto"];
export type FileTextDto = components["schemas"]["FileTextDto"];
export type RecognizedWordsDto = components["schemas"]["RecognizedWordsDto"];
export type TextPage = components["schemas"]["TextPageDto"];
export type TakenDto = components["schemas"]["TakenDto"];
export type DetailField = components["schemas"]["DetailField"];
export type StepState = components["schemas"]["StepState"];
export type SuggestResponse = components["schemas"]["SuggestResponse"];
export type Suggestion = components["schemas"]["SuggestionDto"];
export type MatchesResponse = components["schemas"]["MatchesResponse"];
export type PageMatch = components["schemas"]["PageMatchDto"];
export type TextProgress = components["schemas"]["TextProgress"];
export type Tag = components["schemas"]["TagDto"];
export type TagSource = components["schemas"]["TagSource"];
export type FileTags = components["schemas"]["FileTags"];
export type TagSuggestion = components["schemas"]["TagSuggestion"];
export type TagRule = components["schemas"]["TagRuleDto"];
export type TagRulePreview = components["schemas"]["TagRulePreviewDto"];
export type TagRuleMatch = components["schemas"]["TagRuleMatchDto"];
export type FilingRule = components["schemas"]["FilingRuleDto"];
export type FilingPreview = components["schemas"]["FilingPreviewDto"];
export type FiledFile = components["schemas"]["FiledFileDto"];
export type CopyStats = components["schemas"]["CopyStats"];
export type MediaDto = components["schemas"]["MediaDto"];
export type Transcript = components["schemas"]["TranscriptDto"];
export type TranscriptLine = components["schemas"]["TranscriptLineDto"];
export type TranscriptState = components["schemas"]["TranscriptState"];
export type NodeRole = components["schemas"]["NodeRole"];
export type ShareRole = components["schemas"]["ShareRole"];
export type Person = components["schemas"]["PersonDto"];
export type Activity = components["schemas"]["ActivityDto"];
export type ActivityListing = components["schemas"]["ActivityListing"];
export type NodeAccess = components["schemas"]["AccessDto"];
export type AccessPerson = components["schemas"]["AccessPersonDto"];
export type SharedItem = components["schemas"]["SharedItemDto"];
export type ShareLinkDto = components["schemas"]["LinkDto"];
export type SaveLinkRequest = components["schemas"]["SaveLinkRequest"];
export type LinkPage = components["schemas"]["LinkPage"];
export type LinkFolder = components["schemas"]["LinkFolder"];
export type LinkNode = components["schemas"]["LinkNodeDto"];
export type LinkNodeDetails = components["schemas"]["LinkNodeDetails"];
export type TranscriptionSettings = components["schemas"]["TranscriptionSettingsDto"];
export type TranscriptionProgress = components["schemas"]["TranscriptionProgress"];
export type PdfInfo = components["schemas"]["PdfDto"];
export type PdfOperation = components["schemas"]["PdfOperationDto"];
export type PdfOperationKind = components["schemas"]["PdfOperationKind"];
export type PdfOperationState = components["schemas"]["PdfOperationState"];
export type PdfResult = components["schemas"]["PdfResultDto"];
export type PageSheets = components["schemas"]["PageSheetsDto"];
export type FileOrigin = components["schemas"]["FileOriginDto"];
export type OriginLine = components["schemas"]["OriginLineDto"];
export type OriginSourceState = components["schemas"]["OriginSourceState"];

/** The tus endpoint for resumable uploads (docs/design.md §8.1). */
export const uploadsPath = "/api/v1/uploads";

/** Set on the tus response that completes an upload: the id of the file it produced. */
export const uploadNodeIdHeader = "Dokument-Node-Id";

/** Where a file's original bytes are downloaded from: the current version unless one is given. Downloads are audited. */
export function contentUrl(nodeId: string, versionId?: string, baseUrl = ""): string {
  return `${baseUrl}/api/v1/nodes/${nodeId}/content${versionId ? `?versionId=${versionId}` : ""}`;
}

/**
 * A person's profile picture (§5.1), from the `avatar` their DTO carries; null when they have none and initials show
 * instead. The URL names the picture's version, so it can be cached for good.
 */
export function avatarUrl(personId: string, avatar: string | null | undefined, baseUrl = ""): string | null {
  return avatar ? `${baseUrl}/api/v1/people/${personId}/avatar?v=${encodeURIComponent(avatar)}` : null;
}

/**
 * A file's thumbnail: small (256 px) for lists or medium (640 px) for the grid. Pass the current version id so the
 * browser's cache follows new versions. Only ready once the node's `thumbnail` is "ready".
 */
export function thumbnailUrl(nodeId: string, versionId?: string | null, size: "small" | "medium" = "medium", baseUrl = ""): string {
  const query = new URLSearchParams({ ...(versionId ? { versionId } : {}), ...(size === "small" ? { size } : {}) }).toString();
  return `${baseUrl}/api/v1/nodes/${nodeId}/thumbnail${query ? `?${query}` : ""}`;
}

/** An audio file's waveform for the player (§14), once `media.hasWaveform`. Parse it with `parseWaveform`. Not audited. */
export function waveformUrl(nodeId: string, versionId?: string | null, baseUrl = ""): string {
  return `${baseUrl}/api/v1/nodes/${nodeId}/waveform${versionId ? `?versionId=${versionId}` : ""}`;
}

/**
 * What the viewer loads: a rendition for images browsers can't show, the playable copy of a video browsers can't
 * play, otherwise the original, inline. `original` asks for the original video even when there is a copy. Not audited.
 */
export function previewUrl(
  nodeId: string,
  versionId?: string | null,
  { original = false, baseUrl = "" }: { original?: boolean; baseUrl?: string } = {},
): string {
  const query = new URLSearchParams({ ...(versionId ? { versionId } : {}), ...(original ? { original: "true" } : {}) }).toString();
  return `${baseUrl}/api/v1/nodes/${nodeId}/preview${query ? `?${query}` : ""}`;
}

/** A video's captions as WebVTT, made from its transcript (§11.1). Only there once the transcript has lines. */
/**
 * A video's seek previews: one WebP of frames along the video, laid out as `NodeDto.media.seekPreviews` says (§14).
 * Not audited.
 */
export function seekPreviewsUrl(nodeId: string, baseUrl = ""): string {
  return `${baseUrl}/api/v1/nodes/${nodeId}/seek-previews`;
}

/**
 * One sheet of a PDF's page images for choosing pages (§8.4), numbered from 1, laid out as `PageSheets` says. Only there
 * once the page sheets are ready. Not audited.
 */
export function pageSheetUrl(nodeId: string, sheet: number, baseUrl = ""): string {
  return `${baseUrl}/api/v1/nodes/${nodeId}/page-sheets/${sheet}`;
}

export function captionsUrl(nodeId: string, baseUrl = ""): string {
  return `${baseUrl}/api/v1/nodes/${nodeId}/captions.vtt`;
}

/**
 * What a public link serves (§9), for its page: the same renditions as for people signed in, but only the current
 * version, and `content` only when the link allows downloads. Nothing here is audited except `content`.
 */
export function linkUrls(token: string, baseUrl = "") {
  const node = (nodeId: string) => `${baseUrl}/api/v1/links/${encodeURIComponent(token)}/nodes/${nodeId}`;
  return {
    content: (nodeId: string) => `${node(nodeId)}/content`,
    thumbnail: (nodeId: string, size: "small" | "medium" = "medium") =>
      `${node(nodeId)}/thumbnail${size === "small" ? "?size=small" : ""}`,
    preview: (nodeId: string, { original = false }: { original?: boolean } = {}) =>
      `${node(nodeId)}/preview${original ? "?original=true" : ""}`,
    waveform: (nodeId: string) => `${node(nodeId)}/waveform`,
    seekPreviews: (nodeId: string) => `${node(nodeId)}/seek-previews`,
  };
}

/** The RFC 9457 problem body the server sends for refused requests. File operations add a machine-readable code. */
export type Problem = {
  title?: string;
  detail?: string;
  status?: number;
  code?:
    | "notFound"
    | "invalidRequest"
    | "nameTaken"
    | "quotaExceeded"
    | "uploadMismatch"
    | "uploadBusy"
    | "forbidden"
    | "linkGone"
    | "passwordRequired"
    | "wrongPassword";
  conflictingNodeId?: string;
};

/** The header that carries the session's CSRF token on mutations made with the session cookie (docs/design.md §5). */
export const csrfHeader = "X-CSRF-Token";

/** Where the browser goes to sign in. It's a page navigation, not a fetch, because it redirects to the IdP. */
export function loginUrl(returnTo: string, baseUrl = ""): string {
  return `${baseUrl}/api/v1/auth/login?returnTo=${encodeURIComponent(returnTo)}`;
}

/**
 * A client for the Dokumentsystem REST API. Web uses same-origin cookies and passes `csrfToken`, which is read
 * before each mutation; mobile passes a base URL and bearer token.
 */
export function createApiClient(
  options: {
    baseUrl?: string;
    token?: string;
    csrfToken?: () => string | null | undefined;
    /** Names this client on mutations, so it can skip live notices about its own changes (§15.4). */
    clientId?: string;
  } = {},
) {
  const client = createClient<paths>({
    baseUrl: options.baseUrl ?? "",
    credentials: "include",
    headers: options.token ? { Authorization: `Bearer ${options.token}` } : undefined,
  });

  const { csrfToken, clientId } = options;
  if (csrfToken || clientId) {
    const mutations: Middleware = {
      onRequest({ request }) {
        if (["GET", "HEAD", "OPTIONS"].includes(request.method)) return request;
        const token = csrfToken?.();
        if (token) request.headers.set(csrfHeader, token);
        if (clientId) request.headers.set(liveClientHeader, clientId);
        return request;
      },
    };
    client.use(mutations);
  }

  return client;
}

export type ApiClient = ReturnType<typeof createApiClient>;
