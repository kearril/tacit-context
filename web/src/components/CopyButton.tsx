import { Check, Copy, X } from "lucide-react";
import { AnimatePresence } from "motion/react";
import * as m from "motion/react-m";
import { useEffect, useState } from "react";
import { Button } from "@/components/ui/button";
import { TooltipHint } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { copyText } from "@/lib/format";
import { JELLY_SPRING } from "@/lib/motion";
import { cn } from "@/lib/utils";

export function CopyButton({
  value,
  label,
  size = "sm",
  variant = "ghost",
  showText = false,
  className,
}: {
  readonly value: string;
  readonly label?: string;
  readonly size?: "xs" | "sm" | "default" | "icon" | "icon-xs" | "icon-sm";
  readonly variant?: "ghost" | "outline" | "secondary";
  readonly showText?: boolean;
  readonly className?: string;
}) {
  const [state, setState] = useState<"idle" | "copied" | "error">("idle");

  useEffect(() => {
    if (state === "idle") {
      return;
    }
    const timer = setTimeout(() => setState("idle"), state === "copied" ? 1500 : 2500);
    return () => clearTimeout(timer);
  }, [state]);

  const text =
    state === "copied" ? copy.common.copied : state === "error" ? copy.common.copyFailed : (label ?? copy.common.copy);

  const button = (
    <Button
      type="button"
      variant={variant}
      size={size}
      aria-label={text}
      className={cn("pressable", className)}
      onClick={() => {
        void copyText(value).then(
          () => setState("copied"),
          () => setState("error"),
        );
      }}
    >
      <span data-icon="inline-start" className="relative inline-flex size-3.5 items-center justify-center">
        <AnimatePresence mode="wait" initial={false}>
          <m.span
            key={state}
            initial={{ opacity: 0, scale: 0.55, rotate: state === "copied" ? -24 : 18 }}
            animate={{ opacity: 1, scale: 1, rotate: 0 }}
            exit={{ opacity: 0, scale: 0.55, rotate: state === "copied" ? 18 : -18 }}
            transition={JELLY_SPRING}
            className="inline-flex items-center justify-center"
          >
            {state === "copied" ? (
              <Check className="size-3.5 text-status-ok" aria-hidden="true" />
            ) : state === "error" ? (
              <X className="size-3.5 text-status-error" aria-hidden="true" />
            ) : (
              <Copy className="size-3.5" aria-hidden="true" />
            )}
          </m.span>
        </AnimatePresence>
      </span>
      {showText && (
        <span className={cn("transition-colors duration-150", state === "copied" && "text-status-ok")}>{text}</span>
      )}
    </Button>
  );

  if (showText) {
    return button;
  }

  return (
    <TooltipHint content={text} side="top">
      {button}
    </TooltipHint>
  );
}
