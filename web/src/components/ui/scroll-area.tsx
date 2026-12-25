import { ScrollArea as ScrollAreaPrimitive } from "@base-ui/react/scroll-area";
import type { ReactNode, Ref } from "react";
import { cn } from "@/lib/utils";

/** Custom overlay scroll area using Base UI (hides native browser scrollbars and arrow buttons). */
export function ScrollArea({
  children,
  className,
  viewportClassName,
  viewportRef,
  orientation = "vertical",
  dataSplitScroll,
  viewportTabIndex,
  viewportRole,
  viewportAriaLabel,
}: {
  readonly children: ReactNode;
  readonly className?: string;
  readonly viewportClassName?: string;
  readonly viewportRef?: Ref<HTMLDivElement>;
  readonly orientation?: "vertical" | "horizontal";
  readonly dataSplitScroll?: boolean;
  readonly viewportTabIndex?: number;
  readonly viewportRole?: string;
  readonly viewportAriaLabel?: string;
}) {
  const isHorizontal = orientation === "horizontal";

  return (
    <ScrollAreaPrimitive.Root className={cn("relative max-w-full min-w-0 overflow-hidden", className)}>
      <ScrollAreaPrimitive.Viewport
        ref={viewportRef}
        {...(viewportTabIndex !== undefined ? { tabIndex: viewportTabIndex } : undefined)}
        role={viewportRole}
        aria-label={viewportAriaLabel}
        {...(dataSplitScroll ? { "data-split-scroll": "" } : undefined)}
        // Override Base UI's default inline `overflow: scroll` to lock scrolling to the chosen axis.
        style={isHorizontal ? { overflowX: "auto", overflowY: "hidden" } : { overflowX: "hidden", overflowY: "auto" }}
        className={cn(
          "h-full w-full overscroll-contain focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring/70",
          viewportClassName,
        )}
      >
        <ScrollAreaPrimitive.Content
          // Override Base UI's default `min-width: fit-content` for vertical panes so wide children don't cause horizontal wobble.
          style={isHorizontal ? undefined : { minWidth: 0 }}
          className={isHorizontal ? "min-w-full" : "flex min-h-full w-full min-w-0 flex-col"}
        >
          {children}
        </ScrollAreaPrimitive.Content>
      </ScrollAreaPrimitive.Viewport>

      {isHorizontal ? (
        <ScrollAreaPrimitive.Scrollbar
          orientation="horizontal"
          className="pointer-events-none z-20 flex h-2.5 touch-none items-center px-2.5 pb-1 opacity-0 transition-opacity duration-200 select-none data-hovering:pointer-events-auto data-hovering:opacity-100 data-scrolling:pointer-events-auto data-scrolling:opacity-100"
        >
          <ScrollAreaPrimitive.Thumb className="h-1.5 rounded-full bg-[var(--scrollbar-thumb)] transition-colors hover:bg-muted-foreground/60" />
        </ScrollAreaPrimitive.Scrollbar>
      ) : (
        <ScrollAreaPrimitive.Scrollbar
          orientation="vertical"
          className="pointer-events-none z-20 flex w-2.5 touch-none justify-center py-2.5 pr-1 opacity-0 transition-opacity duration-200 select-none data-hovering:pointer-events-auto data-hovering:opacity-100 data-scrolling:pointer-events-auto data-scrolling:opacity-100"
        >
          <ScrollAreaPrimitive.Thumb className="w-1.5 rounded-full bg-[var(--scrollbar-thumb)] transition-colors hover:bg-muted-foreground/60" />
        </ScrollAreaPrimitive.Scrollbar>
      )}
    </ScrollAreaPrimitive.Root>
  );
}
