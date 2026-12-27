import { useEffect, useRef, type ReactNode } from "react";
import { ScrollArea } from "@/components/ui/scroll-area";
import { cn } from "@/lib/utils";

/** Floating two-pane Jade Glass workbench: independently scrollable list on the left, reader on the right. */
export function SplitPane({
  header,
  list,
  detail,
  detailOverlay,
  listClassName,
  detailScrollKey,
}: {
  readonly header?: ReactNode;
  readonly list: ReactNode;
  readonly detail: ReactNode;
  readonly detailOverlay?: ReactNode;
  readonly listClassName?: string;
  readonly detailScrollKey?: string | null;
}) {
  const detailViewportRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (detailScrollKey !== undefined && detailViewportRef.current) {
      detailViewportRef.current.scrollTop = 0;
    }
  }, [detailScrollKey]);

  return (
    <div className="flex min-h-0 flex-1 gap-3.5 overflow-hidden px-5 pt-2 pb-4">
      <aside
        className={cn("panel-surface flex w-76 shrink-0 flex-col overflow-hidden rounded-2xl xl:w-84", listClassName)}
      >
        {header && <div className="shrink-0 border-b border-border/65 px-3.5 py-3">{header}</div>}
        <ScrollArea dataSplitScroll className="min-h-0 flex-1">
          {list}
        </ScrollArea>
      </aside>
      <section className="panel-surface relative flex min-w-0 flex-1 flex-col overflow-hidden rounded-2xl">
        <ScrollArea dataSplitScroll viewportRef={detailViewportRef} className="min-h-0 flex-1">
          {detail}
        </ScrollArea>
        {detailOverlay}
      </section>
    </div>
  );
}
