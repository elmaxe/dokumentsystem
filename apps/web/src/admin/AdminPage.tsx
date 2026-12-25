import { avatarUrl, type AdminSettings, type AdminUser, type BackupSettings, type ExportRun, type FileCheckSettings, type ProbeResult } from "@dokument/api";
import { formatBytes, formatDuration } from "@dokument/core";
import { Avatar, Banner, Button, Dialog, Icon, IconButton, Progress, Switch, TextField, useFormat, useSnackbar } from "@dokument/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useId, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { Link } from "@tanstack/react-router";
import { ApiError } from "../files/drive";
import {
  admin,
  adminAlertsQuery,
  backupsQuery,
  exportQuery,
  fileCheckQuery,
  adminSettingsQuery,
  adminUsersQuery,
  mlStatusQuery,
  parseGib,
  storageReportQuery,
  textProgressQuery,
  toGib,
  transcriptionProgressQuery,
  videoCopiesQuery,
} from "./adminApi";

const sections = [
  { id: "storage", icon: "hard_drive" },
  { id: "backups", icon: "backup" },
  { id: "fileCheck", icon: "verified" },
  { id: "export", icon: "folder_copy" },
  { id: "people", icon: "group" },
  { id: "textRecognition", icon: "document_scanner" },
  { id: "videos", icon: "movie" },
  { id: "office", icon: "description" },
  { id: "ml", icon: "neurology" },
  { id: "speech", icon: "graphic_eq" },
  { id: "scanning", icon: "shield" },
  { id: "versions", icon: "history" },
  { id: "signIn", icon: "login" },
] as const;
type SectionId = (typeof sections)[number]["id"];

/** The admin pages (docs/design.md §4.3). The admin rail in the app shell moves between them. */
export function AdminPeoplePage() {
  const { t } = useTranslation();
  return (
    <AdminFrame title={t("admin.nav.people")}>
      <PeopleSection />
    </AdminFrame>
  );
}

export function AdminStoragePage() {
  const { t } = useTranslation();
  return (
    <AdminFrame title={t("admin.nav.storage")}>
      {(settings) => (
        <>
          <StorageSection key={settings.dataUpdatedAt} settings={settings.data} />
          <BackupsSection />
          <FileCheckSection />
          <ExportSection />
        </>
      )}
    </AdminFrame>
  );
}

/** Server settings. Each section saves on its own. */
export function AdminSettingsPage() {
  const { t } = useTranslation();
  return (
    <AdminFrame title={t("admin.nav.settings")}>
      {(settings) => (
        <>
          <TextRecognitionSection settings={settings.data} />
          <VideosSection key={`p${settings.dataUpdatedAt}`} settings={settings.data} />
          <OfficeSection key={`o${settings.dataUpdatedAt}`} settings={settings.data} />
          <MlSection key={`m${settings.dataUpdatedAt}`} settings={settings.data} />
          <SpeechSection key={`s${settings.dataUpdatedAt}`} settings={settings.data} />
          <ScannerSection key={`c${settings.dataUpdatedAt}`} settings={settings.data} />
          <VersionsSection key={`v${settings.dataUpdatedAt}`} settings={settings.data} />
          <SignInSection settings={settings.data} />
        </>
      )}
    </AdminFrame>
  );
}

type LoadedSettings = { data: AdminSettings; dataUpdatedAt: number };

/** Page title and body; a render function waits for the settings. */
export function AdminFrame({ title, children }: { title: string; children: ReactNode | ((settings: LoadedSettings) => ReactNode) }) {
  const { t } = useTranslation();
  const settings = useQuery({ ...adminSettingsQuery, enabled: typeof children === "function" });
  return (
    <main className="min-w-0 flex-1 overflow-y-auto px-4 pb-12 sm:px-6 lg:px-8">
      <div className="mx-auto flex max-w-220 flex-col gap-4 pt-2 lg:mx-0">
        <AdminAlerts />
        <h1 className="m-0 text-headline-sm lg:text-headline-md">{title}</h1>
        {typeof children !== "function" ? (
          children
        ) : settings.data ? (
          children({ data: settings.data, dataUpdatedAt: settings.dataUpdatedAt })
        ) : settings.isError ? (
          <Banner tone="error">{t("errors.generic")}</Banner>
        ) : (
          <Progress label={title} />
        )}
      </div>
    </main>
  );
}

/** A card on an admin page. On a page with one card the page title is its heading. */
function Section({
  id,
  intro,
  heading = true,
  action,
  children,
}: {
  id: SectionId;
  intro?: string;
  heading?: boolean;
  /** A button beside the heading, such as "Back up now". */
  action?: ReactNode;
  children: ReactNode;
}) {
  const { t } = useTranslation();
  const icon = sections.find((s) => s.id === id)!.icon;
  return (
    <section
      id={`admin-${id}`}
      aria-labelledby={heading ? `admin-${id}-title` : undefined}
      aria-label={heading ? undefined : t(`admin.sections.${id}`)}
      className="rounded-lg bg-surface-container-low p-4 sm:p-6"
    >
      {heading && (
        <div className="mb-1 flex flex-wrap items-center justify-between gap-3">
          <h2 id={`admin-${id}-title`} className="m-0 flex items-center gap-2 text-title-lg">
            <Icon name={icon} className="text-primary" />
            {t(`admin.sections.${id}`)}
          </h2>
          {action}
        </div>
      )}
      {intro && <p className="m-0 max-w-160 text-body-md text-on-surface-variant">{intro}</p>}
      <div className="mt-5 flex flex-col gap-5">{children}</div>
    </section>
  );
}

/** Saves one section, shows a snackbar and refreshes what the change can affect. */
function useSave() {
  const { t } = useTranslation();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const save = async (run: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await run();
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["admin"] }),
        queryClient.invalidateQueries({ queryKey: ["storage"] }),
      ]);
      toast(t("common.saved"));
    } catch {
      toast(t("errors.generic"));
    } finally {
      setBusy(false);
    }
  };
  return { busy, save };
}

function SaveButton({ disabled, onClick }: { disabled: boolean; onClick: () => void }) {
  const { t } = useTranslation();
  return (
    <div className="flex justify-end">
      <Button variant="tonal" icon="check" disabled={disabled} onClick={onClick}>
        {t("common.save")}
      </Button>
    </div>
  );
}

/** A choice between a few short options, drawn as connected pills. */
function Segmented<T extends string>({
  label,
  value,
  options,
  onChange,
}: {
  label: string;
  value: T;
  options: { id: T; label: string }[];
  onChange: (value: T) => void;
}) {
  return (
    <div role="radiogroup" aria-label={label} className="inline-flex h-control overflow-hidden rounded-full border border-outline">
      {options.map((option, index) => (
        <button
          key={option.id}
          type="button"
          role="radio"
          aria-checked={value === option.id}
          onClick={() => onChange(option.id)}
          className={`inline-flex cursor-pointer items-center gap-1.5 px-4 text-label-lg ${index > 0 ? "border-l border-outline" : ""} ${
            value === option.id ? "bg-secondary-container text-on-secondary-container" : "text-on-surface hover:bg-on-surface/8"
          }`}
        >
          {value === option.id && <Icon name="check" size={18} />}
          {option.label}
        </button>
      ))}
    </div>
  );
}

function StorageSection({ settings }: { settings: AdminSettings }) {
  const { t, i18n } = useTranslation();
  const report = useQuery(storageReportQuery);
  const initial = settings.storage.defaultQuotaBytes;
  const [limited, setLimited] = useState(initial !== null);
  const [gb, setGb] = useState(initial !== null ? toGib(initial) : "");
  const { busy, save } = useSave();
  const bytes = limited ? parseGib(gb) : null;
  const invalid = limited && bytes === null;
  const dirty = bytes !== initial;
  const size = (value: number) => formatBytes(value, i18n.language);

  return (
    <Section id="storage" heading={false} intro={t("admin.storage.intro")}>
      {report.data?.volumes.map((volume) => {
        const holdsOriginals = volume.holds.includes("originals");
        const used = volume.totalBytes - volume.freeBytes;
        const files = holdsOriginals ? Math.min(report.data.filesBytes, used) : 0;
        const percent = (n: number) => (volume.totalBytes > 0 ? `${(n / volume.totalBytes) * 100}%` : "0%");
        return (
          <div key={volume.holds.join()} className="flex flex-col gap-2 rounded-md bg-surface-container-lowest p-4">
            <div className="flex flex-wrap justify-between gap-3">
              <span className="text-title-sm">{holdsOriginals ? t("admin.storage.disk") : t("admin.storage.derivedDisk")}</span>
              <span className="tabular text-on-surface-variant">
                {t("admin.storage.diskFree", { free: size(volume.freeBytes), total: size(volume.totalBytes) })}
              </span>
            </div>
            <div className="flex h-2 overflow-hidden rounded-full bg-surface-container-highest" aria-hidden>
              <span className="block h-full bg-primary" style={{ width: percent(files) }} />
              <span className="block h-full bg-outline" style={{ width: percent(used - files) }} />
            </div>
            <div className="tabular flex flex-wrap gap-5 text-body-sm text-on-surface-variant">
              {holdsOriginals && <Legend className="bg-primary">{t("admin.storage.files", { size: size(files) })}</Legend>}
              <Legend className="bg-outline">{t("admin.storage.other", { size: size(used - files) })}</Legend>
            </div>
          </div>
        );
      })}
      <div className="flex flex-col gap-2">
        <span className="text-label-lg text-on-surface">{t("admin.storage.defaultQuota")}</span>
        <div className="flex flex-wrap items-start gap-3">
          <Segmented
            label={t("admin.storage.defaultQuota")}
            value={limited ? "limit" : "none"}
            options={[
              { id: "none", label: t("admin.storage.noLimit") },
              { id: "limit", label: t("admin.storage.limit") },
            ]}
            onChange={(value) => setLimited(value === "limit")}
          />
          {limited && (
            <div className="flex items-start gap-2">
              <TextField
                aria-label={t("admin.storage.limitLabel")}
                inputMode="decimal"
                value={gb}
                onChange={(event) => setGb(event.target.value)}
                error={invalid && gb !== "" ? t("admin.storage.invalid") : undefined}
                className="tabular w-28"
              />
              <span className="mt-2.5">{t("admin.storage.gib")}</span>
            </div>
          )}
        </div>
        <span className="text-body-sm text-on-surface-variant">{t("admin.storage.defaultHint")}</span>
      </div>
      <SaveButton disabled={busy || invalid || !dirty} onClick={() => void save(() => admin.putStorage(bytes))} />
    </Section>
  );
}

function Legend({ className, children }: { className: string; children: ReactNode }) {
  return (
    <span className="flex items-center gap-1.5">
      <span aria-hidden className={`inline-block size-2 rounded-[2px] ${className}`} />
      {children}
    </span>
  );
}

