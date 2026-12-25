import type { ProbeResult, SystemStatus } from "@dokument/api";
import { Banner, Icon, Progress, useFormat } from "@dokument/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { AdminFrame } from "./AdminPage";
import { mlStatusQuery, systemQuery } from "./adminApi";

type Tone = "good" | "warn" | "bad";
const toneClass: Record<Tone, string> = { good: "text-primary", warn: "text-tertiary", bad: "text-error" };
const toneIcon: Record<Tone, string> = { good: "check_circle", warn: "warning", bad: "error" };

/** Admin › System (§22): how the server is doing, at a glance. Nothing to change here. */
export function AdminSystemPage() {
  const { t } = useTranslation();
  const system = useQuery(systemQuery);
  return (
    <AdminFrame title={t("admin.nav.system")}>
      {system.isError ? (
        <Banner tone="error">{t("errors.generic")}</Banner>
      ) : !system.data ? (
        <Progress label={t("admin.nav.system")} />
      ) : (
        <SystemStatusView status={system.data} />
      )}
    </AdminFrame>
  );
}

function SystemStatusView({ status }: { status: SystemStatus }) {
  const { t } = useTranslation();
  const format = useFormat();
  const ml = useQuery(mlStatusQuery);
  const when = (at: string) => format.date(at);

  const backup = status.lastBackup;
  const check = status.lastFileCheck;
  const run = status.lastExport;
  const backupTone: Tone = !backup ? "warn" : backup.status === "done" ? "good" : "bad";
  const checkTone: Tone =
    !check || check.status === "stopped" ? "warn" : check.status === "failed" || check.problems > 0 ? "bad" : "good";
  const exportTone: Tone = !run ? "good" : run.status === "failed" ? "bad" : run.problems > 0 || run.status === "stopped" ? "warn" : "good";
  const jobsTone: Tone = status.jobsFailed > 0 ? "warn" : "good";

  return (
    <>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Tile
          tone={backupTone}
          label={t("admin.system.backup")}
          value={
            !backup
              ? t("admin.system.never")
              : backup.status === "done"
                ? when(backup.at)
                : t("admin.system.backupFailed", { when: when(backup.at) })
          }
          link={<PlaceLink to="/admin/storage" hash="admin-backups" label={t("admin.system.backupsLink")} />}
        />
        <Tile
          tone={checkTone}
          label={t("admin.system.fileCheck")}
          value={
            !check
              ? t("admin.system.never")
              : check.status === "failed"
                ? t("admin.system.couldNotRun", { when: when(check.at) })
                : check.status === "stopped"
                  ? t("admin.system.stopped", { when: when(check.at) })
                : check.problems > 0
                  ? t("admin.system.problems", { count: check.problems })
                  : t("admin.system.allThere", { when: when(check.at) })
          }
          link={<PlaceLink to="/admin/storage" hash="admin-fileCheck" label={t("admin.system.fileCheckLink")} />}
        />
        <Tile
          tone={exportTone}
          label={t("admin.system.export")}
          value={
            !run
              ? t("admin.system.never")
              : run.status === "failed"
                ? t("admin.system.couldNotRun", { when: when(run.at) })
                : run.status === "stopped"
                  ? t("admin.system.stopped", { when: when(run.at) })
                : run.problems > 0
                  ? t("admin.system.skipped", { count: run.problems })
                  : when(run.at)
          }
          link={<PlaceLink to="/admin/storage" hash="admin-export" label={t("admin.system.exportLink")} />}
        />
        <Tile
          tone={jobsTone}
          label={t("admin.system.jobs")}
          value={[
            t("admin.system.running", { count: status.jobsRunning }),
            t("admin.system.waiting", { count: status.jobsWaiting }),
            ...(status.jobsFailed > 0 ? [t("admin.system.failed", { count: status.jobsFailed })] : []),
          ].join(" · ")}
          link={<PlaceLink to="/admin/jobs" label={t("admin.nav.jobs")} />}
        />
      </div>

      <Card title={t("admin.system.disk")}>
        <Row label={t("admin.system.stored")} value={format.bytes(status.storedBytes)} />
        <Row label={t("admin.system.database")} value={format.bytes(status.databaseBytes)} />
        {status.backupsBytes !== null && <Row label={t("admin.system.backups")} value={format.bytes(status.backupsBytes)} />}
        <p className="m-0 px-4 pb-3 text-body-sm text-on-surface-variant sm:px-6">
          <PlaceLink to="/admin/storage" label={t("admin.system.diskLink")} />
        </p>
      </Card>

      <Card title={t("admin.system.services")}>
        <Row label="Dokumentsystem" value={status.version.replace(/\+(\w{7})\w*$/, " ($1)")} state={{ reachable: true, version: null, error: null }} />
        <Row
          label="PostgreSQL"
          value={[status.postgresVersion, ...status.extensions.map((e) => `${e.name} ${e.version}`)].join(" · ")}
          state={{ reachable: true, version: null, error: null }}
        />
        {(ml.data ?? []).map((endpoint) => (
          <Row
            key={endpoint.url}
            label={t("admin.system.ml")}
            value={[endpoint.url, endpoint.status.version].filter(Boolean).join(" · ")}
            state={endpoint.status}
          />
        ))}
        {status.office && (
          <Row
            label={t("admin.system.office")}
            value={[status.office.address, status.office.probe.version].filter(Boolean).join(" · ")}
            state={status.office.probe}
          />
        )}
        {status.scanner && (
          <Row
            label={t("admin.system.scanner")}
            value={[status.scanner.address, status.scanner.probe.version].filter(Boolean).join(" · ")}
            state={status.scanner.probe}
          />
        )}
      </Card>
    </>
  );
}

function Tile({ tone, label, value, link }: { tone: Tone; label: string; value: string; link: ReactNode }) {
  return (
    <div className="flex items-start gap-3 rounded-lg bg-surface-container-lowest p-4">
      <Icon name={toneIcon[tone]} className={toneClass[tone]} />
      <span className="flex min-w-0 flex-col gap-0.5">
        <span className="text-body-sm text-on-surface-variant">{label}</span>
        <span className="text-title-md">{value}</span>
        <span className="text-body-sm">{link}</span>
      </span>
    </div>
  );
}

function PlaceLink({ to, hash, label }: { to: "/admin/storage" | "/admin/jobs"; hash?: string; label: string }) {
  return (
    <Link to={to} hash={hash} className="text-primary underline">
      {label}
    </Link>
  );
}

function Card({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="flex flex-col rounded-lg bg-surface-container-lowest">
      <h2 className="m-0 px-4 pt-4 pb-2 text-title-md sm:px-6">{title}</h2>
      {children}
    </section>
  );
}

function Row({ label, value, state }: { label: string; value: string; state?: ProbeResult }) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-wrap items-baseline gap-x-4 gap-y-0.5 border-t border-outline-variant/60 px-4 py-3 sm:px-6">
      <span className="min-w-44 text-body-md">{label}</span>
      <span className="tabular min-w-0 flex-1 text-body-md break-words text-on-surface-variant">{value}</span>
      {state && (
        <span className={`text-label-lg ${state.reachable ? "text-primary" : "text-error"}`} title={state.error ?? undefined}>
          {state.reachable ? t("admin.system.reachable") : t("admin.system.unreachable")}
        </span>
      )}
    </div>
  );
}
