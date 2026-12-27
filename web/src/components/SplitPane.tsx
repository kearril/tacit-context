import { ArrowLeft } from "lucide-react";
import { useEffect, useRef, type ReactNode } from "react";
import { ScrollArea } from "@/components/ui/scroll-area";
import { copy } from "@/copy";
import { cn } from "@/lib/utils";

/** Floating two-pane Jade Glass workbench: single-pane switch on narrow screens, side-by-side on md+. */
export function SplitPane({
  header,
  list,
  detail,
  detailOverlay,
  listClassName,
  detailScrollKey,
  mobileView,
  onMobileBack,
}: {
  readonly header?: ReactNode;
  readonly list: ReactNode;
  readonly detail: ReactNode;
  readonly detailOverlay?: ReactNode;
  readonly listClassName?: string;
  readonly detailScrollKey?: string | null;
  readonly mobileView: "list" | "detail";
  readonly onMobileBack: () => void;
}) {
  const detailViewportRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (detailScrollKey !== undefined && detailViewportRef.current) {
      detailViewportRef.current.scrollTop = 0;
    }
  }, [detailScrollKey]);

  const showListOnMobile = mobileView === "list";

  return (
    <div className="flex min-h-0 flex-1 gap-3.5 overflow-hidden px-3 pt-1.5 pb-2 md:px-5 md:pt-2 md:pb-4">
      <aside
        className={cn(
          "panel-surface w-full min-w-0 shrink-0 flex-col overflow-hidden rounded-2xl md:w-76 xl:w-84",
          showListOnMobile ? "flex" : "hidden md:flex",
          listClassName,
        )}
      >
        {header && <div className="shrink-0 border-b border-border/65 px-3.5 py-3">{header}</div>}
        <ScrollArea dataSplitScroll className="min-h-0 flex-1">
          {list}
        </ScrollArea>
      </aside>
      <section
        className={cn(
          "panel-surface relative min-w-0 flex-1 flex-col overflow-hidden rounded-2xl",
          showListOnMobile ? "hidden md:flex" : "flex",
        )}
      >
        <div className="flex shrink-0 items-center border-b border-border/60 px-2.5 py-1.5 md:hidden">
          <button
            type="button"
            onClick={onMobileBack}
            className="pressable inline-flex h-9 items-center gap-1.5 rounded-full px-2.5 text-[13px] font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground focus-visible:outline-2 focus-visible:outline-ring"
          >
            <ArrowLeft className="size-4 shrink-0" aria-hidden="true" />
            <span>{copy.common.backToList}</span>
          </button>
        </div>
        <ScrollArea dataSplitScroll viewportRef={detailViewportRef} className="min-h-0 flex-1">
          {detail}
        </ScrollArea>
        {detailOverlay}
      </section>
    </div>
  );
}