function PeopleSection() {
  const { t, i18n } = useTranslation();
  const users = useQuery(adminUsersQuery);
  const settings = useQuery(adminSettingsQuery);
  const provider = settings.data?.signIn.providerName ?? t("admin.people.provider");
  const [editing, setEditing] = useState<AdminUser | null>(null);
  const tones = [1, 3, 2, 0] as const;

  return (
    <Section id="people" heading={false} intro={t("admin.people.intro")}>
      {users.isPending && <Progress label={t("admin.sections.people")} />}
      <ul className="m-0 flex list-none flex-col divide-y divide-outline-variant p-0">
        {users.data?.map((user, index) => {
          const quota = user.effectiveQuotaBytes;
          const percent = quota ? Math.min(100, Math.round((user.usedBytes / quota) * 100)) : 0;
          const used = formatBytes(user.usedBytes, i18n.language);
          return (
            <li key={user.id} className="flex flex-wrap items-center gap-3 py-3">
              <Avatar name={user.displayName} picture={avatarUrl(user.id, user.avatar)} tone={tones[index % tones.length]} />
              <div className="flex min-w-0 flex-[1_1_12rem] flex-col">
                <span className="flex flex-wrap items-center gap-2">
                  <span className="truncate text-title-sm text-on-surface">{user.displayName}</span>
                  {user.role === "admin" && (
                    <span className="rounded-xs bg-secondary-container px-1.5 text-label-sm text-on-secondary-container uppercase">
                      {t("admin.users.admin")}
                    </span>
                  )}
                  {user.disabled && (
                    <span className="rounded-xs bg-surface-container-highest px-1.5 text-label-sm text-on-surface-variant uppercase">
                      {t("admin.people.disabled")}
                    </span>
                  )}
                </span>
                {user.email && <span className="truncate text-body-sm text-on-surface-variant">{user.email}</span>}
              </div>
              <div className="flex min-w-0 flex-[1_1_14rem] flex-col gap-1">
                {quota !== null && (
                  <Progress
                    value={percent}
                    tone={percent >= 95 ? "error" : percent >= 80 ? "warning" : "primary"}
                    label={t("storage.title")}
                  />
                )}
                <span className="tabular flex items-center gap-1 text-body-sm text-on-surface-variant">
                  {quota !== null && percent >= 80 && (
                    <Icon
                      name={percent >= 95 ? "error" : "warning"}
                      size={16}
                      filled
                      className={percent >= 95 ? "text-error" : "text-warning"}
                    />
                  )}
                  {user.quotaSource === "claim"
                    ? t("admin.people.usage", {
                        used,
                        quota: quota === null ? t("admin.people.noLimit") : formatBytes(quota, i18n.language),
                        source: t("admin.people.setBy", { provider }),
                      })
                    : quota === null
                      ? t("admin.people.usageUnlimited", { used })
                      : t("admin.people.usage", {
                          used,
                          quota: formatBytes(quota, i18n.language),
                          source: user.quota.kind === "limit" ? t("admin.people.ownLimit") : t("admin.people.defaultLimit"),
                        })}
                </span>
              </div>
              <IconButton icon="edit" label={t("admin.people.edit", { name: user.displayName })} onClick={() => setEditing(user)} />
            </li>
          );
        })}
      </ul>
      {editing && <QuotaDialog key={editing.id} user={editing} provider={provider} onClose={() => setEditing(null)} />}
    </Section>
  );
}

