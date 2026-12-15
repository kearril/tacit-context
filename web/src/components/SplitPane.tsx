import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

/** Two-pane desktop workbench: fixed-width independently scrollable list on the left, clean reader on the right. */
export function SplitPane({
  header,
  list,
  detail,
  listClassName,
}: {
  readonly header?: ReactNode;
  readonly list: ReactNode;
  readonly detail: ReactNode;
  readonly listClassName?: string;
}) {
  return (
    <div className="flex min-h-0 flex-1 overflow-hidden">
      <section
        className={cn("flex w-76 shrink-0 flex-col border-r border-border bg-surface/40 xl:w-84", listClassName)}
      >
        {header && <div className="shrink-0 border-b border-border px-3.5 py-3">{header}</div>}
        <div data-split-scroll="" className="min-h-0 flex-1 overflow-y-auto">
          {list}
        </div>
      </section>
      <section className="min-w-0 flex-1 overflow-y-auto bg-background">{detail}</section>
    </div>
  );
}
