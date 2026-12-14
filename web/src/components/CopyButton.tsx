import { Check, Copy, X } from "lucide-react";
import { useEffect, useState } from "react";
import { Button } from "@/components/ui/button";
import { TooltipHint } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { copyText } from "@/lib/format";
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
      {state === "copied" ? (
        <Check data-icon="inline-start" className="text-status-ok" />
      ) : state === "error" ? (
        <X data-icon="inline-start" className="text-status-error" />
      ) : (
        <Copy data-icon="inline-start" />
      )}
      {showText && <span>{text}</span>}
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
