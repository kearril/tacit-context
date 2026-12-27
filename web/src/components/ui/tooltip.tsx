"use client";

import { Tooltip as TooltipPrimitive } from "@base-ui/react/tooltip";
import type { ReactElement, ReactNode } from "react";
import { cn } from "@/lib/utils";

function TooltipProvider({ delay = 220, ...props }: TooltipPrimitive.Provider.Props) {
  return <TooltipPrimitive.Provider data-slot="tooltip-provider" delay={delay} {...props} />;
}

function Tooltip({ ...props }: TooltipPrimitive.Root.Props) {
  return <TooltipPrimitive.Root data-slot="tooltip" {...props} />;
}

function TooltipTrigger({ ...props }: TooltipPrimitive.Trigger.Props) {
  return <TooltipPrimitive.Trigger data-slot="tooltip-trigger" {...props} />;
}

function TooltipContent({
  className,
  variant = "pill",
  anchor,
  side = "top",
  sideOffset = 8,
  align = "center",
  alignOffset = 0,
  children,
  ...props
}: TooltipPrimitive.Popup.Props &
  Pick<TooltipPrimitive.Positioner.Props, "anchor" | "align" | "alignOffset" | "side" | "sideOffset"> & {
    readonly variant?: "pill" | "card";
  }) {
  return (
    <TooltipPrimitive.Portal>
      <TooltipPrimitive.Positioner
        anchor={anchor}
        align={align}
        alignOffset={alignOffset}
        side={side}
        sideOffset={sideOffset}
        className="pointer-events-none isolate z-[70]"
      >
        <TooltipPrimitive.Popup
          data-slot="tooltip-content"
          className={cn(
            "jade-glass-strong z-[70] origin-(--transform-origin) text-[12px] leading-snug text-foreground",
            variant === "card"
              ? "flex w-fit max-w-[300px] flex-col items-start gap-1 rounded-2xl px-3.5 py-2.5 text-left font-normal break-words"
              : "inline-flex w-fit max-w-xs items-center gap-1.5 rounded-full px-3 py-1.5 font-medium",
            className,
          )}
          {...props}
        >
          {children}
        </TooltipPrimitive.Popup>
      </TooltipPrimitive.Positioner>
    </TooltipPrimitive.Portal>
  );
}

function TooltipHint({
  content,
  disabled = false,
  variant = "pill",
  side = "top",
  sideOffset = 8,
  children,
}: {
  readonly content: ReactNode;
  readonly disabled?: boolean;
  readonly variant?: "pill" | "card";
  readonly side?: "top" | "bottom" | "left" | "right";
  readonly sideOffset?: number;
  readonly children: ReactElement;
}) {
  if (content === null || content === undefined || content === "") {
    return children;
  }
  return (
    <Tooltip disabled={disabled}>
      <TooltipTrigger render={children} />
      <TooltipContent variant={variant} side={side} sideOffset={sideOffset}>
        {content}
      </TooltipContent>
    </Tooltip>
  );
}

export { Tooltip, TooltipTrigger, TooltipContent, TooltipProvider, TooltipHint };
