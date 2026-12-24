import type * as React from "react";
import { ScrollArea } from "@/components/ui/scroll-area";
import { cn } from "@/lib/utils";

function Textarea({
  className,
  containerClassName,
  viewportClassName,
  ...props
}: React.ComponentProps<"textarea"> & {
  readonly containerClassName?: string;
  readonly viewportClassName?: string;
}) {
  return (
    <ScrollArea
      className={cn(
        "w-full rounded-2xl border border-border/60 bg-surface/65 transition-colors has-[textarea:disabled]:cursor-not-allowed has-[textarea:disabled]:bg-muted/45 has-[textarea:disabled]:opacity-60 has-[textarea:focus-visible]:border-primary/45 has-[textarea:focus-visible]:bg-card has-[textarea:focus-visible]:ring-2 has-[textarea:focus-visible]:ring-ring/35 has-[textarea[aria-invalid=true]]:border-destructive/75 has-[textarea[aria-invalid=true]]:ring-2 has-[textarea[aria-invalid=true]]:ring-destructive/20 dark:has-[textarea[aria-invalid=true]]:border-destructive/65 dark:has-[textarea[aria-invalid=true]]:ring-destructive/30",
        containerClassName,
      )}
      viewportClassName={cn("h-auto max-h-44", viewportClassName)}
    >
      <textarea
        data-slot="textarea"
        className={cn(
          "block field-sizing-content h-auto min-h-18 w-full resize-none [scrollbar-width:thin] [scrollbar-color:var(--scrollbar-thumb)_transparent] overflow-hidden border-0 bg-transparent px-3.5 py-2.5 text-[13.5px] text-foreground outline-none placeholder:text-muted-foreground/70 disabled:cursor-not-allowed",
          className,
        )}
        {...props}
      />
    </ScrollArea>
  );
}

export { Textarea };
