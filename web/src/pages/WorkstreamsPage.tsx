import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, FileText, Layers, Search } from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { Link, useParams } from "react-router";
import { api, call } from "@/api/client";
import { queryKeys } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { CopyButton } from "@/components/CopyButton";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectGroup, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { copy } from "@/copy";
import { stripFrontMatter } from "@/lib/format";
import { pagePath, workstreamPath } from "@/lib/routes";
import { useTransientMessage } from "@/lib/use-transient-message";
import { cn } from "@/lib/utils";

const t = copy.workstreams;

type StatusFilter = "all" | "active" | "paused" | "archived";
const WORKSTREAM_STATUSES = ["active", "paused", "archived"] as const;

function statusDotClass(status: string): string {
  switch (status) {
    case "active":
      return "bg-status-ok";
    case "paused":
      return "bg-status-warn";
    default:
      return "bg-muted-foreground/45";
  }
}

export function WorkstreamsPage() {
  const { name } = useParams();
  const qc = useQueryClient();
  const [filterText, setFilterText] = useState("");
  const [statusFilter, setStatusFilter] = useState<StatusFilter>("all");
  const statusNotice = useTransientMessage();
  const clearStatusNotice = statusNotice.clear;

  useDocumentTitle(name ? `${name} · ${t.title}` : t.title);

  const listQuery = useQuery({
    queryKey: queryKeys.workstreams,
    queryFn: () => call(api.GET("/api/workstreams")),
    staleTime: 15_000,
  });

  const filtered = useMemo(() => {
    const items = listQuery.data?.workstreams ?? [];
    const needle = filterText.trim().toLowerCase();
    return items.filter((item) => {
      if (statusFilter !== "all" && item.status !== statusFilter) {
        return false;
      }
      if (!needle) {
        return true;
      }
      return item.name.toLowerCase().includes(needle) || (item.summary ?? "").toLowerCase().includes(needle);
    });
  }, [listQuery.data, filterText, statusFilter]);

  const activeName = name ?? filtered[0]?.name ?? null;
  const activeNameRef = useRef(activeName);
  useEffect(() => {
    activeNameRef.current = activeName;
  }, [activeName]);

  const detailQuery = useQuery({
    queryKey: queryKeys.workstream(activeName ?? ""),
    queryFn: () => {
      if (!activeName) {
        return Promise.reject(new Error("Missing workstream name"));
      }
      return call(api.GET("/api/workstreams/{name}", { params: { path: { name: activeName } } }));
    },
    enabled: activeName !== null,
    staleTime: 15_000,
  });

  const setStatusMutation = useMutation({
    mutationFn: ({ targetName, nextStatus }: { readonly targetName: string; readonly nextStatus: string }) =>
      call(
        api.PUT("/api/workstreams/{name}", {
          params: { path: { name: targetName } },
          body: { status: nextStatus },
        }),
      ),
    onSuccess: (_res, { targetName, nextStatus }) => {
      if (activeNameRef.current === targetName) {
        statusNotice.show(t.statusUpdated(t.statuses[nextStatus] ?? nextStatus), 2000);
      }
      void qc.invalidateQueries({ queryKey: queryKeys.workstreams });
      void qc.invalidateQueries({ queryKey: queryKeys.workstream(targetName) });
      void qc.invalidateQueries({ queryKey: queryKeys.status });
    },
  });

  const resetMutation = setStatusMutation.reset;
  useEffect(() => {
    resetMutation();
    clearStatusNotice();
  }, [activeName, resetMutation, clearStatusNotice]);

  const parsed = useMemo(() => (detailQuery.data ? stripFrontMatter(detailQuery.data.text) : null), [detailQuery.data]);
  const currentStatus =
    parsed?.frontMatter.status ?? listQuery.data?.workstreams.find((w) => w.name === activeName)?.status ?? "active";

  const header = (
    <div className="flex flex-col gap-2.5">
      <div className="flex items-center justify-between">
        <span className="text-sm font-semibold">{t.title}</span>
        {listQuery.data && (
          <span className="font-mono text-xs text-muted-foreground tabular-nums">
            {filtered.length}/{listQuery.data.workstreams.length}
          </span>
        )}
      </div>
      <div className="relative">
        <Search className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
        <Input
          type="search"
          aria-label={t.filterPlaceholder}
          placeholder={t.filterPlaceholder}
          value={filterText}
          onChange={(e) => setFilterText(e.target.value)}
          className="h-8 pl-8 text-[13px]"
        />
      </div>
      <ToggleGroup
        aria-label={t.statusFilterLabel}
        value={[statusFilter]}
        onValueChange={(vals) => {
          const next = vals[0] as StatusFilter | undefined;
          if (next) {
            setStatusFilter(next);
          }
        }}
        size="sm"
        variant="outline"
        className="w-full"
      >
        <ToggleGroupItem value="all" className="flex-1 text-xs">
          {copy.common.all}
        </ToggleGroupItem>
        <ToggleGroupItem value="active" className="flex-1 text-xs">
          {t.statuses.active}
        </ToggleGroupItem>
        <ToggleGroupItem value="paused" className="flex-1 text-xs">
          {t.statuses.paused}
        </ToggleGroupItem>
        <ToggleGroupItem value="archived" className="flex-1 text-xs">
          {t.statuses.archived}
        </ToggleGroupItem>
      </ToggleGroup>
    </div>
  );

  const list = listQuery.isPending ? (
    <div className="flex flex-col gap-2 p-3">
      <Skeleton className="h-14 w-full" />
      <Skeleton className="h-14 w-full" />
      <Skeleton className="h-14 w-full" />
    </div>
  ) : listQuery.isError ? (
    <div className="p-3">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle>{copy.common.loadFailed(listQuery.error.message)}</AlertTitle>
      </Alert>
    </div>
  ) : filtered.length === 0 ? (
    <div className="p-6 text-center text-xs text-muted-foreground">
      {listQuery.data.workstreams.length === 0 ? t.empty : t.emptyFiltered}
    </div>
  ) : (
    <ul className="flex flex-col gap-0.5 p-2">
      {filtered.map((ws) => {
        const selected = ws.name === activeName;
        return (
          <li key={ws.name}>
            <Link
              to={workstreamPath(ws.name)}
              aria-current={selected ? "page" : undefined}
              className={cn(
                "flex w-full flex-col gap-1 rounded-md px-2.5 py-2.5 text-left no-underline transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                selected ? "bg-accent text-accent-foreground" : "text-foreground hover:bg-muted",
              )}
            >
              <div className="flex items-center gap-2">
                <span className={cn("size-2 shrink-0 rounded-full", statusDotClass(ws.status))} />
                <span className="truncate font-mono text-[13px] font-medium">{ws.name}</span>
              </div>
              {ws.summary && <p className="line-clamp-2 pl-4 text-xs text-muted-foreground">{ws.summary}</p>}
            </Link>
          </li>
        );
      })}
    </ul>
  );

  const detail = !activeName ? (
    <div className="flex h-full items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Layers />
          </EmptyMedia>
          <EmptyTitle>{t.title}</EmptyTitle>
          <EmptyDescription>{t.pickPrompt}</EmptyDescription>
        </EmptyHeader>
      </Empty>
    </div>
  ) : detailQuery.isPending ? (
    <div className="mx-auto flex max-w-3xl flex-col gap-3 px-8 py-7">
      <Skeleton className="h-8 w-56" />
      <Skeleton className="h-4 w-full" />
      <Skeleton className="h-4 w-5/6" />
    </div>
  ) : detailQuery.isError ? (
    <div className="mx-auto max-w-3xl px-8 py-7">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle>{copy.common.loadFailed(detailQuery.error.message)}</AlertTitle>
      </Alert>
    </div>
  ) : (
    <div className="mx-auto flex max-w-3xl flex-col gap-6 px-8 py-7">
      <header className="flex flex-col gap-3 border-b border-border pb-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex min-w-0 items-center gap-2.5">
            <span className={cn("size-2.5 shrink-0 rounded-full", statusDotClass(currentStatus))} />
            <h1 className="truncate font-mono text-lg font-semibold tracking-[-0.02em]">{detailQuery.data.name}</h1>
          </div>
          <div className="flex items-center gap-2">
            {statusNotice.message && (
              <span role="status" aria-live="polite" className="text-xs text-status-ok">
                {statusNotice.message}
              </span>
            )}
            {setStatusMutation.isError && (
              <span role="alert" className="text-xs text-status-error">
                {setStatusMutation.error.message}
              </span>
            )}
            <Select
              value={currentStatus}
              disabled={setStatusMutation.isPending}
              onValueChange={(val) => {
                if (val && val !== currentStatus && activeName) {
                  setStatusMutation.mutate({ targetName: activeName, nextStatus: val });
                }
              }}
            >
              <SelectTrigger size="sm" aria-label={t.statusLabel} className="w-30">
                <SelectValue>{t.statuses[currentStatus] ?? currentStatus}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                <SelectGroup>
                  {WORKSTREAM_STATUSES.map((st) => (
                    <SelectItem key={st} value={st}>
                      {t.statuses[st] ?? st}
                    </SelectItem>
                  ))}
                </SelectGroup>
              </SelectContent>
            </Select>
            <CopyButton value={detailQuery.data.text} variant="outline" size="icon-sm" />
          </div>
        </div>

        {parsed?.frontMatter.summary && <p className="text-sm text-muted-foreground">{parsed.frontMatter.summary}</p>}

        {detailQuery.data.referencedPages.length > 0 && (
          <div className="flex flex-wrap items-center gap-1.5 pt-1">
            <span className="mr-1 text-xs text-muted-foreground">{t.referencedPages}:</span>
            {detailQuery.data.referencedPages.map((ref) => (
              <Link key={ref.slug} to={pagePath(ref.slug)}>
                <Badge variant="secondary" className="gap-1 font-normal hover:bg-accent hover:text-accent-foreground">
                  <FileText className="size-3 opacity-70" />
                  {ref.title || ref.slug}
                </Badge>
              </Link>
            ))}
          </div>
        )}
      </header>

      <MarkdownView markdown={parsed?.body ?? detailQuery.data.text} />
    </div>
  );

  return <SplitPane header={header} list={list} detail={detail} />;
}
