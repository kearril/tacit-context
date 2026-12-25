import { clientDisplayName, copy } from "@/copy";
import type { TacitStatus } from "@/lib/format";

const t = copy.overview;

export interface HealthSummary {
  readonly tone: "ok" | "warn" | "error";
  readonly shortLabel: string;
  readonly title: string;
  readonly action?: "settings" | "logs" | "restart";
}

export function resolveHealth(status: TacitStatus, warningCount = 0): HealthSummary {
  if (status.restartProblem) {
    return {
      tone: "error",
      shortLabel: t.statusPill.problemShort,
      title: t.restartProblem(status.restartProblem),
      action: "logs",
    };
  }
  if (status.restartNeeded) {
    return {
      tone: "warn",
      shortLabel: t.statusPill.restartShort,
      title: t.restartNeeded,
      action: "restart",
    };
  }
  const missingModels: string[] = [];
  if (!status.embedding) {
    missingModels.push("Embedding");
  }
  if (!status.decision) {
    missingModels.push("Decision");
  }
  if (missingModels.length > 0) {
    return {
      tone: "warn",
      shortLabel: t.statusPill.modelShort,
      title: t.modelMissing(missingModels.join(" / ")),
      action: "settings",
    };
  }
  const brokenRepo = status.repos.find((r) => r.state === "paused" || r.state === "offline");
  if (brokenRepo) {
    return {
      tone: "warn",
      shortLabel: t.statusPill.repoShort,
      title: t.repoIssue(t.side.repoNames[brokenRepo.repo] ?? brokenRepo.repo, brokenRepo.state),
      action: "logs",
    };
  }
  const failedClients = status.clients.filter((c) => Boolean(c.capture?.lastError));
  if (failedClients.length > 0) {
    const names = failedClients.map((c) => clientDisplayName(c.name)).join(" / ");
    return {
      tone: "warn",
      shortLabel: t.statusPill.captureShort,
      title: t.captureIssue(names),
      action: "logs",
    };
  }
  if (warningCount > 0) {
    return {
      tone: "warn",
      shortLabel: t.statusPill.warningsShort(warningCount),
      title: t.statusPill.todayWarnings(warningCount),
      action: "logs",
    };
  }
  return {
    tone: "ok",
    shortLabel: t.statusPill.healthyShort,
    title: t.healthy,
  };
}
