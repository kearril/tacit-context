import antigravityColor from "@/assets/clients/antigravity-color.svg";
import claudeCodeColor from "@/assets/clients/claudecode-color.svg";
import codexColor from "@/assets/clients/codex-color.svg";
import deepseekColor from "@/assets/clients/deepseek-color.svg";
import hermes from "@/assets/clients/hermesagent.svg";
import ompColor from "@/assets/clients/omp-color.svg";
import openCode from "@/assets/clients/opencode.svg";
import pi from "@/assets/clients/pi.svg";
import { Terminal } from "lucide-react";
import { memo } from "react";
import { cn } from "@/lib/utils";

interface ClientIconAsset {
  readonly src: string;
  readonly invertInDark?: boolean;
}

const CLIENT_ICONS: Record<string, ClientIconAsset | undefined> = {
  claude: { src: claudeCodeColor },
  codex: { src: codexColor },
  agy: { src: antigravityColor },
  antigravity: { src: antigravityColor },
  dsh: { src: deepseekColor },
  opencode: { src: openCode, invertInDark: true },
  pi: { src: pi, invertInDark: true },
  omp: { src: ompColor },
  hermes: { src: hermes, invertInDark: true },
};

/** Client brand icon (full-color where available, theme-inverted for monochrome-only marks). */
export const ClientIcon = memo(function ClientIcon({
  client,
  className,
}: {
  readonly client: string;
  readonly className?: string;
}) {
  const asset = CLIENT_ICONS[client.toLowerCase()];

  if (!asset) {
    return <Terminal aria-hidden="true" className={cn("size-3.5 shrink-0 text-muted-foreground", className)} />;
  }

  return (
    <img
      src={asset.src}
      alt=""
      width={14}
      height={14}
      decoding="async"
      aria-hidden="true"
      className={cn("size-3.5 shrink-0", asset.invertInDark && "opacity-90 dark:invert", className)}
    />
  );
});
