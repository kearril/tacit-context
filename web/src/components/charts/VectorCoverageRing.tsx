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
  const radius = 38;
  const circumference = 2 * Math.PI * radius;
  const clamped = Math.min(100, Math.max(0, percent ?? 0));
  const offset = circumference * (1 - clamped / 100);

  return (
    <div className="flex flex-row items-center gap-4 sm:flex-col sm:gap-2.5 sm:text-center">
      <div className="relative flex size-[92px] shrink-0 items-center justify-center">
        <svg viewBox="0 0 92 92" className="size-[92px] -rotate-90" aria-hidden="true">
          <circle
            cx="46"
            cy="46"
            r={radius}
            fill="none"
            stroke="var(--border)"
            strokeWidth={configured ? "5.2" : "3.5"}
            strokeLinecap={configured ? undefined : "round"}
            strokeDasharray={configured ? undefined : "3 5"}
            opacity={configured ? 0.65 : 1}
          />
          {configured && (
            <circle
              cx="46"
              cy="46"
              r={radius}
              fill="none"
              stroke="var(--chart-1)"
              strokeWidth="5.2"
              strokeLinecap="round"
              strokeDasharray={circumference}
              strokeDashoffset={offset}
              className="transition-[stroke-dashoffset] duration-500 ease-[var(--ease-ui)]"
            />
          )}
        </svg>
        <span className="absolute font-mono text-[18px] font-semibold tracking-[-0.02em] text-foreground tabular-nums">
          {configured ? `${clamped}%` : "—"}
        </span>
      </div>
      <div className="min-w-0">
        <span className="block text-[12px] font-medium text-muted-foreground">{d.vectorsLabel}</span>
        {configured ? (
          <span className="mt-0.5 block truncate font-mono text-[11.5px] font-medium text-foreground/85 tabular-nums">
            {d.vectorsChunks(embedded, total)}
          </span>
        ) : (
          <Link
            to={`${paths.settings}#models`}
            className="mt-0.5 inline-block text-[12px] font-medium text-muted-foreground no-underline transition-colors hover:text-primary"
          >
            {d.vectorsUnconfigured}
          </Link>
        )}
      </div>
    </div>
  );
}
