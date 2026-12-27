import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { toast } from "sonner";
import { api, call } from "@/api/client";
import {
  queryKeys,
  useRawScanMutation,
  useReindexMutation,
  useServiceRestart,
  useStatus,
  useSyncMutation,
  useTodayWarnings,
} from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ActivityHeatmap } from "@/components/ActivityHeatmap";
import { ConnectedClientsCard } from "@/components/ConnectedClientsCard";
import { DeviceStatusCard } from "@/components/DeviceStatusCard";
import { ActivityTrendChart } from "@/components/charts/ActivityTrendChart";
import { MemoryBreakdownChart } from "@/components/charts/MemoryBreakdownChart";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Skeleton } from "@/components/ui/skeleton";
import { clientDisplayName, copy } from "@/copy";
import { usePrefersReducedMotion } from "@/lib/theme";

const t = copy.overview;
const EMPTY_SESSIONS: readonly [] = [];
const EMPTY_PAGES: readonly [] = [];

export function OverviewPage() {
  useDocumentTitle(t.title);
  const status = useStatus();
  const warnings = useTodayWarnings();
  const syncMutation = useSyncMutation();
  const scanMutation = useRawScanMutation();
  const reindexMutation = useReindexMutation();
  const { restarting, restart } = useServiceRestart();

  const pagesQuery = useQuery({
    queryKey: queryKeys.pages,
    queryFn: () => call(api.GET("/api/pages")),
    staleTime: 15_000,
  });

  const rawQuery = useQuery({
    queryKey: queryKeys.rawSessions,
    queryFn: () => call(api.GET("/api/raw")),
    staleTime: 15_000,
  });

  const ctx = status.data?.context;
  const shouldRevealMetrics = Boolean(ctx) || rawQuery.isSuccess || pagesQuery.isSuccess;
  const prefersReducedMotion = usePrefersReducedMotion();
  const [animateOnMount] = useState(() => !shouldRevealMetrics);
  const [metricsRevealed, setMetricsRevealed] = useState(() => shouldRevealMetrics);

  useEffect(() => {
    if (!shouldRevealMetrics || metricsRevealed) return;
    let raf2 = 0;
    const raf1 = requestAnimationFrame(() => {
      raf2 = requestAnimationFrame(() => setMetricsRevealed(true));
    });
    return () => {
      cancelAnimationFrame(raf1);
      cancelAnimationFrame(raf2);
    };
  }, [shouldRevealMetrics, metricsRevealed]);

  const showMetricValues = metricsRevealed || prefersReducedMotion;
  const warningCount = warnings.data?.count ?? 0;
  const sessions = rawQuery.data?.sessions ?? EMPTY_SESSIONS;
  const pages = pagesQuery.data?.pages ?? EMPTY_PAGES;

  function handleSync() {
    syncMutation.mutate("all", {
      onSuccess: () => toast.success(t.syncDone),
      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
    });
  }

  function handleScan() {
    scanMutation.mutate(undefined, {
      onSuccess: (res) => {
        const failed = res.clients.filter((c) => Boolean(c.error));
        if (failed.length > 0) {
          const details = failed.map((c) => `${clientDisplayName(c.client)}（${c.error}）`).join("；");
          toast.error(copy.raw.scanFailed(details));
          return;
        }
        toast.success(copy.raw.scanDone(res.added, res.updated));
      },
      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
    });
  }

  function handleReindex() {
    reindexMutation.mutate(undefined, {
      onSuccess: (result) => toast.success(copy.about.reindexDone(result.pages, result.transcripts)),
      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
    });
  }

  async function handleRestart() {
    if (!status.data || restarting) return;
    const result = await restart(status.data.generation);
    if (result.aborted) return;
    if (result.ok) {
      toast.success(result.message);
    } else {
      toast.error(result.message);
    }
  }

  return (
    <ScrollArea className="min-h-0 flex-1">
      <div className="mx-auto flex w-full max-w-[1180px] flex-col gap-3.5 px-3 pt-1.5 pb-6 md:px-5 md:pt-2 md:pb-8">
        {/* Row 1: Left = Half-year Activity Heatmap, Right = Device Identity + Runtime Status + Quick Actions + Notifications */}
        <div className="grid grid-cols-1 items-stretch gap-3.5 lg:grid-cols-[max-content_minmax(0,1fr)]">
          {rawQuery.isPending && pagesQuery.isPending ? (
            <Skeleton className="h-[224px] w-full rounded-2xl lg:w-[474px]" />
          ) : (
            <ActivityHeatmap sessions={sessions} pages={pages} />
          )}

          <DeviceStatusCard
            status={status.data}
            isPending={status.isPending}
            isError={status.isError}
            errorMessage={status.error?.message}
            warningCount={warningCount}
            syncing={syncMutation.isPending}
            scanning={scanMutation.isPending}
            reindexing={reindexMutation.isPending}
            restarting={restarting}
            onSync={handleSync}
            onScan={handleScan}
            onReindex={handleReindex}
            onRestart={() => void handleRestart()}
          />
        </div>

        {/* Row 2: Connected AI Clients */}
        <ConnectedClientsCard
          clients={status.data?.clients ?? []}
          sessions={sessions}
          scanMinutes={status.data?.scanMinutes ?? 0}
          isPending={status.isPending}
        />

        {/* Row 3: Memory Growth Cumulative Curve + Session Breakdown */}
        <div className="grid grid-cols-1 items-stretch gap-3.5 lg:grid-cols-12">
          <div className="min-w-0 lg:col-span-7">
            {rawQuery.isPending && pagesQuery.isPending ? (
              <Skeleton className="h-[322px] w-full rounded-2xl" />
            ) : (
              <ActivityTrendChart
                sessions={sessions}
                pages={pages}
                context={ctx}
                showValues={showMetricValues}
                animateOnMount={animateOnMount}
              />
            )}
          </div>

          <div className="min-w-0 lg:col-span-5">
            {rawQuery.isPending ? (
              <Skeleton className="h-[322px] w-full rounded-2xl" />
            ) : (
              <MemoryBreakdownChart sessions={sessions} showValues={showMetricValues} animateOnMount={animateOnMount} />
            )}
          </div>
        </div>
      </div>
    </ScrollArea>
  );
}
