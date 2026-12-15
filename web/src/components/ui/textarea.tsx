import type * as React from "react";
import { cn } from "@/lib/utils";

function Textarea({ className, ...props }: React.ComponentProps<"textarea">) {
  return (
    <textarea
      data-slot="textarea"
      className={cn(
        "flex field-sizing-content min-h-18 w-full rounded-2xl border border-border/60 bg-surface/65 px-3.5 py-2.5 text-[13.5px] text-foreground transition-colors outline-none placeholder:text-muted-foreground/70 focus-visible:border-primary/45 focus-visible:bg-card focus-visible:ring-2 focus-visible:ring-ring/35 disabled:cursor-not-allowed disabled:bg-muted/45 disabled:opacity-60 aria-invalid:border-destructive/75 aria-invalid:ring-2 aria-invalid:ring-destructive/20 dark:aria-invalid:border-destructive/65 dark:aria-invalid:ring-destructive/30",
        className,
      )}
      {...props}
    />
  );
}

export { Textarea };
