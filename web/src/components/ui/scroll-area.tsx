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
  readonly orientation?: "vertical" | "horizontal" | "both";
  readonly dataSplitScroll?: boolean;
  readonly viewportTabIndex?: number;
  readonly viewportRole?: string;
  readonly viewportAriaLabel?: string;
}) {
  const showVertical = orientation === "vertical" || orientation === "both";
  const showHorizontal = orientation === "horizontal" || orientation === "both";

  return (
    <ScrollAreaPrimitive.Root className={cn("relative overflow-hidden", className)}>
      <ScrollAreaPrimitive.Viewport
        ref={viewportRef}
        tabIndex={viewportTabIndex}
        role={viewportRole}
        aria-label={viewportAriaLabel}
        {...(dataSplitScroll ? { "data-split-scroll": "" } : undefined)}
        className={cn(
          "hide-native-scrollbar h-full w-full overscroll-contain outline-none",
          orientation === "horizontal"
            ? "overflow-x-auto overflow-y-hidden"
            : orientation === "both"
              ? "overflow-auto"
              : "overflow-x-hidden overflow-y-auto",
          viewportClassName,
        )}
      >
        <ScrollAreaPrimitive.Content className={orientation === "horizontal" ? "min-w-full" : "min-h-full"}>
          {children}
        </ScrollAreaPrimitive.Content>
      </ScrollAreaPrimitive.Viewport>

      {showVertical && (
        <ScrollAreaPrimitive.Scrollbar
          orientation="vertical"
          className="pointer-events-none z-20 flex w-2.5 touch-none justify-center py-2.5 pr-1 opacity-0 transition-opacity duration-200 select-none data-hovering:pointer-events-auto data-hovering:opacity-100 data-scrolling:pointer-events-auto data-scrolling:opacity-100"
        >
          <ScrollAreaPrimitive.Thumb className="w-1.5 rounded-full bg-[var(--scrollbar-thumb)] transition-colors hover:bg-muted-foreground/60" />
        </ScrollAreaPrimitive.Scrollbar>
      )}

      {showHorizontal && (
        <ScrollAreaPrimitive.Scrollbar
          orientation="horizontal"
          className="pointer-events-none z-20 flex h-2.5 touch-none items-center px-2.5 pb-1 opacity-0 transition-opacity duration-200 select-none data-hovering:pointer-events-auto data-hovering:opacity-100 data-scrolling:pointer-events-auto data-scrolling:opacity-100"
        >
          <ScrollAreaPrimitive.Thumb className="h-1.5 rounded-full bg-[var(--scrollbar-thumb)] transition-colors hover:bg-muted-foreground/60" />
        </ScrollAreaPrimitive.Scrollbar>
      )}
    </ScrollAreaPrimitive.Root>
  );
}
