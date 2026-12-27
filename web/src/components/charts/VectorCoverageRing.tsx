import { Link } from "react-router";
import { copy } from "@/copy";
import { paths } from "@/lib/routes";

const d = copy.overview.dashboard;

export function VectorCoverageRing({
  configured,
  percent,
  embedded,
  total,
}: {
  readonly configured: boolean;
  readonly percent: number | null;
  readonly embedded: number;
  readonly total: number;
}) {
  const radius = 26;
  const circumference = 2 * Math.PI * radius;
  const clamped = Math.min(100, Math.max(0, percent ?? 0));
  const offset = circumference * (1 - clamped / 100);

  return (
    <div className="flex flex-row items-center gap-3 sm:w-[116px] sm:flex-col sm:gap-1.5 sm:text-center">
      <div className="relative flex size-[66px] shrink-0 items-center justify-center">
        <svg viewBox="0 0 64 64" className="size-[66px] -rotate-90" aria-hidden="true">
          <circle
            cx="32"
            cy="32"
            r={radius}
            fill="none"
            stroke="var(--border)"
            strokeWidth="4.2"
            strokeDasharray={configured ? undefined : "3.2 4"}
            opacity={configured ? 0.65 : 0.9}
          />
          {configured && (
            <circle
              cx="32"
              cy="32"
              r={radius}
              fill="none"
              stroke="var(--chart-1)"
              strokeWidth="4.2"
              strokeLinecap="round"
              strokeDasharray={circumference}
              strokeDashoffset={offset}
              className="transition-[stroke-dashoffset] duration-500 ease-[var(--ease-ui)]"
            />
          )}
        </svg>
        <span className="absolute font-mono text-[13px] font-semibold tracking-[-0.02em] text-foreground tabular-nums">
          {configured ? `${clamped}%` : "—"}
        </span>
      </div>
      <div className="min-w-0">
        <span className="block text-[11px] font-medium text-muted-foreground">{d.vectorsLabel}</span>
        {configured ? (
          <span className="mt-0.5 block truncate font-mono text-[11px] font-medium text-foreground/85 tabular-nums">
            {d.vectorsChunks(embedded, total)}
          </span>
        ) : (
          <Link
            to={paths.settings}
            className="mt-0.5 inline-block text-[11.5px] font-medium text-muted-foreground no-underline transition-colors hover:text-primary"
          >
            {d.vectorsUnconfigured}
          </Link>
        )}
      </div>
    </div>
  );
}
