import { Info } from "lucide-react";
import type { ReactNode } from "react";
import { TooltipHint } from "@/components/ui/tooltip";

export function InfoHint({
  text,
  side = "top",
}: {
  readonly text: string;
  readonly side?: "top" | "bottom" | "right";
}) {
  return (
    <TooltipHint content={text} side={side} variant="card">
      <button
        type="button"
        aria-label={text}
        className="inline-flex shrink-0 items-center justify-center rounded-full text-muted-foreground/70 transition-colors hover:text-foreground focus-visible:text-foreground focus-visible:outline-2 focus-visible:outline-ring"
      >
        <Info className="size-3.5" aria-hidden="true" />
      </button>
    </TooltipHint>
  );
}

export function CardHeader({
  title,
  description,
  badge,
  action,
}: {
  readonly title: string;
  readonly description?: string;
  readonly badge?: ReactNode;
  readonly action?: ReactNode;
}) {
  return (
    <header className="flex flex-wrap items-center justify-between gap-3 border-b border-border/55 pb-4">
      <div className="flex min-w-0 flex-1 items-center gap-2">
        <h2 className="text-[17px] font-semibold tracking-[-0.018em] text-foreground">{title}</h2>
        {badge}
        {description && <InfoHint text={description} side="bottom" />}
      </div>
      {action && <div className="shrink-0">{action}</div>}
    </header>
  );
}