function QuotaDialog({ user, provider, onClose }: { user: AdminUser; provider: string; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const settings = useQuery(adminSettingsQuery);
  // The provider's quota claim wins (§17.1), so the dialog only shows it.
  const locked = user.quotaSource === "claim";
  const [kind, setKind] = useState(user.quota.kind);
  const [gb, setGb] = useState(user.quota.bytes ? toGib(user.quota.bytes) : "");
  const { busy, save } = useSave();
  const bytes = kind === "limit" ? parseGib(gb) : null;
  const defaultQuota = settings.data?.storage.defaultQuotaBytes ?? null;
  const options = [
    {
      id: "default" as const,
      label: t("admin.quota.useDefault"),
      hint:
        defaultQuota === null
          ? t("admin.quota.defaultNone")
          : t("admin.quota.defaultIs", { quota: formatBytes(defaultQuota, i18n.language) }),
    },
    { id: "limit" as const, label: t("admin.quota.own") },
    { id: "unlimited" as const, label: t("admin.quota.none"), hint: t("admin.quota.noneHint") },
  ];

  return (
    <Dialog
      open
      onOpenChange={(open) => !open && onClose()}
      title={t("admin.quota.title", { name: user.displayName })}
      description={t("admin.quota.uses", { used: formatBytes(user.usedBytes, i18n.language) })}
      width="sm"
      footer={
        locked ? (
          <Button onClick={onClose}>{t("common.close")}</Button>
        ) : (
          <>
            <Button variant="text" onClick={onClose}>
              {t("common.cancel")}
            </Button>
            <Button
              disabled={busy || (kind === "limit" && bytes === null)}
              onClick={() => void save(() => admin.putQuota(user.id, kind, bytes)).then(onClose)}
            >
              {t("common.save")}
            </Button>
          </>
        )
      }
    >
      {locked && (
        <Banner tone="info" className="mb-3">
          {t("admin.quota.fromClaim", { provider, name: user.displayName })}
        </Banner>
      )}
      <fieldset disabled={locked} className="m-0 flex flex-col gap-1 border-0 p-0 disabled:opacity-60">
        <legend className="sr-only">{t("admin.storage.defaultQuota")}</legend>
        {options.map((option) => (
          <label
            key={option.id}
            className={`flex items-start gap-3 rounded-md p-3 ${kind === option.id ? "bg-secondary-container" : locked ? "" : "hover:bg-on-surface/8"} ${locked ? "cursor-default" : "cursor-pointer"}`}
          >
            <input
              type="radio"
              name="quota"
              checked={kind === option.id}
              onChange={() => setKind(option.id)}
              className="mt-0.5 size-5 accent-primary"
            />
            <span className="flex min-w-0 flex-col gap-2">
              <span className="flex flex-col">
                <span className="text-title-sm text-on-surface">{option.label}</span>
                {option.hint && <span className="text-body-sm text-on-surface-variant">{option.hint}</span>}
              </span>
              {option.id === "limit" && kind === "limit" && (
                <span className="flex items-start gap-2">
                  <TextField
                    aria-label={t("admin.quota.ownLabel")}
                    inputMode="decimal"
                    value={gb}
                    onChange={(event) => setGb(event.target.value)}
                    error={bytes === null && gb !== "" ? t("admin.storage.invalid") : undefined}
                    className="tabular w-28"
                  />
                  <span className="mt-2.5 text-on-surface">{t("admin.storage.gib")}</span>
                </span>
              )}
            </span>
          </label>
        ))}
      </fieldset>
    </Dialog>
  );
}

type MlRow = { url: string; apiKey: string | null; keepApiKey: boolean; hasApiKey: boolean };

function MlSection({ settings }: { settings: AdminSettings }) {
  const { t } = useTranslation();
  const status = useQuery(mlStatusQuery);
  const saved: MlRow[] = settings.ml.endpoints.map((e) => ({ url: e.url, apiKey: null, keepApiKey: true, hasApiKey: e.hasApiKey }));
  const [rows, setRows] = useState(saved);
  const [url, setUrl] = useState("");
  const [apiKey, setApiKey] = useState("");
  const [test, setTest] = useState<ProbeResult | "testing" | null>(null);
  const { busy, save } = useSave();
  const dirty = JSON.stringify(rows) !== JSON.stringify(saved);
  const duplicate = rows.some((r) => r.url.replace(/\/+$/, "") === url.trim().replace(/\/+$/, ""));
  const validUrl = /^https?:\/\/[^\s/?#]+[^\s?#]*$/.test(url.trim());
  const firstUp = status.data?.find((s) => s.status.reachable)?.url;
  const fromEnvironment = status.data?.find((s) => s.fromEnvironment);

  const move = (index: number, by: -1 | 1) => {
    const next = [...rows];
    [next[index], next[index + by]] = [next[index + by]!, next[index]!];
    setRows(next);
  };

  const runTest = async () => {
    setTest("testing");
    try {
      setTest(await admin.testMl(url.trim(), apiKey.trim() || null));
    } catch {
      setTest({ reachable: false, version: null, error: t("errors.generic") });
    }
  };

  return (
    <Section id="ml" intro={t("admin.ml.listIntro")}>
      {rows.length === 0 && !fromEnvironment ? (
        <p className="m-0 text-body-md text-on-surface-variant">{t("admin.ml.empty")}</p>
      ) : (
        <ol className="m-0 flex list-none flex-col gap-2 p-0">
          {rows.map((row, index) => {
            const probe = status.data?.find((s) => s.url === row.url)?.status;
            return (
              <li key={row.url} className="flex flex-wrap items-center gap-3 rounded-md bg-surface-container-lowest py-2 pr-2 pl-4">
                <span className="tabular w-4 text-title-sm text-on-surface-variant">{index + 1}</span>
                <div className="flex min-w-0 flex-[1_1_14rem] flex-col">
                  <span className="font-mono text-mono-sm break-all text-on-surface">{row.url}</span>
                  <span className="text-body-sm text-on-surface-variant">
                    {row.hasApiKey || row.apiKey ? t("admin.ml.apiKeySet") : t("admin.ml.noApiKey")}
                  </span>
                </div>
                <MlStatus probe={probe} checking={status.isFetching && !probe} inUse={row.url === firstUp} unsaved={!row.keepApiKey} />
                <div className="flex">
                  <IconButton icon="arrow_upward" label={t("admin.ml.moveUp", { url: row.url })} disabled={index === 0} onClick={() => move(index, -1)} />
                  <IconButton
                    icon="arrow_downward"
                    label={t("admin.ml.moveDown", { url: row.url })}
                    disabled={index === rows.length - 1}
                    onClick={() => move(index, 1)}
                  />
                  <IconButton icon="delete" label={t("admin.ml.remove", { url: row.url })} onClick={() => setRows(rows.filter((_, i) => i !== index))} />
                </div>
              </li>
            );
          })}
          {fromEnvironment && (
            <li className="flex flex-wrap items-center gap-3 rounded-md bg-surface-container-lowest py-2 pr-2 pl-4">
              <Icon name="lock" size={16} className="w-4 text-on-surface-variant" />
              <div className="flex min-w-0 flex-[1_1_14rem] flex-col">
                <span className="font-mono text-mono-sm break-all text-on-surface">{fromEnvironment.url}</span>
                <span className="text-body-sm text-on-surface-variant">{t("admin.ml.fromEnvironment")}</span>
              </div>
              <MlStatus probe={fromEnvironment.status} checking={false} inUse={fromEnvironment.url === firstUp} unsaved={false} />
            </li>
          )}
        </ol>
      )}
      <form
        className="flex flex-col gap-3 rounded-md border border-dashed border-outline p-4"
        onSubmit={(event) => {
          event.preventDefault();
          if (!validUrl || duplicate) return;
          setRows([...rows, { url: url.trim().replace(/\/+$/, ""), apiKey: apiKey.trim() || null, keepApiKey: false, hasApiKey: false }]);
          setUrl("");
          setApiKey("");
          setTest(null);
        }}
      >
        <span className="text-title-sm text-on-surface">{t("admin.ml.add")}</span>
        <div className="grid gap-3 sm:grid-cols-2">
          <TextField
            label={t("admin.ml.urlLabel")}
            value={url}
            onChange={(event) => {
              setUrl(event.target.value);
              setTest(null);
            }}
            placeholder="http://gpu-box.lan:3003"
            error={duplicate ? t("admin.ml.duplicate") : undefined}
            mono
          />
          <TextField
            label={t("admin.ml.apiKey")}
            type="password"
            autoComplete="off"
            value={apiKey}
            onChange={(event) => setApiKey(event.target.value)}
            hint={t("admin.ml.apiKeyHint")}
          />
        </div>
        <ProbeBanner result={test} okText={(p) => [t("admin.ml.testOk"), p.version && t("admin.ml.version", { version: p.version })].filter(Boolean).join(" · ")} failText={(e) => t("admin.ml.testFailed", { error: e })} />
        <div className="flex flex-wrap justify-end gap-2">
          <Button variant="outlined" icon="network_check" disabled={!validUrl || test === "testing"} onClick={() => void runTest()}>
            {t("admin.ml.test")}
          </Button>
          <Button type="submit" variant="outlined" icon="add" disabled={!validUrl || duplicate}>
            {t("admin.ml.addButton")}
          </Button>
        </div>
      </form>
      <Banner tone="info">{t("admin.ml.usedFor")}</Banner>
      <SaveButton
        disabled={busy || !dirty}
        onClick={() => void save(() => admin.putMl(rows.map(({ url, apiKey, keepApiKey }) => ({ url, apiKey, keepApiKey }))))}
      />
    </Section>
  );
}

function MlStatus({ probe, checking, inUse, unsaved }: { probe?: ProbeResult; checking: boolean; inUse: boolean; unsaved: boolean }) {
  const { t } = useTranslation();
  if (unsaved) return null;
  if (!probe) {
    return checking ? <Chip tone="neutral" icon="hourglass_empty">{t("admin.ml.checking")}</Chip> : null;
  }
  if (!probe.reachable) {
    return (
      <Chip tone="error" icon="cloud_off" title={probe.error ?? undefined}>
        {t("admin.ml.unreachableShort")}
      </Chip>
    );
  }
  return (
    <Chip tone="success" icon="check_circle">
      {[inUse ? t("admin.ml.inUse") : t("admin.ml.answers"), probe.version && t("admin.ml.version", { version: probe.version })]
        .filter(Boolean)
        .join(" · ")}
    </Chip>
  );
}

function Chip({ tone, icon, title, children }: { tone: "neutral" | "error" | "success"; icon: string; title?: string; children: ReactNode }) {
  const tones = {
    neutral: "bg-secondary-container text-on-secondary-container",
    error: "bg-error-container text-on-error-container",
    success: "bg-success-container text-on-surface",
  };
  return (
    <span title={title} className={`inline-flex h-6 items-center gap-1 rounded-sm px-2 text-label-md whitespace-nowrap ${tones[tone]}`}>
      <Icon name={icon} size={16} filled={tone !== "neutral"} className={tone === "success" ? "text-success" : undefined} />
      {children}
    </span>
  );
}

function ProbeBanner({
  result,
  okText,
  failText,
}: {
  result: ProbeResult | "testing" | null;
  okText: (result: ProbeResult) => string;
  failText: (error: string) => string;
}) {
  const { t } = useTranslation();
  if (result === null) return null;
  if (result === "testing") return <Progress label={t("admin.ml.testing")} />;
  return result.reachable ? (
    <Banner tone="success">{okText(result)}</Banner>
  ) : (
    <Banner tone="error">{failText(result.error ?? "")}</Banner>
  );
}

/** Search and text recognition (§13.2): whether scans and photos are read, and how far the worker has come. */
function TextRecognitionSection({ settings }: { settings: AdminSettings }) {
  const { t, i18n } = useTranslation();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const progress = useQuery(textProgressQuery);
  const { busy, save } = useSave();
  const enabled = settings.textRecognition.enabled;
  const id = useId();
  const number = (n: number) => n.toLocaleString(i18n.language);

  const reread = async () => {
    try {
      queryClient.setQueryData(textProgressQuery.queryKey, await admin.rereadText());
      toast(t("admin.textRecognition.rereadStarted"));
    } catch {
      toast(t("errors.generic"));
    }
  };

  return (
    <Section id="textRecognition" intro={t("admin.textRecognition.intro")}>
      <div className="flex items-center gap-4">
        <label htmlFor={id} className="flex min-w-0 flex-1 cursor-pointer flex-col">
          <span className="text-title-sm">{t("admin.textRecognition.label")}</span>
          <span className="text-body-sm text-on-surface-variant">{t("admin.textRecognition.languages")}</span>
        </label>
        <Switch
          id={id}
          checked={enabled}
          onCheckedChange={(checked) => !busy && void save(() => admin.putTextRecognition(checked))}
        />
      </div>
      {progress.data && (
        <div className="flex flex-col gap-2 rounded-md bg-surface-container p-4 text-body-md">
          <span className="flex items-center gap-2 text-title-sm">
            <Icon name="check_circle" filled className="text-success" size={20} />
            {t("admin.textRecognition.read", { count: progress.data.read })}
          </span>
          {progress.data.waiting + progress.data.running > 0 && (
            <span className="tabular flex items-center gap-2 text-on-surface-variant">
              <Icon name="hourglass_top" size={20} />
              {t("admin.textRecognition.queue", { waiting: number(progress.data.waiting), running: number(progress.data.running) })}
            </span>
          )}
          {progress.data.failed > 0 && (
            <span className="flex items-center gap-2 text-on-surface-variant">
              <Icon name="error" size={20} className="text-error" />
              {t("admin.textRecognition.failed", { count: progress.data.failed })}
            </span>
          )}
          <span className="flex items-start gap-2 text-body-sm text-on-surface-variant">
            <Icon name="info" size={20} />
            {enabled ? t("admin.textRecognition.engine") : t("admin.textRecognition.offNote")}
          </span>
        </div>
      )}
      <div className="flex justify-end">
        <Button variant="outlined" icon="refresh" onClick={() => void reread()}>
          {t("admin.textRecognition.reread")}
        </Button>
      </div>
    </Section>
  );
}

/** Speech to text (§11.1): whether recordings are transcribed, with which model, and how far it has come. */
function SpeechSection({ settings }: { settings: AdminSettings }) {
  const { t, i18n } = useTranslation();
  const progress = useQuery(transcriptionProgressQuery);
  const current = settings.transcription;
  const [model, setModel] = useState(current.model);
  const { busy, save } = useSave();
  const enabledId = useId();
  const videosId = useId();
  const ml = useQuery(mlStatusQuery);
  const hasMl = settings.ml.endpoints.length > 0 || !!ml.data?.some((s) => s.fromEnvironment);
  const number = (n: number) => n.toLocaleString(i18n.language);
  const put = (change: Partial<{ enabled: boolean; model: string; videos: boolean }>) => {
    const next = { enabled: current.enabled, model, videos: current.videos, ...change };
    if (!busy) void save(() => admin.putTranscription(next.enabled, next.model, next.videos));
  };
  const stats = progress.data;
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const [confirmRedo, setConfirmRedo] = useState(false);

  const redo = async () => {
    setConfirmRedo(false);
    try {
      queryClient.setQueryData(transcriptionProgressQuery.queryKey, await admin.redoTranscripts());
      toast(t("admin.speech.redoStarted"));
    } catch {
      toast(t("errors.generic"));
    }
  };

  return (
    <Section id="speech" intro={t("admin.speech.intro")}>
      {!hasMl && (
        <Banner
          icon="info"
          action={
            <Button variant="text" onClick={() => document.getElementById("admin-ml")?.scrollIntoView({ behavior: "smooth" })}>
              {t("admin.speech.addService")}
            </Button>
          }
        >
          {t("admin.speech.needsMl")}
        </Banner>
      )}
      <div className="flex items-center gap-4">
        <label htmlFor={enabledId} className="flex min-w-0 flex-1 cursor-pointer flex-col">
          <span className="text-title-sm">{t("admin.speech.label")}</span>
          <span className="text-body-sm text-on-surface-variant">{t("admin.speech.languages")}</span>
        </label>
        <Switch id={enabledId} checked={current.enabled} onCheckedChange={(enabled) => put({ enabled })} />
      </div>
      <div className="flex items-center gap-4">
        <label htmlFor={videosId} className="flex min-w-0 flex-1 cursor-pointer flex-col">
          <span className="text-title-sm">{t("admin.speech.videos")}</span>
          <span className="text-body-sm text-on-surface-variant">{t("admin.speech.videosHint")}</span>
        </label>
        <Switch id={videosId} checked={current.videos} onCheckedChange={(videos) => put({ videos })} />
      </div>
      <label className="flex flex-col gap-2">
        <span className="text-label-lg text-on-surface">{t("admin.speech.model")}</span>
        <select
          value={model}
          onChange={(event) => setModel(event.target.value)}
          className="h-control max-w-120 rounded-xs border border-outline bg-surface-container-lowest px-3 text-body-lg text-on-surface"
        >
          {current.models.map((id) => (
            <option key={id} value={id}>
              {modelLabel(t, id)}
            </option>
          ))}
        </select>
        <span className="max-w-160 text-body-sm text-on-surface-variant">{t("admin.speech.modelHint")}</span>
      </label>
      <SaveButton disabled={busy || model === current.model} onClick={() => put({ model })} />
      {stats && hasMl && (
        <div className="flex flex-col gap-2 rounded-md bg-surface-container p-4 text-body-md">
          <span className="flex items-center gap-2 text-title-sm">
            <Icon name="check_circle" filled className="text-success" size={20} />
            {t("admin.speech.done", { count: stats.done })}
          </span>
          {stats.waiting + stats.running > 0 && (
            <span className="tabular flex items-center gap-2 text-on-surface-variant">
              <Icon name="hourglass_top" size={20} />
              {t("admin.speech.queue", {
                waiting: number(stats.waiting),
                running: number(stats.running),
                length: formatDuration(stats.waitingSeconds),
              })}
            </span>
          )}
          {stats.failed > 0 && (
            <span className="flex items-center gap-2 text-on-surface-variant">
              <Icon name="error" size={20} className="text-error" />
              {t("admin.speech.failed", { count: stats.failed })}
            </span>
          )}
          <span className="flex items-start gap-2 text-body-sm text-on-surface-variant">
            <Icon name="info" size={20} />
            {current.enabled ? t("admin.speech.engine") : t("admin.speech.offNote")}
          </span>
        </div>
      )}
      {hasMl && current.enabled && (
        <div className="flex justify-end">
          <Button variant="outlined" icon="refresh" onClick={() => setConfirmRedo(true)}>
            {t("admin.speech.redo")}
          </Button>
        </div>
      )}
      <Dialog
        open={confirmRedo}
        onOpenChange={setConfirmRedo}
        title={t("admin.speech.redoTitle")}
        description={t("admin.speech.redoText")}
        width="sm"
        footer={
          <>
            <Button variant="text" onClick={() => setConfirmRedo(false)}>
              {t("common.cancel")}
            </Button>
            <Button onClick={() => void redo()}>{t("admin.speech.redo")}</Button>
          </>
        }
      />
    </Section>
  );
}

/** A model's name as the admin sees it: what `auto` means, and that KB-Whisper is the Swedish one. */
function modelLabel(t: ReturnType<typeof useTranslation>["t"], id: string) {
  if (id === "auto") return t("admin.speech.auto");
  const kb = /^kb-whisper-(\w+)$/.exec(id);
  return kb ? t("admin.speech.kbWhisper", { size: kb[1] }) : id;
}

type VideoSettings = AdminSettings["videos"];

/** Playable copies of videos and audio browsers can't play as they are (§14): when they're made, and their size. */
function VideosSection({ settings }: { settings: AdminSettings }) {
  const { t, i18n } = useTranslation();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const copiesQuery = useQuery(videoCopiesQuery);
  const [copies, setCopies] = useState(settings.videos.copies);
  const [maxHeight, setMaxHeight] = useState(String(settings.videos.maxHeight));
  const { busy, save } = useSave();
  const dirty = copies !== settings.videos.copies || Number(maxHeight) !== settings.videos.maxHeight;
  const stats = copiesQuery.data;
  const whenOptions: { id: VideoSettings["copies"]; label: string; hint: string }[] = [
    { id: "background", label: t("admin.videos.background"), hint: t("admin.videos.backgroundHint") },
    { id: "onOpen", label: t("admin.videos.onOpen"), hint: t("admin.videos.onOpenHint") },
    { id: "never", label: t("admin.videos.never"), hint: t("admin.videos.neverHint") },
  ];

  const deleteCopies = async () => {
    try {
      queryClient.setQueryData(videoCopiesQuery.queryKey, await admin.deleteVideoCopies());
      toast(t("admin.videos.deleted"));
    } catch {
      toast(t("errors.generic"));
    }
  };

  return (
    <Section id="videos" intro={t("admin.videos.intro")}>
      <fieldset className="m-0 flex flex-col gap-1 border-0 p-0">
        <legend className="mb-2 text-label-lg text-on-surface">{t("admin.videos.when")}</legend>
        {whenOptions.map((option) => (
          <label
            key={option.id}
            className={`flex cursor-pointer items-start gap-3 rounded-md p-3 ${copies === option.id ? "bg-secondary-container" : "hover:bg-on-surface/8"}`}
          >
            <input
              type="radio"
              name="video-copies"
              checked={copies === option.id}
              onChange={() => setCopies(option.id)}
              className="mt-0.5 size-5 accent-primary"
            />
            <span className="flex flex-col">
              <span className="text-title-sm text-on-surface">{option.label}</span>
              <span className="text-body-sm text-on-surface-variant">{option.hint}</span>
            </span>
          </label>
        ))}
      </fieldset>
      <div className="flex flex-col gap-2">
        <span className="text-label-lg text-on-surface">{t("admin.videos.size")}</span>
        <Segmented
          label={t("admin.videos.size")}
          value={maxHeight}
          options={[
            { id: "720", label: "720p" },
            { id: "1080", label: "1080p" },
            { id: "0", label: t("admin.videos.original") },
          ]}
          onChange={setMaxHeight}
        />
        <span className="text-body-sm text-on-surface-variant">{t("admin.videos.sizeHint")}</span>
      </div>
      <SaveButton
        disabled={busy || !dirty}
        onClick={() => void save(() => admin.putVideos({ copies, maxHeight: Number(maxHeight) }))}
      />
      {stats && (
        <div className="flex flex-col gap-2 rounded-md bg-surface-container p-4 text-body-md">
          <span className="tabular flex items-center gap-2 text-title-sm">
            <Icon name="check_circle" filled className="text-success" size={20} />
            {t("admin.videos.made", { count: stats.count, size: formatBytes(stats.bytes, i18n.language) })}
          </span>
          {stats.waiting > 0 && (
            <span className="tabular flex items-center gap-2 text-on-surface-variant">
              <Icon name="hourglass_top" size={20} />
              {t("admin.videos.waiting", { count: stats.waiting })}
            </span>
          )}
          {stats.failed > 0 && (
            <span className="flex items-center gap-2 text-on-surface-variant">
              <Icon name="error" size={20} className="text-error" />
              {t("admin.videos.failed", { count: stats.failed })}
            </span>
          )}
          <span className="flex items-start gap-2 text-body-sm text-on-surface-variant">
            <Icon name="info" size={20} />
            {t("admin.videos.engine")}
          </span>
        </div>
      )}
      {stats && stats.count + stats.failed > 0 && (
        <div className="flex justify-end">
          <Button variant="outlined" icon="delete_sweep" onClick={() => void deleteCopies()}>
            {t("admin.videos.delete")}
          </Button>
        </div>
      )}
    </Section>
  );
}

/** Office previews (§10.3, §14): where Gotenberg runs, checked before saving. */
function OfficeSection({ settings }: { settings: AdminSettings }) {
  const { t } = useTranslation();
  const initial = settings.office.gotenbergUrl ?? "";
  const configured = settings.office.configured;
  const [url, setUrl] = useState(initial);
  const [test, setTest] = useState<ProbeResult | "testing" | null>(null);
  const { busy, save } = useSave();

  const runTest = async () => {
    setTest("testing");
    try {
      setTest(await admin.testOffice(url.trim()));
    } catch {
      setTest({ reachable: false, version: null, error: t("errors.generic") });
    }
  };

  return (
    <Section id="office" intro={t("admin.office.intro")}>
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start">
        <TextField
          label={t("admin.office.address")}
          value={url}
          onChange={(event) => {
            setUrl(event.target.value);
            setTest(null);
          }}
          placeholder="http://gotenberg:3000"
          hint={configured ? t("admin.office.configured") : t("admin.office.addressHint")}
          readOnly={configured}
          mono
          className="flex-1"
        />
        <Button variant="outlined" icon="network_check" disabled={!url.trim() || test === "testing"} onClick={() => void runTest()} className="sm:mt-6">
          {t("admin.ml.test")}
        </Button>
      </div>
      <ProbeBanner
        result={test}
        okText={(p) => t("admin.office.connected", { version: p.version })}
        failText={(e) => t("admin.office.failed", { error: e })}
      />
      {!initial && !url.trim() && <Banner tone="info">{t("admin.office.off")}</Banner>}
      {!initial && url.trim() && <Banner tone="info">{t("admin.office.backfill")}</Banner>}
      {!configured && (
        <SaveButton disabled={busy || url.trim() === initial} onClick={() => void save(() => admin.putOffice(url.trim() || null))} />
      )}
    </Section>
  );
}

function ScannerSection({ settings }: { settings: AdminSettings }) {
  const { t } = useTranslation();
  const initial = settings.scanner.address ?? "";
  const [address, setAddress] = useState(initial);
  const [test, setTest] = useState<ProbeResult | "testing" | null>(null);
  const { busy, save } = useSave();

  const runTest = async () => {
    setTest("testing");
    try {
      setTest(await admin.testScanner(address.trim()));
    } catch {
      setTest({ reachable: false, version: null, error: t("errors.generic") });
    }
  };

  return (
    <Section id="scanning" intro={t("admin.scanning.intro")}>
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start">
        <TextField
          label={t("admin.scanning.address")}
          value={address}
          onChange={(event) => {
            setAddress(event.target.value);
            setTest(null);
          }}
          placeholder="tcp://clamav:3310"
          hint={t("admin.scanning.addressHint")}
          mono
          className="flex-1"
        />
        <Button variant="outlined" icon="network_check" disabled={!address.trim() || test === "testing"} onClick={() => void runTest()} className="sm:mt-6">
          {t("admin.ml.test")}
        </Button>
      </div>
      <ProbeBanner
        result={test}
        okText={(p) => t("admin.scanning.connected", { version: p.version })}
        failText={(e) => t("admin.scanning.failed", { error: e })}
      />
      {!initial && !address && <Banner tone="warning">{t("admin.scanning.notConfigured")}</Banner>}
      {initial && <Banner tone="info">{t("admin.scanning.notWired")}</Banner>}
      <SaveButton
        disabled={busy || address.trim() === initial}
        onClick={() => void save(() => admin.putScanner(address.trim() || null))}
      />
    </Section>
  );
}

/** Trash and versions (§8.2, §12): how long deleted items and older versions are kept. */
function VersionsSection({ settings }: { settings: AdminSettings }) {
  const { t } = useTranslation();
  const [trash, setTrash] = useState(String(settings.trash.keepDays));
  const [days, setDays] = useState(String(settings.versions.keepDays));
  const [count, setCount] = useState(String(settings.versions.maxVersions));
  const { busy, save } = useSave();
  const trashDays = Number(trash);
  const keepDays = Number(days);
  const maxVersions = Number(count);
  const inDays = (n: number) => Number.isInteger(n) && n >= 1 && n <= 3650;
  const valid = inDays(trashDays) && inDays(keepDays) && Number.isInteger(maxVersions) && maxVersions >= 1 && maxVersions <= 10_000;
  const trashDirty = trashDays !== settings.trash.keepDays;
  const versionsDirty = keepDays !== settings.versions.keepDays || maxVersions !== settings.versions.maxVersions;
  const defaults = trash === "30" && days === "30" && count === "100";

  return (
    <Section id="versions" intro={t("admin.versions.intro")}>
      <NumberField label={t("admin.versions.trashFor")} unit={t("admin.versions.daysUnit")} value={trash} onChange={setTrash} />
      <div className="grid gap-5 sm:grid-cols-2">
        <NumberField label={t("admin.versions.keepFor")} unit={t("admin.versions.daysUnit")} value={days} onChange={setDays} />
        <NumberField label={t("admin.versions.atMost")} unit={t("admin.versions.versionsUnit")} value={count} onChange={setCount} />
      </div>
      {valid ? (
        <p className="m-0 flex items-start gap-2 text-body-sm text-on-surface-variant">
          <Icon name="info" size={20} />
          {t("admin.versions.applies")}
        </p>
      ) : (
        <Banner tone="error">{t("admin.versions.invalid")}</Banner>
      )}
      <div className="flex flex-wrap justify-end gap-2">
        <Button
          variant="text"
          disabled={defaults}
          onClick={() => {
            setTrash("30");
            setDays("30");
            setCount("100");
          }}
        >
          {t("admin.versions.reset")}
        </Button>
        <Button
          variant="tonal"
          icon="check"
          disabled={busy || !valid || !(trashDirty || versionsDirty)}
          onClick={() =>
            void save(async () => {
              if (trashDirty) await admin.putTrash(trashDays);
              if (versionsDirty) await admin.putVersions(keepDays, maxVersions);
            })
          }
        >
          {t("common.save")}
        </Button>
      </div>
    </Section>
  );
}

function NumberField({ label, unit, value, onChange }: { label: string; unit: string; value: string; onChange: (value: string) => void }) {
  const id = useId();
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={id} className="text-label-lg text-on-surface">
        {label}
      </label>
      <span className="flex items-center gap-2">
        <TextField id={id} type="number" min={1} value={value} onChange={(event) => onChange(event.target.value)} className="tabular w-32" />
        {unit}
      </span>
    </div>
  );
}

function SignInSection({ settings }: { settings: AdminSettings }) {
  const { t } = useTranslation();
  const signIn = settings.signIn;
  const rows: [string, ReactNode][] = [
    [t("admin.signIn.provider"), signIn.providerName ?? "OIDC"],
    [t("admin.signIn.issuer"), <span className="font-mono text-mono-sm">{signIn.issuer}</span>],
    [
      t("admin.signIn.whoCanSignIn"),
      signIn.userGroup ? <Group name={signIn.userGroup} /> : t("admin.signIn.anyone"),
    ],
    [t("admin.signIn.admins"), <Group name={signIn.adminGroup} />],
    [
      t("admin.signIn.quota"),
      signIn.quotaClaim ? <Group name={signIn.quotaClaim} template="admin.signIn.quotaClaim" /> : t("admin.signIn.quotaHere"),
    ],
  ];
  return (
    <Section id="signIn" intro={t("admin.signIn.readOnlyIntro")}>
      {signIn.enabled ? (
        <dl className="m-0 grid gap-x-4 gap-y-2 text-body-md sm:grid-cols-[10rem_minmax(0,1fr)]">
          {rows.map(([term, value]) => (
            <div key={term} className="contents">
              <dt className="text-on-surface-variant">{term}</dt>
              <dd className="m-0 break-words text-on-surface max-sm:mb-2">{value}</dd>
            </div>
          ))}
        </dl>
      ) : (
        <Banner tone="warning">{t("admin.signIn.off")}</Banner>
      )}
    </Section>
  );
}

/** A sentence with a group or claim name from the provider set in monospace. */
function Group({ name, template = "admin.signIn.membersOf" }: { name: string; template?: "admin.signIn.membersOf" | "admin.signIn.quotaClaim" }) {
  const { t } = useTranslation();
  const [before, after] = t(template, { group: "\u0000" }).split("\u0000");
  return (
    <>
      {before}
      <span className="font-mono text-mono-sm">{name}</span>
      {after}
    </>
  );
}

/**
 * The banners on every admin page: after a backup failed (§19), until a backup works or someone dismisses it, and
 * after the file check found missing or damaged files (§7), until a check comes back clean or someone dismisses it.
 */
function AdminAlerts() {
  const { t } = useTranslation();
  const format = useFormat();
  const queryClient = useQueryClient();
  const alerts = useQuery(adminAlertsQuery);
  const backup = alerts.data?.backup;
  const fileCheck = alerts.data?.fileCheck;
  if (!backup && !fileCheck) return null;
  const dismiss = async (action: () => Promise<unknown>) => {
    await action();
    await queryClient.invalidateQueries({ queryKey: ["admin", "alerts"] });
  };
  const close = (action: () => Promise<unknown>) => (
    <IconButton icon="close" label={t("admin.alerts.dismiss")} size="sm" onClick={() => void dismiss(action)} />
  );
  return (
    <>
      {backup && (
        <Banner tone="error" action={close(() => admin.dismissBackup(backup.failed.id))}>
          <strong className="font-semibold">{t("admin.alerts.backupFailed")}</strong>{" "}
          {backup.failed.error && t(`admin.backups.errors.${backup.failed.error}`)}{" "}
          {backup.lastGoodAt
            ? t("admin.alerts.lastGood", { when: format.date(backup.lastGoodAt, { inSentence: true }) })
            : t("admin.alerts.neverGood")}{" "}
          <Link to="/admin/storage" hash="admin-backups" className="text-label-lg whitespace-nowrap text-on-error-container underline">
            {t("admin.alerts.seeBackups")}
          </Link>
        </Banner>
      )}
      {fileCheck && (
        <Banner tone="error" action={close(() => admin.dismissFileCheck(fileCheck.id))}>
          <strong className="font-semibold">{t("admin.alerts.fileCheck")}</strong>{" "}
          {fileCheck.missing > 0 && t("admin.fileCheck.missing", { count: fileCheck.missing })}{" "}
          {fileCheck.changed > 0 && t("admin.fileCheck.changed", { count: fileCheck.changed })}{" "}
          <Link to="/admin/storage" hash="admin-fileCheck" className="text-label-lg whitespace-nowrap text-on-error-container underline">
            {t("admin.alerts.seeFileCheck")}
          </Link>
        </Banner>
      )}
    </>
  );
}

const weekdays = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"] as const;

/** A weekday's name in the UI language: 4 January 1970 was a Sunday. */
const weekdayName = (day: number, language: string) =>
  new Intl.DateTimeFormat(language === "en" ? "en-GB" : language, { weekday: "long", timeZone: "UTC" }).format(
    new Date(Date.UTC(1970, 0, 4 + day)),
  );

/** Database backups on the Storage page (§19): the latest result, the schedule, and the recent backups. */
function BackupsSection() {
  const { t, i18n } = useTranslation();
  const format = useFormat();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const backups = useQuery(backupsQuery);
  const [starting, setStarting] = useState(false);
  const data = backups.data;
  if (!data) return backups.isError ? <Banner tone="error">{t("errors.generic")}</Banner> : <Progress label={t("admin.sections.backups")} />;

  const time = (value: string) =>
    new Intl.DateTimeFormat(i18n.language === "en" ? "en-GB" : i18n.language, { hour: "2-digit", minute: "2-digit" }).format(new Date(value));
  /** "today 03:00", "yesterday 03:00", "8 Nov 03:00". */
  const when = (value: string, inSentence = false) => {
    const date = format.date(value, { inSentence });
    return date.includes(":") ? date : `${date} ${time(value)}`;
  };
  const active = data.backups.find((b) => b.status === "queued" || b.status === "running");
  const latest = data.backups.find((b) => b.status === "done" || b.status === "failed");

  const backUpNow = async () => {
    setStarting(true);
    try {
      await admin.backUpNow();
    } catch (error) {
      toast(error instanceof ApiError && error.status === 409 ? t("admin.backups.busy") : t("errors.generic"));
    } finally {
      setStarting(false);
      await queryClient.invalidateQueries({ queryKey: ["admin", "backups"] });
    }
  };


  return (
    <Section
      id="backups"
      action={
        <Button variant="outlined" icon="play_arrow" disabled={starting || !!active} onClick={() => void backUpNow()}>
          {t("admin.backups.backUpNow")}
        </Button>
      }
    >
      {active ? (
        <Banner tone="info" icon="hourglass_top">
          {active.status === "running" ? t("admin.backups.running") : t("admin.backups.queued")}
        </Banner>
      ) : latest?.status === "done" ? (
        <Banner tone="success">
          <strong className="font-semibold">{t("admin.backups.lastDone", { when: when(latest.finishedAt!, true) })}</strong>{" "}
          {t("admin.backups.lastDoneBody", {
            database: format.bytes(latest.databaseBytes ?? 0),
            manifest: format.bytes(latest.manifestBytes ?? 0),
          })}
        </Banner>
      ) : latest?.status === "failed" ? (
        <Banner tone="error">
          <strong className="font-semibold">{t("admin.backups.lastFailed", { when: when(latest.finishedAt!, true) })}</strong>{" "}
          {latest.error && t(`admin.backups.errors.${latest.error}`)}
          {latest.errorDetail && (
            <details className="mt-1">
              <summary className="cursor-pointer text-label-lg">{t("admin.backups.details")}</summary>
              <pre className="m-0 mt-1 font-mono text-body-sm break-words whitespace-pre-wrap">{latest.errorDetail}</pre>
            </details>
          )}
        </Banner>
      ) : (
        <Banner tone="info">{t("admin.backups.none")}</Banner>
      )}

      <BackupSchedule key={JSON.stringify(data.settings)} settings={data.settings} nextAt={data.nextAt ? when(data.nextAt, true) : null} />

      {data.backups.length > 0 && (
        <div className="flex flex-col gap-2">
          <h3 className="m-0 text-title-sm">{t("admin.backups.recent")}</h3>
          <div className="overflow-x-auto rounded-md bg-surface-container-lowest">
            <table className="w-full border-collapse text-body-md">
              <thead>
                <tr className="text-left text-body-sm text-on-surface-variant">
                  <th className="px-4 py-2.5 font-normal">{t("admin.backups.when")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.backups.database")}</th>
                  <th className="px-4 py-2.5 font-normal max-sm:hidden">{t("admin.backups.fileList")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.backups.startedBy")}</th>
                </tr>
              </thead>
              <tbody>
                {data.backups.map((backup) => (
                  <tr key={backup.id} className={`border-t border-outline-variant/60 ${backup.status === "failed" ? "bg-error-container/30" : ""}`}>
                    <td className="px-4 py-3">
                      <span className="flex items-center gap-2">
                        <Icon
                          name={backup.status === "done" ? "check_circle" : backup.status === "failed" ? "error" : "hourglass_top"}
                          size="sm"
                          className={backup.status === "done" ? "text-success" : backup.status === "failed" ? "text-error" : "text-on-surface-variant"}
                        />
                        <span className="tabular">{when(backup.finishedAt ?? backup.startedAt ?? backup.queuedAt)}</span>
                      </span>
                    </td>
                    {backup.status === "done" ? (
                      <>
                        <td className="tabular px-4 py-3">{format.bytes(backup.databaseBytes ?? 0)}</td>
                        <td className="tabular px-4 py-3 max-sm:hidden">{format.bytes(backup.manifestBytes ?? 0)}</td>
                      </>
                    ) : (
                      <>
                        <td className="px-4 py-3 text-on-surface-variant">
                          {backup.status === "failed" ? backup.error && t(`admin.backups.errors.${backup.error}`) : t("admin.backups.inProgress")}
                        </td>
                        <td className="max-sm:hidden" />
                      </>
                    )}
                    <td className="px-4 py-3 text-on-surface-variant">
                      {backup.trigger === "schedule"
                        ? t("admin.backups.bySchedule")
                        : backup.trigger === "command"
                          ? t("admin.backups.byCommand")
                          : (backup.requestedBy ?? "")}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <span className="tabular text-body-sm text-on-surface-variant">
            {t("admin.backups.summary", { count: data.count, size: format.bytes(data.totalBytes), folder: data.folder })}{" "}
            {data.freeBytes !== null && t("admin.backups.free", { size: format.bytes(data.freeBytes) })}
          </span>
        </div>
      )}

      <Banner tone="info" icon="cloud_upload">
        {t("admin.backups.offsite", { originals: "/data/originals", backups: data.folder })}{" "}
        <a href={backupDocs} target="_blank" rel="noreferrer" className="text-label-lg underline">
          {t("admin.backups.howTo")}
        </a>
      </Banner>
    </Section>
  );
}

/** Where the backup and restore steps are written down (§19). */
const backupDocs = "https://github.com/elmaxe/dokumentsystem/blob/main/docs/design.md#19-backups";

function BackupSchedule({ settings, nextAt }: { settings: BackupSettings; nextAt: string | null }) {
  const { t, i18n } = useTranslation();
  const [frequency, setFrequency] = useState(settings.frequency);
  const [weekday, setWeekday] = useState(settings.weekday);
  const [at, setAt] = useState(settings.at);
  const [keep, setKeep] = useState(String(settings.keep));
  const { busy, save } = useSave();
  const keepNumber = Number(keep);
  const keepInvalid = !Number.isInteger(keepNumber) || keepNumber < 1 || keepNumber > 365;
  const timeInvalid = !/^([01]\d|2[0-3]):[0-5]\d$/.test(at);
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  const dirty =
    frequency !== settings.frequency ||
    (frequency === "weekly" && weekday !== settings.weekday) ||
    at !== settings.at ||
    keepNumber !== settings.keep ||
    (frequency !== "off" && zone !== settings.timeZone);
  const weekdayId = useId();

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-end gap-4">
        <div className="flex flex-col gap-1">
          <span className="text-label-lg text-on-surface">{t("admin.backups.frequency")}</span>
          <Segmented
            label={t("admin.backups.frequency")}
            value={frequency}
            options={[
              { id: "daily", label: t("admin.backups.daily") },
              { id: "weekly", label: t("admin.backups.weekly") },
              { id: "off", label: t("admin.backups.offShort") },
            ]}
            onChange={setFrequency}
          />
        </div>
        {frequency === "weekly" && (
          <div className="flex flex-col gap-1">
            <label htmlFor={weekdayId} className="text-label-lg text-on-surface">
              {t("admin.backups.weekday")}
            </label>
            <select
              id={weekdayId}
              value={weekday}
              onChange={(event) => setWeekday(event.target.value as BackupSettings["weekday"])}
              className="h-control rounded-sm border border-outline bg-surface-container-lowest px-3 text-body-lg text-on-surface"
            >
              {[1, 2, 3, 4, 5, 6, 0].map((day) => (
                <option key={day} value={weekdays[day]}>
                  {weekdayName(day, i18n.language)}
                </option>
              ))}
            </select>
          </div>
        )}
        {frequency !== "off" && (
          <TextField
            label={t("admin.backups.at")}
            type="time"
            value={at}
            onChange={(event) => setAt(event.target.value)}
            className="tabular w-32"
          />
        )}
        <div className="flex items-end gap-2">
          <TextField
            label={t("admin.backups.keep")}
            inputMode="numeric"
            value={keep}
            onChange={(event) => setKeep(event.target.value)}
            error={keepInvalid && keep !== "" ? t("admin.backups.keepInvalid") : undefined}
            className="tabular w-24"
          />
          <span className="mb-2.5">{t("admin.backups.keepUnit")}</span>
        </div>
      </div>
      <span className="text-body-sm text-on-surface-variant">
        {settings.frequency === "off" ? t("admin.backups.off") : nextAt && t("admin.backups.next", { when: nextAt })}
        {settings.frequency !== "off" &&
          settings.timeZone !== zone &&
          ` ${t("admin.backups.otherZone", { zone: settings.timeZone ?? t("admin.backups.serverZone"), yours: zone })}`}
      </span>
      <SaveButton
        disabled={busy || keepInvalid || timeInvalid || !dirty}
        onClick={() =>
          void save(() =>
            admin.putBackups({ frequency, weekday, at, keep: keepNumber, timeZone: zone }),
          )
        }
      />
    </div>
  );
}

/** The file check on the Storage page (§7): the latest result, a running check, what it found, and the schedule. */
function FileCheckSection() {
  const { t, i18n } = useTranslation();
  const format = useFormat();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const query = useQuery(fileCheckQuery);
  const [choosing, setChoosing] = useState(false);
  const [kind, setKind] = useState<"quick" | "full">("quick");
  const [busy, setBusy] = useState(false);
  const [confirmRemove, setConfirmRemove] = useState(false);
  const data = query.data;
  if (!data) return query.isError ? <Banner tone="error">{t("errors.generic")}</Banner> : <Progress label={t("admin.sections.fileCheck")} />;

  const number = (n: number) => n.toLocaleString(i18n.language);
  const time = (value: string) =>
    new Intl.DateTimeFormat(i18n.language === "en" ? "en-GB" : i18n.language, { hour: "2-digit", minute: "2-digit" }).format(new Date(value));
  const when = (value: string, inSentence = false) => {
    const date = format.date(value, { inSentence });
    return date.includes(":") ? date : `${date} ${time(value)}`;
  };
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["admin"] });
  const run = async (action: () => Promise<unknown>, busyMessage?: string) => {
    setBusy(true);
    try {
      await action();
    } catch (error) {
      toast(busyMessage && error instanceof ApiError && error.status === 409 ? busyMessage : t("errors.generic"));
    } finally {
      setBusy(false);
      await refresh();
    }
  };

  const active = data.checks.find((c) => c.status === "queued" || c.status === "running");
  const latest = data.latest?.check;
  const report = data.latest;
  const damaged = report?.damaged ?? [];

  const removeExtra = () =>
    run(async () => {
      setConfirmRemove(false);
      const removed = await admin.removeExtraFiles(latest!.id);
      toast(t("admin.fileCheck.removed", { count: removed.files, size: format.bytes(removed.bytes) }));
    });

  return (
    <Section
      id="fileCheck"
      intro={t("admin.fileCheck.intro")}
      action={
        <Button variant="outlined" icon="play_arrow" disabled={busy || !!active} onClick={() => setChoosing(true)}>
          {t("admin.fileCheck.checkNow")}
        </Button>
      }
    >
      {active ? (
        <div className="flex flex-col gap-3 rounded-md bg-surface-container-lowest p-4">
          <div className="flex flex-wrap items-center gap-3">
            <Icon name="autorenew" className="text-primary" />
            <span className="min-w-0 flex-1 text-body-md">
              <strong className="font-semibold">
                {active.status === "queued"
                  ? t("admin.fileCheck.queued")
                  : active.kind === "full"
                    ? t("admin.fileCheck.runningFull")
                    : t("admin.fileCheck.runningQuick")}
              </strong>{" "}
              {active.requestedBy && <span className="text-on-surface-variant">{active.requestedBy}</span>}
            </span>
            <Button variant="text" disabled={busy || active.stopRequested} onClick={() => void run(admin.stopFileCheck)}>
              {active.stopRequested ? t("admin.fileCheck.stopping") : t("admin.fileCheck.stop")}
            </Button>
          </div>
          {active.status === "running" && active.filesTotal > 0 && (
            <>
              <Progress
                label={t("admin.sections.fileCheck")}
                value={Math.round(
                  (100 * (active.kind === "full" && active.bytesTotal > 0 ? active.bytesChecked / active.bytesTotal : active.filesChecked / active.filesTotal)),
                )}
              />
              <span className="tabular text-body-sm text-on-surface-variant">
                {active.kind === "full"
                  ? t("admin.fileCheck.progressBytes", {
                      checked: number(active.filesChecked),
                      total: number(active.filesTotal),
                      bytes: format.bytes(active.bytesChecked),
                      totalBytes: format.bytes(active.bytesTotal),
                    })
                  : t("admin.fileCheck.progress", { checked: number(active.filesChecked), total: number(active.filesTotal) })}
              </span>
            </>
          )}
        </div>
      ) : !latest ? (
        <Banner tone="info">{t("admin.fileCheck.none")}</Banner>
      ) : latest.status === "failed" ? (
        <Banner tone="error">
          <strong className="font-semibold">{t("admin.fileCheck.failed", { when: when(latest.finishedAt!, true) })}</strong>
          {latest.error && (
            <details className="mt-1">
              <summary className="cursor-pointer text-label-lg">{t("admin.fileCheck.details")}</summary>
              <pre className="m-0 mt-1 font-mono text-body-sm break-words whitespace-pre-wrap">{latest.error}</pre>
            </details>
          )}
        </Banner>
      ) : latest.missing + latest.changed > 0 ? (
        <Banner tone="error">
          <strong className="font-semibold">
            {t("admin.fileCheck.checkedAt", { when: when(latest.finishedAt!, true) })}{" "}
            {latest.missing > 0 && t("admin.fileCheck.missing", { count: latest.missing })}{" "}
            {latest.changed > 0 && t("admin.fileCheck.changed", { count: latest.changed })}
          </strong>{" "}
          {t("admin.fileCheck.problemsHelp", { originals: "/data/originals" })}
        </Banner>
      ) : latest.status === "stopped" ? (
        <Banner tone="warning">
          {t("admin.fileCheck.stopped", {
            when: when(latest.finishedAt!, true),
            checked: number(latest.filesChecked),
            total: number(latest.filesTotal),
          })}
        </Banner>
      ) : (
        <Banner tone="success">
          <strong className="font-semibold">{t("admin.fileCheck.allThere", { count: latest.filesChecked })}</strong>{" "}
          {t("admin.fileCheck.checkedAt", { when: when(latest.finishedAt!, true) })}{" "}
          {data.lastFullAt ? t("admin.fileCheck.contentReadAt", { when: format.date(data.lastFullAt, { inSentence: true }) }) : t("admin.fileCheck.contentNever")}
        </Banner>
      )}

      {damaged.length > 0 && latest && (
        <div className="flex flex-col gap-2">
          <h3 className="m-0 text-title-sm">{t("admin.fileCheck.damaged")}</h3>
          <div className="overflow-x-auto rounded-md bg-surface-container-lowest">
            <table className="w-full border-collapse text-body-md">
              <thead>
                <tr className="text-left text-body-sm text-on-surface-variant">
                  <th className="px-4 py-2.5 font-normal">{t("admin.fileCheck.file")}</th>
                  <th className="px-4 py-2.5 font-normal max-sm:hidden">{t("admin.fileCheck.owner")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.fileCheck.problem")}</th>
                  <th className="px-4 py-2.5 font-normal max-sm:hidden">{t("admin.fileCheck.size")}</th>
                </tr>
              </thead>
              <tbody>
                {damaged.map((problem) => {
                  const [first, ...rest] = problem.files;
                  return (
                    <tr key={problem.path} className="border-t border-outline-variant/60 align-top">
                      <td className="px-4 py-3">
                        <span className="flex flex-col gap-0.5">
                          <span className="break-words">{first ? [...first.folders, first.name].join(" / ") : t("admin.fileCheck.noFile")}</span>
                          <span className="text-body-sm text-on-surface-variant">
                            {first &&
                              [
                                first.current ? t("admin.fileCheck.currentVersion") : t("admin.fileCheck.version", { number: first.version }),
                                first.trashed && t("admin.fileCheck.inTrash"),
                                rest.length > 0 && t("admin.fileCheck.andMore", { count: rest.length }),
                              ]
                                .filter(Boolean)
                                .join(" · ")}
                          </span>
                          {problem.ownerName && <span className="text-body-sm text-on-surface-variant sm:hidden">{problem.ownerName}</span>}
                          <span className="font-mono text-body-sm break-all text-on-surface-variant">{problem.path}</span>
                        </span>
                      </td>
                      <td className="px-4 py-3 max-sm:hidden">{problem.ownerName ?? problem.ownerEmail ?? ""}</td>
                      <td className="px-4 py-3 text-error">{t(`admin.fileCheck.kind.${problem.kind!}`)}</td>
                      <td className="tabular px-4 py-3 max-sm:hidden">{format.bytes(problem.size)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          <span className="text-body-sm text-on-surface-variant">
            {latest.missing + latest.changed > damaged.length &&
              `${t("admin.fileCheck.shown", { shown: number(damaged.length), count: latest.missing + latest.changed })} `}
            {latest.changed > 0 && `${t("admin.fileCheck.changedHelp")} `}
            <a href={`/api/v1/admin/file-check/${latest.id}/problems.csv`} download className="text-label-lg text-primary underline">
              {t("admin.fileCheck.downloadCsv")}
            </a>
          </span>
        </div>
      )}

      {latest && latest.extraFiles > 0 && (
        <div className="flex flex-col gap-2">
          <h3 className="m-0 text-title-sm">{t("admin.fileCheck.extraTitle")}</h3>
          <div className="flex flex-col gap-3 rounded-md bg-surface-container-lowest p-4 text-body-md">
            <span>
              {t("admin.fileCheck.extraBody", { count: latest.extraFiles, size: format.bytes(latest.extraBytes), folder: "/data/originals/blobs" })}
            </span>
            {latest.extraRemovedAt ? (
              <span className="text-on-surface-variant">
                {t("admin.fileCheck.removedBy", { name: latest.extraRemovedBy ?? "", when: when(latest.extraRemovedAt, true) })}
              </span>
            ) : (
              <div className="flex flex-wrap items-center gap-3">
                <Button variant="outlined" icon="delete" disabled={busy || !!active} onClick={() => setConfirmRemove(true)}>
                  {t("admin.fileCheck.removeExtra", { count: latest.extraFiles })}
                </Button>
              </div>
            )}
            {(report?.extra.length ?? 0) > 0 && (
              <details>
                <summary className="cursor-pointer text-label-lg text-primary">{t("admin.fileCheck.showExtra")}</summary>
                <ul className="m-0 mt-2 flex list-none flex-col gap-1 p-0 font-mono text-body-sm text-on-surface-variant">
                  {report!.extra.map((file) => (
                    <li key={file.path} className="break-all">
                      {file.path} · {format.bytes(file.size)}
                    </li>
                  ))}
                </ul>
              </details>
            )}
            <span className="text-body-sm text-on-surface-variant">{t("admin.fileCheck.extraHint")}</span>
          </div>
        </div>
      )}

      {latest && latest.countsFixed > 0 && (
        <Banner tone="warning" icon="build">
          <strong className="font-semibold">{t("admin.fileCheck.countsFixed", { count: latest.countsFixed })}</strong>{" "}
          {t("admin.fileCheck.countsFixedBody")}
        </Banner>
      )}

      <FileCheckSchedule
        key={JSON.stringify(data.settings)}
        settings={data.settings}
        next={data.nextAt && data.nextKind ? { when: when(data.nextAt, true), kind: data.nextKind } : null}
      />

      {data.checks.length > 0 && (
        <div className="flex flex-col gap-2">
          <h3 className="m-0 text-title-sm">{t("admin.fileCheck.recent")}</h3>
          <div className="overflow-x-auto rounded-md bg-surface-container-lowest">
            <table className="w-full border-collapse text-body-md">
              <thead>
                <tr className="text-left text-body-sm text-on-surface-variant">
                  <th className="px-4 py-2.5 font-normal">{t("admin.fileCheck.when")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.fileCheck.kindColumn")}</th>
                  <th className="px-4 py-2.5 font-normal max-sm:hidden">{t("admin.fileCheck.took")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.fileCheck.result")}</th>
                </tr>
              </thead>
              <tbody>
                {data.checks.map((check) => {
                  const problems = check.missing + check.changed > 0;
                  const done = check.status === "done" || check.status === "stopped";
                  const result =
                    check.status === "failed"
                      ? t("admin.fileCheck.resultFailed")
                      : !done
                        ? t("admin.fileCheck.inProgress")
                        : [
                            check.status === "stopped" && t("admin.fileCheck.resultStopped"),
                            check.missing > 0 && t("admin.fileCheck.resultMissing", { count: check.missing }),
                            check.changed > 0 && t("admin.fileCheck.resultChanged", { count: check.changed }),
                            !problems && check.status === "done" && t("admin.fileCheck.resultClean"),
                            check.extraFiles > 0 && t("admin.fileCheck.resultExtra", { count: check.extraFiles }),
                          ]
                            .filter(Boolean)
                            .join(" · ");
                  const bad = problems || check.status === "failed";
                  return (
                    <tr key={check.id} className={`border-t border-outline-variant/60 ${bad ? "bg-error-container/30" : ""}`}>
                      <td className="px-4 py-3">
                        <span className="flex items-center gap-2">
                          <Icon
                            name={bad ? "error" : check.status === "done" ? "check_circle" : check.status === "stopped" ? "do_not_disturb_on" : "hourglass_top"}
                            size="sm"
                            className={bad ? "text-error" : check.status === "done" ? "text-success" : "text-on-surface-variant"}
                          />
                          <span className="tabular">{when(check.finishedAt ?? check.startedAt ?? check.queuedAt)}</span>
                        </span>
                      </td>
                      <td className="px-4 py-3">{check.kind === "full" ? t("admin.fileCheck.full") : t("admin.fileCheck.quick")}</td>
                      <td className="tabular px-4 py-3 max-sm:hidden">
                        {check.finishedAt && check.startedAt
                          ? formatDuration((new Date(check.finishedAt).getTime() - new Date(check.startedAt).getTime()) / 1000)
                          : ""}
                      </td>
                      <td className="px-4 py-3 text-on-surface-variant">{result}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <Dialog
        open={choosing}
        onOpenChange={setChoosing}
        title={t("admin.fileCheck.dialogTitle")}
        width="sm"
        footer={
          <>
            <Button variant="text" onClick={() => setChoosing(false)}>
              {t("common.cancel")}
            </Button>
            <Button
              onClick={() => {
                setChoosing(false);
                void run(() => admin.checkFilesNow(kind), t("admin.fileCheck.busy"));
              }}
            >
              {t("admin.fileCheck.start")}
            </Button>
          </>
        }
      >
        <div role="radiogroup" aria-label={t("admin.fileCheck.dialogTitle")} className="flex flex-col gap-2">
          {(["quick", "full"] as const).map((option) => (
            <label key={option} className="flex cursor-pointer items-start gap-3 rounded-md p-2 hover:bg-on-surface/8">
              <input
                type="radio"
                name="file-check-kind"
                checked={kind === option}
                onChange={() => setKind(option)}
                className="mt-1 size-4.5 accent-primary"
              />
              <span className="flex flex-col">
                <span className="text-title-sm">{t(`admin.fileCheck.${option}`)}</span>
                <span className="text-body-sm text-on-surface-variant">{t(`admin.fileCheck.${option}Hint`)}</span>
              </span>
            </label>
          ))}
        </div>
      </Dialog>

      <Dialog
        open={confirmRemove}
        onOpenChange={setConfirmRemove}
        title={t("admin.fileCheck.removeTitle")}
        description={latest ? t("admin.fileCheck.removeText", { count: latest.extraFiles, size: format.bytes(latest.extraBytes) }) : undefined}
        width="sm"
        footer={
          <>
            <Button variant="text" onClick={() => setConfirmRemove(false)}>
              {t("common.cancel")}
            </Button>
            <Button variant="danger" onClick={() => void removeExtra()}>
              {t("admin.fileCheck.remove")}
            </Button>
          </>
        }
      />
    </Section>
  );
}

function FileCheckSchedule({
  settings,
  next,
}: {
  settings: FileCheckSettings;
  next: { when: string; kind: "quick" | "full" | null } | null;
}) {
  const { t } = useTranslation();
  const { busy, save } = useSave();
  const weeklyId = useId();
  const monthlyId = useId();
  const put = (change: Partial<FileCheckSettings>) => !busy && void save(() => admin.putFileCheck({ ...settings, ...change }));
  return (
    <div className="flex flex-col gap-3">
      <h3 className="m-0 text-title-sm">{t("admin.fileCheck.automatic")}</h3>
      {(
        [
          { id: weeklyId, key: "weekly", checked: settings.weekly },
          { id: monthlyId, key: "monthly", checked: settings.monthly },
        ] as const
      ).map((row) => (
        <div key={row.key} className="flex items-center gap-4">
          <label htmlFor={row.id} className="flex min-w-0 flex-1 cursor-pointer flex-col">
            <span className="text-title-sm">{t(`admin.fileCheck.${row.key}`)}</span>
            <span className="text-body-sm text-on-surface-variant">{t(`admin.fileCheck.${row.key}Hint`)}</span>
          </label>
          <Switch id={row.id} checked={row.checked} onCheckedChange={(checked) => put({ [row.key]: checked })} />
        </div>
      ))}
      <span className="text-body-sm text-on-surface-variant">
        {next
          ? t("admin.fileCheck.next", { when: next.when, kind: (next.kind === "full" ? t("admin.fileCheck.full") : t("admin.fileCheck.quick")).toLowerCase() })
          : t("admin.fileCheck.nextOff")}
      </span>
    </div>
  );
}

/** The export (§7.1): copies of people's files as ordinary folders, in the export folder. */
function ExportSection() {
  const { t, i18n } = useTranslation();
  const format = useFormat();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const query = useQuery(exportQuery);
  const [choosing, setChoosing] = useState(false);
  const [busy, setBusy] = useState(false);
  const data = query.data;
  if (!data) return query.isError ? <Banner tone="error">{t("errors.generic")}</Banner> : <Progress label={t("admin.sections.export")} />;

  const number = (n: number) => n.toLocaleString(i18n.language);
  const time = (value: string) =>
    new Intl.DateTimeFormat(i18n.language === "en" ? "en-GB" : i18n.language, { hour: "2-digit", minute: "2-digit" }).format(new Date(value));
  const when = (value: string) => {
    const date = format.date(value);
    return date.includes(":") ? date : `${date} ${time(value)}`;
  };
  const run = async (action: () => Promise<unknown>, busyMessage?: string) => {
    setBusy(true);
    try {
      await action();
    } catch (error) {
      toast(busyMessage && error instanceof ApiError && error.status === 409 ? busyMessage : t("errors.generic"));
    } finally {
      setBusy(false);
      await queryClient.invalidateQueries({ queryKey: ["admin", "export"] });
    }
  };

  const active = data.exports.find((e) => e.status === "queued" || e.status === "running");
  const ready = !!data.folder && data.folderExists;
  const latest = data.exports.find((e) => e.finishedAt);
  const name = (e: ExportRun) => e.userName ?? e.userEmail ?? "";
  const whose = (e: ExportRun) =>
    e.trigger === "afterBackup"
      ? t("admin.export.afterBackupRun")
      : e.userId
        ? e.includeVersions
          ? t("admin.export.versionsOf", { name: name(e) })
          : name(e)
        : e.includeVersions
          ? t("admin.export.versionsOf", { name: t("admin.export.everyone") })
          : t("admin.export.everyone");

  return (
    <Section
      id="export"
      intro={t("admin.export.intro")}
      action={
        <Button variant="outlined" icon="file_export" disabled={busy || !!active || !ready} onClick={() => setChoosing(true)}>
          {t("admin.export.exportNow")}
        </Button>
      }
    >
      {!data.folder ? (
        <Banner tone="warning">
          <strong className="font-semibold">{t("admin.export.notSet")}</strong> {t("admin.export.notSetBody", { folder: "/data/exports" })}
        </Banner>
      ) : !data.folderExists ? (
        <Banner tone="error">{t("admin.export.notFound", { folder: data.folder })}</Banner>
      ) : (
        <div className="flex flex-wrap items-center gap-3 rounded-md bg-surface-container-lowest px-4 py-3 text-body-md">
          <Icon name="folder" className="text-primary" />
          <span className="min-w-0 flex-1">
            <strong className="font-semibold">{t("admin.export.folder")}</strong> <code className="font-mono text-body-sm">{data.folder}</code>
            <span className="text-on-surface-variant">
              {[
                data.freeBytes != null && t("admin.export.free", { size: format.bytes(data.freeBytes) }),
                data.lastExportBytes != null && t("admin.export.lastSize", { size: format.bytes(data.lastExportBytes) }),
              ]
                .filter(Boolean)
                .map((part) => ` · ${part}`)
                .join("")}
            </span>
          </span>
        </div>
      )}

      {active && (
        <div className="flex flex-col gap-3 rounded-md bg-surface-container-lowest p-4">
          <div className="flex flex-wrap items-center gap-3">
            <Icon name="autorenew" className="text-primary" />
            <span className="min-w-0 flex-1 text-body-md">
              <strong className="font-semibold">
                {active.status === "queued"
                  ? t("admin.export.queued")
                  : active.userId
                    ? t("admin.export.runningOne", { name: name(active) })
                    : t("admin.export.runningEveryone")}
              </strong>{" "}
              <span className="text-on-surface-variant">
                {[active.includeVersions && t("admin.export.withVersions"), active.requestedBy && t("admin.export.startedBy", { name: active.requestedBy })]
                  .filter(Boolean)
                  .join(" · ")}
              </span>
            </span>
            <Button variant="text" disabled={busy || active.stopRequested} onClick={() => void run(admin.stopExport)}>
              {active.stopRequested ? t("admin.export.stopping") : t("admin.export.stop")}
            </Button>
          </div>
          {active.status === "running" && active.filesTotal > 0 && (
            <>
              <Progress
                label={t("admin.sections.export")}
                value={Math.round(100 * (active.bytesTotal > 0 ? active.bytesDone / active.bytesTotal : active.filesDone / active.filesTotal))}
              />
              <span className="tabular text-body-sm text-on-surface-variant">
                {t("admin.export.progress", { done: number(active.filesDone), total: number(active.filesTotal), copied: number(active.copied) })}
                {active.removed > 0 && ` · ${t("admin.export.removed", { count: active.removed })}`}
              </span>
            </>
          )}
        </div>
      )}

      {!active && latest?.status === "failed" && latest.error && <Banner tone="error">{latest.error}</Banner>}
      {!active && latest && latest.skipped > 0 && (
        <Banner tone="warning">
          <strong className="font-semibold">{t("admin.export.skippedTitle", { count: latest.skipped })}</strong> {t("admin.export.skippedBody")}
          <details className="mt-1">
            <summary className="cursor-pointer text-label-lg">{t("admin.export.showSkipped")}</summary>
            <ul className="m-0 mt-1 flex list-none flex-col gap-0.5 p-0 font-mono text-body-sm">
              {latest.skippedFiles.map((file) => (
                <li key={file} className="break-all">
                  {file}
                </li>
              ))}
              {latest.skipped > latest.skippedFiles.length && <li>{t("admin.export.andMore", { count: latest.skipped - latest.skippedFiles.length })}</li>}
            </ul>
          </details>
        </Banner>
      )}

      <ExportSchedule key={String(data.settings.afterBackup)} afterBackup={data.settings.afterBackup} />

      {data.exports.length > 0 && (
        <div className="flex flex-col gap-2">
          <h3 className="m-0 text-title-sm">{t("admin.export.recent")}</h3>
          <div className="overflow-x-auto rounded-md bg-surface-container-lowest">
            <table className="w-full border-collapse text-body-md">
              <thead>
                <tr className="text-left text-body-sm text-on-surface-variant">
                  <th className="px-4 py-2.5 font-normal">{t("admin.export.when")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.export.whose")}</th>
                  <th className="px-4 py-2.5 font-normal max-sm:hidden">{t("admin.export.took")}</th>
                  <th className="px-4 py-2.5 font-normal">{t("admin.export.result")}</th>
                </tr>
              </thead>
              <tbody>
                {data.exports.map((e) => {
                  const failed = e.status === "failed";
                  const finished = e.status === "done" || e.status === "stopped";
                  const result = failed
                    ? (e.error ?? "")
                    : !finished
                      ? t("admin.export.inProgress")
                      : [
                          e.status === "stopped" && t("admin.export.resultStopped"),
                          t("admin.export.resultFiles", { count: e.filesDone }),
                          e.copied === e.filesDone && e.copied > 0 ? t("admin.export.resultAllCopied") : t("admin.export.resultCopied", { count: e.copied }),
                          e.removed > 0 && t("admin.export.removed", { count: e.removed }),
                          e.skipped > 0 && t("admin.export.resultSkipped", { count: e.skipped }),
                        ]
                          .filter(Boolean)
                          .join(" · ");
                  return (
                    <tr key={e.id} className={`border-t border-outline-variant/60 align-top ${failed ? "bg-error-container/30" : ""}`}>
                      <td className="px-4 py-3">
                        <span className="flex items-center gap-2">
                          <Icon
                            name={failed ? "error" : e.status === "done" ? "check_circle" : e.status === "stopped" ? "do_not_disturb_on" : "hourglass_top"}
                            size="sm"
                            className={failed ? "text-error" : e.status === "done" ? "text-success" : "text-on-surface-variant"}
                          />
                          <span className="tabular">{when(e.finishedAt ?? e.startedAt ?? e.queuedAt)}</span>
                        </span>
                      </td>
                      <td className="px-4 py-3">{whose(e)}</td>
                      <td className="tabular px-4 py-3 max-sm:hidden">
                        {e.finishedAt && e.startedAt ? formatDuration((new Date(e.finishedAt).getTime() - new Date(e.startedAt).getTime()) / 1000) : ""}
                      </td>
                      <td className={`px-4 py-3 break-words ${failed ? "text-error" : "text-on-surface-variant"}`}>{result}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {choosing && (
        <ExportDialog
          people={data.people}
          size={format.bytes(data.currentBytes)}
          onClose={() => setChoosing(false)}
          onStart={(userId, versions) => {
            setChoosing(false);
            void run(() => admin.exportNow(userId, versions), t("admin.export.busy"));
          }}
        />
      )}
    </Section>
  );
}

function ExportDialog({
  people,
  size,
  onClose,
  onStart,
}: {
  people: number;
  size: string;
  onClose: () => void;
  onStart: (userId: string | null, includeVersions: boolean) => void;
}) {
  const { t } = useTranslation();
  const users = useQuery(adminUsersQuery);
  const [everyone, setEveryone] = useState(true);
  const [userId, setUserId] = useState("");
  const [versions, setVersions] = useState(false);
  const personId = useId();
  const sorted = [...(users.data ?? [])].sort((a, b) => a.displayName.localeCompare(b.displayName));
  return (
    <Dialog
      open
      onOpenChange={(open) => !open && onClose()}
      title={t("admin.export.dialogTitle")}
      width="sm"
      footer={
        <>
          <Button variant="text" onClick={onClose}>
            {t("common.cancel")}
          </Button>
          <Button disabled={!everyone && !userId} onClick={() => onStart(everyone ? null : userId, versions)}>
            {t("admin.export.start")}
          </Button>
        </>
      }
    >
      <div className="flex flex-col gap-4">
        <fieldset className="m-0 flex flex-col gap-2 border-0 p-0">
          <legend className="mb-2 text-title-sm">{t("admin.export.whoseLegend")}</legend>
          <label className="flex cursor-pointer items-center gap-3 text-body-lg">
            <input type="radio" name="export-whose" checked={everyone} onChange={() => setEveryone(true)} className="size-4.5 accent-primary" />
            <span>
              {t("admin.export.everyoneOption")}{" "}
              <span className="text-body-md text-on-surface-variant">· {t("admin.export.everyoneHint", { count: people, size })}</span>
            </span>
          </label>
          <label className="flex cursor-pointer items-center gap-3 text-body-lg">
            <input type="radio" name="export-whose" checked={!everyone} onChange={() => setEveryone(false)} className="size-4.5 accent-primary" />
            {t("admin.export.oneOption")}
          </label>
          <select
            id={personId}
            aria-label={t("admin.export.choosePerson")}
            value={userId}
            disabled={everyone}
            onChange={(event) => setUserId(event.target.value)}
            className="ml-7.5 h-control rounded-sm border border-outline bg-surface-container-lowest px-3 text-body-lg text-on-surface disabled:opacity-38"
          >
            <option value="">{t("admin.export.choosePerson")}</option>
            {sorted.map((user) => (
              <option key={user.id} value={user.id}>
                {user.email ? `${user.displayName} (${user.email})` : user.displayName}
              </option>
            ))}
          </select>
        </fieldset>
        <label className="flex cursor-pointer items-start gap-3">
          <input type="checkbox" checked={versions} onChange={(event) => setVersions(event.target.checked)} className="mt-1 size-4.5 accent-primary" />
          <span className="flex flex-col">
            <span className="text-title-sm">{t("admin.export.versions")}</span>
            <span className="text-body-sm text-on-surface-variant">{t("admin.export.versionsHint")}</span>
          </span>
        </label>
        <p className="m-0 rounded-md bg-surface-container px-4 py-3 text-body-md text-on-surface-variant">{t("admin.export.where")}</p>
      </div>
    </Dialog>
  );
}

function ExportSchedule({ afterBackup }: { afterBackup: boolean }) {
  const { t } = useTranslation();
  const { busy, save } = useSave();
  const id = useId();
  return (
    <div className="flex flex-col gap-3">
      <h3 className="m-0 text-title-sm">{t("admin.export.keepTitle")}</h3>
      <div className="flex items-center gap-4">
        <label htmlFor={id} className="flex min-w-0 flex-1 cursor-pointer flex-col">
          <span className="text-title-sm">{t("admin.export.afterBackup")}</span>
          <span className="text-body-sm text-on-surface-variant">{t("admin.export.afterBackupHint")}</span>
        </label>
        <Switch
          id={id}
          checked={afterBackup}
          onCheckedChange={(checked) => !busy && void save(() => admin.putExport({ afterBackup: checked }))}
        />
      </div>
    </div>
  );
}
