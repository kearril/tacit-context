import { clientDisplayName, copy } from "@/copy";
import type { TacitStatus } from "@/lib/format";

const t = copy.overview;

export interface HealthSummary {
  readonly tone: "ok" | "warn" | "error";
  readonly shortLabel: string;
  readonly title: string;
  readonly action?: "settings" | "logs" | "restart";
}

export interface HealthNotice extends HealthSummary {
  readonly id: string;
  readonly tone: "warn" | "error";
}

export function collectHealthNotices(status: TacitStatus, warningCount = 0): HealthNotice[] {
  const notices: HealthNotice[] = [];

  if (status.restartProblem) {
    notices.push({
      id: "restart-problem",
      tone: "error",
      shortLabel: t.statusPill.problemShort,
      title: t.restartProblem(status.restartProblem),
      action: "logs",
    });
  }
  if (status.restartNeeded) {
    notices.push({
      id: "restart-needed",
      tone: "warn",
      shortLabel: t.statusPill.restartShort,
      title: t.restartNeeded,
      action: "restart",
    });
  }

  const missingModels: string[] = [];
  if (!status.embedding) {
    missingModels.push("Embedding");
  }
  if (!status.decision) {
    missingModels.push("Decision");
  }
  if (missingModels.length > 0) {
    notices.push({
      id: "missing-models",
      tone: "warn",
      shortLabel: t.statusPill.modelShort,
      title: t.modelMissing(missingModels.join(" / ")),
      action: "settings",
    });
  }

  for (const repo of status.repos) {
    if (repo.state === "paused" || repo.state === "offline") {
      notices.push({
        id: `repo-${repo.repo}`,
        tone: "warn",
        shortLabel: t.statusPill.repoShort,
        title: t.repoIssue(t.side.repoNames[repo.repo] ?? repo.repo, repo.state),
        action: "logs",
      });
    }
  }

  const failedClients = status.clients.filter((c) => Boolean(c.capture?.lastError));
  if (failedClients.length > 0) {
    const names = failedClients.map((c) => clientDisplayName(c.name)).join(" / ");
    notices.push({
      id: "capture-failed",
      tone: "warn",
      shortLabel: t.statusPill.captureShort,
      title: t.captureIssue(names),
      action: "logs",
    });
  }

  if (warningCount > 0) {
    notices.push({
      id: "today-warnings",
      tone: "warn",
      shortLabel: t.statusPill.warningsShort(warningCount),
      title: t.statusPill.todayWarnings(warningCount),
      action: "logs",
    });
  }

  return notices;
}

export function resolveHealth(status: TacitStatus, warningCount = 0): HealthSummary {
  const notices = collectHealthNotices(status, warningCount);
  if (notices.length > 0) {
    return notices[0];
  }
  return {
    tone: "ok",
    shortLabel: t.statusPill.healthyShort,
    title: t.healthy,
  };
}
