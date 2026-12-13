import antigravity from "@lobehub/icons-static-svg/icons/antigravity.svg";
import claudeCode from "@lobehub/icons-static-svg/icons/claudecode.svg";
import codex from "@lobehub/icons-static-svg/icons/codex.svg";
import deepseek from "@lobehub/icons-static-svg/icons/deepseek.svg";
import hermes from "@lobehub/icons-static-svg/icons/hermesagent.svg";
import openCode from "@lobehub/icons-static-svg/icons/opencode.svg";
import pi from "@lobehub/icons-static-svg/icons/pi.svg";
import { Terminal } from "lucide-react";
import { cn } from "@/lib/utils";

const ICONS: Record<string, string | undefined> = {
  claude: claudeCode,
  codex,
  opencode: openCode,
  pi,
  omp: pi,
  agy: antigravity,
  antigravity,
  dsh: deepseek,
  hermes,
};

/** Monochrome client mark that adapts cleanly to light and dark surfaces. */
export function ClientIcon({ client, className }: { readonly client: string; readonly className?: string }) {
  const src = ICONS[client.toLowerCase()];
  if (!src) {
    return <Terminal aria-hidden="true" className={cn("size-3.5 shrink-0 text-muted-foreground", className)} />;
  }
  return (
    <img
      src={src}
      alt=""
      width={14}
      height={14}
      aria-hidden="true"
      className={cn("size-3.5 shrink-0 opacity-70 dark:opacity-80 dark:invert", className)}
    />
  );
}
