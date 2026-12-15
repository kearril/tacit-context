import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

/** Floating two-pane Jade Glass workbench: independently scrollable list on the left, reader on the right. */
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
    <div className="flex min-h-0 flex-1 gap-4 overflow-hidden px-5 pt-2 pb-4">
      <aside
        className={cn("jade-glass flex w-76 shrink-0 flex-col overflow-hidden rounded-[26px] xl:w-84", listClassName)}
      >
        {header && <div className="shrink-0 border-b border-border/55 px-4 py-3.5">{header}</div>}
        <div data-split-scroll="" className="jade-scroll min-h-0 flex-1 overflow-y-auto">
          {list}
        </div>
      </aside>
      <section className="jade-glass jade-scroll min-w-0 flex-1 overflow-y-auto rounded-[26px]">{detail}</section>
    </div>
  );
}
