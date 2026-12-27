import type * as React from "react";
import { ScrollArea } from "@/components/ui/scroll-area";
import { cn } from "@/lib/utils";

function Textarea({
  className,
  viewportClassName,
  ...props
}: React.ComponentProps<"textarea"> & {
  readonly viewportClassName?: string;
}) {
  return (
    <ScrollArea
      className="w-full rounded-lg border border-border bg-surface shadow-[inset_0_1px_2px_oklch(0.2_0.01_240/0.03)] transition-[background-color,border-color,box-shadow] duration-150 ease-[var(--ease-ui)] hover:border-foreground/22 has-[textarea:disabled]:cursor-not-allowed has-[textarea:disabled]:bg-muted/50 has-[textarea:disabled]:opacity-60 has-[textarea:focus-visible]:border-primary/60 has-[textarea:focus-visible]:bg-card has-[textarea:focus-visible]:ring-2 has-[textarea:focus-visible]:ring-ring/25 has-[textarea[aria-invalid=true]]:border-destructive/75 has-[textarea[aria-invalid=true]]:ring-2 has-[textarea[aria-invalid=true]]:ring-destructive/20 dark:has-[textarea[aria-invalid=true]]:border-destructive/65 dark:has-[textarea[aria-invalid=true]]:ring-destructive/30"
      viewportClassName={cn("h-auto max-h-44", viewportClassName)}
      viewportTabIndex={-1}
    >
      <textarea
        data-slot="textarea"
        className={cn(
          "block field-sizing-content h-auto min-h-18 w-full resize-none overflow-hidden border-0 bg-transparent px-3 py-2 text-[13.5px] text-foreground outline-none placeholder:text-muted-foreground/70 disabled:cursor-not-allowed",
          className,
        )}
        {...props}
      />
    </ScrollArea>
  );
}

export { Textarea };
