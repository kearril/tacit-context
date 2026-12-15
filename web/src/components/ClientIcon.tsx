import antigravityColor from "@/assets/clients/antigravity-color.svg";
import antigravity from "@/assets/clients/antigravity.svg";
import claudeCodeColor from "@/assets/clients/claudecode-color.svg";
import claudeCode from "@/assets/clients/claudecode.svg";
import codexColor from "@/assets/clients/codex-color.svg";
import codex from "@/assets/clients/codex.svg";
import deepseekColor from "@/assets/clients/deepseek-color.svg";
import deepseek from "@/assets/clients/deepseek.svg";
import hermes from "@/assets/clients/hermesagent.svg";
import openCode from "@/assets/clients/opencode.svg";
import pi from "@/assets/clients/pi.svg";
import { Terminal } from "lucide-react";
import { memo } from "react";
import { cn } from "@/lib/utils";

const MONO_ICONS: Record<string, string | undefined> = {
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

const COLOR_ICONS: Record<string, string | undefined> = {
  claude: claudeCodeColor,
  codex: codexColor,
  agy: antigravityColor,
  antigravity: antigravityColor,
  dsh: deepseekColor,
};

/** Client mark supporting monochrome (default for dense lists) and full-color brand variants. */
export const ClientIcon = memo(function ClientIcon({
  client,
  colored = false,
  className,
}: {
  readonly client: string;
  readonly colored?: boolean;
  readonly className?: string;
}) {
  const key = client.toLowerCase();
  const colorSrc = colored ? COLOR_ICONS[key] : undefined;
  const src = colorSrc ?? MONO_ICONS[key];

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
      className={cn(
        "size-3.5 shrink-0",
        colorSrc ? undefined : colored ? "opacity-90 dark:invert" : "opacity-70 dark:opacity-80 dark:invert",
        className,
      )}
    />
  );
});
