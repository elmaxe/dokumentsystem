import type { AuditCategory, AuditEntry } from "@dokument/api";
import { Banner, Button, Icon, Progress, TextField, useFormat, useSnackbar } from "@dokument/ui";
import { keepPreviousData, useInfiniteQuery, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useId, useState } from "react";
import { useTranslation } from "react-i18next";
import { AdminFrame } from "./AdminPage";
import { admin, adminUsersQuery, auditParams, fetchAuditPage, type AuditFilters } from "./adminApi";

const periods = [1, 7, 30, 365, null] as const;
const categories: AuditCategory[] = ["files", "sharing", "admin"];
const selectClass = "h-control rounded-sm border border-outline bg-surface-container-lowest px-3 text-body-lg text-on-surface";

/** Admin › Audit log (§18): everything people, links and the system did, newest first. */
export function AdminAuditPage() {
  const { t, i18n } = useTranslation();
  const format = useFormat();
  const users = useQuery(adminUsersQuery);
  const [filters, setFilters] = useState<AuditFilters>({ person: "", what: "", days: 30, q: "" });
  const [typed, setTyped] = useState("");
  const [now] = useState(() => Date.now());
  const personId = useId();
  const whatId = useId();
  const periodId = useId();

  useEffect(() => {
    const timer = setTimeout(() => setFilters((f) => ({ ...f, q: typed })), 400);
    return () => clearTimeout(timer);
  }, [typed]);

  const log = useInfiniteQuery({
    queryKey: ["admin", "audit", filters, now],
    queryFn: ({ pageParam }) => fetchAuditPage(filters, now, pageParam),
    initialPageParam: undefined as { at: string; id: string } | undefined,
    getNextPageParam: (last) => {
      const end = last.entries.at(-1);
      return last.more && end ? { at: end.at, id: end.id } : undefined;
    },
    placeholderData: keepPreviousData,
  });
  const first = log.data?.pages[0];
  const entries = log.data?.pages.flatMap((page) => page.entries) ?? [];
  const people = new Map((users.data ?? []).map((user) => [user.id, user.displayName]));

  const time = (value: string) =>
    new Intl.DateTimeFormat(i18n.language === "en" ? "en-GB" : i18n.language, { hour: "2-digit", minute: "2-digit" }).format(new Date(value));
  const when = (value: string) => {
    const date = format.date(value);
    return date.includes(":") ? date : `${date} ${time(value)}`;
  };
  const csv = new URLSearchParams();
  for (const [key, value] of Object.entries(auditParams(filters, now))) {
    for (const item of [value].flat()) if (item) csv.append(key, item);
  }
  const filtered = filters.person !== "" || filters.what !== "" || filters.days !== 30 || filters.q !== "";

  return (
    <AdminFrame title={t("admin.nav.audit")}>
      <div className="flex flex-wrap items-start justify-between gap-3">
        <p className="m-0 max-w-160 text-body-md text-on-surface-variant">{t("admin.audit.intro")}</p>
        <a href={`/api/v1/admin/audit.csv?${csv.toString()}`} download className="no-underline">
          <Button variant="outlined" icon="download" tabIndex={-1}>
            {t("admin.audit.csv")}
          </Button>
        </a>
      </div>

      <div className="flex flex-wrap items-end gap-3">
        <TextField
          label={t("admin.audit.search")}
          icon="search"
          value={typed}
          onChange={(event) => setTyped(event.target.value)}
          className="w-full sm:w-64"
        />
        <div className="flex flex-col gap-1">
          <label htmlFor={personId} className="text-label-lg">
            {t("admin.audit.person")}
          </label>
          <select id={personId} value={filters.person} onChange={(e) => setFilters({ ...filters, person: e.target.value })} className={selectClass}>
            <option value="">{t("admin.audit.everyone")}</option>
            {(users.data ?? []).map((user) => (
              <option key={user.id} value={user.id}>
                {user.displayName}
              </option>
            ))}
            <option value="links">{t("admin.audit.links")}</option>
            <option value="system">{t("admin.audit.system")}</option>
          </select>
        </div>
        <div className="flex flex-col gap-1">
          <label htmlFor={whatId} className="text-label-lg">
            {t("admin.audit.what")}
          </label>
          <select
            id={whatId}
            value={filters.what}
            onChange={(e) => setFilters({ ...filters, what: e.target.value as AuditCategory | "" })}
            className={selectClass}
          >
            <option value="">{t("admin.audit.everything")}</option>
            {categories.map((category) => (
              <option key={category} value={category}>
                {t(`admin.audit.category.${category}`)}
              </option>
            ))}
          </select>
        </div>
        <div className="flex flex-col gap-1">
          <label htmlFor={periodId} className="text-label-lg">
            {t("admin.audit.period")}
          </label>
          <select
            id={periodId}
            value={String(filters.days ?? "")}
            onChange={(e) => setFilters({ ...filters, days: e.target.value ? Number(e.target.value) : null })}
            className={selectClass}
          >
            {periods.map((days) => (
              <option key={String(days)} value={String(days ?? "")}>
                {days ? t("admin.audit.lastDays", { count: days }) : t("admin.audit.allTime")}
              </option>
            ))}
          </select>
        </div>
        {filtered && (
          <Button
            variant="text"
            onClick={() => {
              setTyped("");
              setFilters({ person: "", what: "", days: 30, q: "" });
            }}
          >
            {t("admin.audit.clear")}
          </Button>
        )}
      </div>

      {log.isError ? (
        <Banner tone="error">{t("errors.generic")}</Banner>
      ) : !log.data ? (
        <Progress label={t("admin.nav.audit")} />
      ) : entries.length === 0 ? (
        <Banner tone="info">{t("admin.audit.none")}</Banner>
      ) : (
        <>
        <ul className="m-0 flex list-none flex-col rounded-md bg-surface-container-lowest p-0 md:hidden">
          {entries.map((entry) => (
            <li key={entry.id} className="flex flex-col gap-0.5 border-outline-variant/60 px-4 py-3 not-first:border-t">
              <span className="text-body-md">
                <span className="font-semibold">{actor(entry, t)}</span> · {action(entry, t)}
              </span>
              {entry.target && <span className="text-body-md break-words">{entry.target}</span>}
              {summary(entry, t, format.bytes, people) && (
                <span className="text-body-sm break-words text-on-surface-variant">{summary(entry, t, format.bytes, people)}</span>
              )}
              <span className="tabular text-body-sm text-on-surface-variant">{[when(entry.at), from(entry, t)].filter(Boolean).join(" · ")}</span>
            </li>
          ))}
        </ul>
        <div className="overflow-x-auto rounded-md bg-surface-container-lowest max-md:hidden">
          <table className="w-full border-collapse text-body-md">
            <thead>
              <tr className="text-left text-body-sm text-on-surface-variant">
                <th className="px-4 py-2.5 font-normal whitespace-nowrap">{t("admin.audit.when")}</th>
                <th className="px-4 py-2.5 font-normal">{t("admin.audit.who")}</th>
                <th className="px-4 py-2.5 font-normal">{t("admin.audit.whatColumn")}</th>
                <th className="px-4 py-2.5 font-normal">{t("admin.audit.target")}</th>
                <th className="min-w-44 px-4 py-2.5 font-normal">{t("admin.audit.from")}</th>
              </tr>
            </thead>
            <tbody>
              {entries.map((entry) => (
                <tr key={entry.id} className="border-t border-outline-variant/60 align-top">
                  <td className="tabular px-4 py-3 whitespace-nowrap">{when(entry.at)}</td>
                  <td className="px-4 py-3">
                    <span title={entry.actorEmail ?? undefined}>{actor(entry, t)}</span>
                  </td>
                  <td className="px-4 py-3">{action(entry, t)}</td>
                  <td className="px-4 py-3 break-words">
                    <span className="flex flex-col gap-0.5">
                      {entry.target && <span>{entry.target}</span>}
                      {summary(entry, t, format.bytes, people) && (
                        <span className={entry.target ? "text-body-sm text-on-surface-variant" : undefined}>
                          {summary(entry, t, format.bytes, people)}
                        </span>
                      )}
                    </span>
                  </td>
                  <td className="px-4 py-3 text-body-sm text-on-surface-variant">{from(entry, t)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        </>
      )}

      {log.hasNextPage && (
        <div className="flex justify-center">
          <Button variant="outlined" disabled={log.isFetchingNextPage} onClick={() => void log.fetchNextPage()}>
            {t("admin.audit.older")}
          </Button>
        </div>
      )}

      {first && <Retention keepMonths={first.keepMonths} choices={first.choices} oldestAt={first.oldestAt} />}
    </AdminFrame>
  );
}

function Retention({ keepMonths, choices, oldestAt }: { keepMonths: number | null; choices: (number | null)[]; oldestAt: string | null }) {
  const { t } = useTranslation();
  const format = useFormat();
  const toast = useSnackbar();
  const queryClient = useQueryClient();
  const id = useId();
  const [busy, setBusy] = useState(false);
  const change = async (value: number | null) => {
    setBusy(true);
    try {
      await admin.putAudit(value);
      toast(t("common.saved"));
    } catch {
      toast(t("errors.generic"));
    } finally {
      setBusy(false);
      await queryClient.invalidateQueries({ queryKey: ["admin", "audit"] });
    }
  };
  return (
    <section aria-labelledby={`${id}-title`} className="flex flex-wrap items-center gap-4 rounded-lg bg-surface-container-low p-4 sm:px-6">
      <Icon name="history" className="text-primary" />
      <span className="flex min-w-0 flex-1 flex-col">
        <label id={`${id}-title`} htmlFor={id} className="text-title-sm">
          {t("admin.audit.keep")}
        </label>
        <span className="text-body-sm text-on-surface-variant">
          {t("admin.audit.keepHint")} {oldestAt && t("admin.audit.oldest", { when: format.date(oldestAt, { inSentence: true }) })}
        </span>
      </span>
      <select
        id={id}
        disabled={busy}
        value={String(keepMonths ?? "")}
        onChange={(e) => void change(e.target.value ? Number(e.target.value) : null)}
        className={selectClass}
      >
        {choices.map((months) => (
          <option key={String(months)} value={String(months ?? "")}>
            {months === null ? t("admin.audit.forever") : months % 12 === 0 ? t("admin.audit.years", { count: months / 12 }) : t("admin.audit.months", { count: months })}
          </option>
        ))}
      </select>
    </section>
  );
}

type T = ReturnType<typeof useTranslation>["t"];

function action(entry: AuditEntry, t: T) {
  return t(`admin.audit.actions.${entry.action.replace(".", "_")}`, { defaultValue: entry.action });
}

function actor(entry: AuditEntry, t: T) {
  switch (entry.actorKind) {
    case "system":
      return t("admin.audit.system");
    case "link":
      return t("admin.audit.link");
    default:
      return entry.actorName ?? entry.actorEmail ?? t("admin.audit.removedPerson");
  }
}

/** The details worth reading, e.g. who a folder was shared with or how many files an export copied. */
function summary(entry: AuditEntry, t: T, bytes: (n: number) => string, people: Map<string, string>) {
  const d = (entry.details ?? {}) as Record<string, unknown>;
  const text = (key: string) => (typeof d[key] === "string" ? (d[key] as string) : null);
  const number = (key: string) => (typeof d[key] === "number" ? (d[key] as number) : null);
  const list = (key: string) => (Array.isArray(d[key]) ? (d[key] as unknown[]).map(String) : []);
  const parts: string[] = [];
  const person = text("user") && people.get(text("user")!);
  if (person && !entry.action.startsWith("export.")) parts.push(person);
  if (text("role")) parts.push(t("admin.audit.detail.role", { role: t(`share.roles.${text("role")}`, { defaultValue: text("role") }).toLowerCase() }));
  if (entry.action === "node.rename" && text("from") && text("to")) parts.push(`${text("from")} → ${text("to")}`);
  if (text("key")) parts.push(t("admin.audit.detail.setting", { name: text("key") }));
  if (text("kind")) parts.push(t(`admin.audit.detail.kind.${text("kind")}`, { defaultValue: text("kind") }));
  if (number("size") !== null) parts.push(bytes(number("size")!));
  if (entry.action.startsWith("export.")) {
    parts.push(person ?? t("admin.audit.detail.everyone"));
    if (d.versions === true) parts.push(t("admin.audit.detail.versions"));
    if (number("files") !== null)
      parts.push(t("admin.audit.detail.exported", { count: number("files")!, copied: number("copied") ?? 0, removed: number("removed") ?? 0 }));
  }
  const added = list("added");
  const removed = entry.action === "file.tags_change" ? list("removed") : [];
  if (added.length + removed.length > 0) parts.push([...added.map((a) => `+${a}`), ...removed.map((r) => `−${r}`)].join(" "));
  return parts.join(" · ");
}

/** Where it came from: the address and a short name for the device. */
function from(entry: AuditEntry, t: T) {
  const found = device(entry.userAgent);
  const name = found && (found.os ? t("admin.audit.device", { browser: found.browser, os: found.os }) : found.browser);
  return [entry.ip, name].filter(Boolean).join(" · ");
}

const browsers: [RegExp, string][] = [
  [/Dokument/i, "Dokument app"],
  [/Edg\//, "Edge"],
  [/Firefox\//, "Firefox"],
  [/Chrome\//, "Chrome"],
  [/Safari\//, "Safari"],
];
const systems: [RegExp, string][] = [
  [/Windows/, "Windows"],
  [/Android/, "Android"],
  [/iPhone|iPad/, "iOS"],
  [/Mac OS X/, "macOS"],
  [/Linux/, "Linux"],
];

/** The browser and system from a user agent, or the start of it when it isn't a browser we know. */
function device(userAgent: string | null | undefined): { browser: string; os?: string } | null {
  if (!userAgent) return null;
  const browser = browsers.find(([pattern]) => pattern.test(userAgent))?.[1];
  const os = systems.find(([pattern]) => pattern.test(userAgent))?.[1];
  if (!browser) return { browser: userAgent.length > 40 ? `${userAgent.slice(0, 40)}…` : userAgent };
  return { browser, os };
}
