import { cn } from "@/lib/utils";

export type StatusTone = "ok" | "warn" | "error" | "info" | "muted";

const TONE_CLASS: Record<StatusTone, string> = {
  ok: "text-status-ok",
  warn: "text-status-warn",
  error: "text-status-error",
  info: "text-primary",
  muted: "text-muted-foreground/60",
};

/**
 * Dual-layer jade bead indicator for service health, sync state, and client connection status.
 * Uses a soft translucent halo ring around a subtly highlighted core bead instead of flat primary dots.
 */
export function StatusDot({
  tone,
  size = "sm",
  pulse = false,
  className,
}: {
  readonly tone: StatusTone;
  readonly size?: "sm" | "md";
  readonly pulse?: boolean;
  readonly className?: string;
}) {
  const isMd = size === "md";
  return (
    <span
      aria-hidden="true"
      className={cn(
        "relative inline-flex shrink-0 items-center justify-center rounded-full",
        isMd ? "size-3.5" : "size-2.5",
        TONE_CLASS[tone],
        pulse && "status-pulse",
        className,
      )}
    >
      <span className="absolute inset-0 rounded-full bg-current/16 ring-1 ring-current/25" />
      <span
        className={cn(
          "relative rounded-full bg-current shadow-[inset_0_0.5px_0.5px_oklch(1_0_0/0.45)]",
          isMd ? "size-1.5" : "size-[5px]",
        )}
      />
    </span>
  );
}

/**
 * Geometric workstream status glyph (Linear-inspired) so active, paused, and done states
 * remain distinct by shape as well as muted mineral color.
 */
export function WorkstreamStatusIcon({ status, className }: { readonly status: string; readonly className?: string }) {
  if (status === "active") {
    return (
      <svg
        viewBox="0 0 16 16"
        fill="none"
        aria-hidden="true"
        className={cn("size-3.5 shrink-0 text-status-ok", className)}
      >
        <circle cx="8" cy="8" r="6" stroke="currentColor" strokeWidth="1.4" strokeOpacity="0.28" />
        <path d="M8 2a6 6 0 0 1 5.196 9" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
        <circle cx="8" cy="8" r="2.2" fill="currentColor" />
      </svg>
    );
  }

  if (status === "paused") {
    return (
      <svg
        viewBox="0 0 16 16"
        fill="none"
        aria-hidden="true"
        className={cn("size-3.5 shrink-0 text-status-warn", className)}
      >
        <circle
          cx="8"
          cy="8"
          r="6"
          stroke="currentColor"
          strokeWidth="1.35"
          strokeDasharray="2.4 2.1"
          strokeOpacity="0.78"
        />
        <path d="M6.4 5.7v4.6M9.6 5.7v4.6" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
      </svg>
    );
  }

  if (status === "done") {
    return (
      <svg
        viewBox="0 0 16 16"
        fill="none"
        aria-hidden="true"
        className={cn("size-3.5 shrink-0 text-muted-foreground/85", className)}
      >
        <circle
          cx="8"
          cy="8"
          r="6"
          fill="currentColor"
          fillOpacity="0.1"
          stroke="currentColor"
          strokeWidth="1.35"
          strokeOpacity="0.6"
        />
        <path
          d="M5.4 8.2 7.15 9.95 10.75 6.2"
          stroke="currentColor"
          strokeWidth="1.45"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </svg>
    );
  }

  return (
    <svg
      viewBox="0 0 16 16"
      fill="none"
      aria-hidden="true"
      className={cn("size-3.5 shrink-0 text-muted-foreground/60", className)}
    >
      <circle cx="8" cy="8" r="5.5" stroke="currentColor" strokeWidth="1.35" strokeOpacity="0.65" />
    </svg>
  );
}
