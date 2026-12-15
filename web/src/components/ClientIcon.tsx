import antigravity from "@/assets/clients/antigravity.svg";
import claudeCode from "@/assets/clients/claudecode.svg";
import codex from "@/assets/clients/codex.svg";
import deepseek from "@/assets/clients/deepseek.svg";
import hermes from "@/assets/clients/hermesagent.svg";
import openCode from "@/assets/clients/opencode.svg";
import pi from "@/assets/clients/pi.svg";
import { Terminal } from "lucide-react";
import { memo } from "react";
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
export const ClientIcon = memo(function ClientIcon({
  client,
  className,
}: {
  readonly client: string;
  readonly className?: string;
}) {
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
      decoding="async"
      aria-hidden="true"
      className={cn("size-3.5 shrink-0 opacity-70 dark:opacity-80 dark:invert", className)}
    />
  );
});
