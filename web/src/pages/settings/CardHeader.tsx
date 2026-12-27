import type { ReactNode } from "react";

export function CardHeader({ title, action }: { readonly title: string; readonly action?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-center justify-between gap-3">
      <h2 className="text-[15.5px] font-semibold tracking-[-0.015em] text-foreground">{title}</h2>
      {action && <div className="shrink-0">{action}</div>}
    </div>
  );
}
