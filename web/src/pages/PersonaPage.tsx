import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, FileText, Globe, Tag } from "lucide-react";
import { useMemo, useState } from "react";
import { api, call } from "@/api/client";
import { queryKeys } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { CopyButton } from "@/components/CopyButton";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { copy } from "@/copy";
import { splitPersona } from "@/lib/format";
import { cn } from "@/lib/utils";

const t = copy.persona;

type Selection =
  { readonly kind: "global" } | { readonly kind: "full" } | { readonly kind: "domain"; readonly name: string };

export function PersonaPage() {
  useDocumentTitle(t.title);
  const [selection, setSelection] = useState<Selection>({ kind: "global" });

  const persona = useQuery({
    queryKey: queryKeys.persona,
    queryFn: () => call(api.GET("/api/persona")),
    staleTime: 30_000,
  });

  const personaText = persona.data?.text ?? "";
  const sections = useMemo(() => splitPersona(personaText), [personaText]);

  const activeMarkdown = useMemo(() => {
    if (!personaText) {
      return "";
    }
    if (selection.kind === "full") {
      return personaText;
    }
    if (selection.kind === "domain") {
      return sections.domains.find((d) => d.name === selection.name)?.markdown ?? "";
    }
    return sections.global;
  }, [personaText, sections, selection]);

  const activeHeading =
    selection.kind === "full" ? t.full : selection.kind === "domain" ? `Domain: ${selection.name}` : t.global;

  const list = (
    <div className="flex flex-col gap-4 p-2.5">
      <div className="flex flex-col gap-0.5">
        <button
          type="button"
          onClick={() => setSelection({ kind: "global" })}
          className={cn(
            "flex items-center gap-2 rounded-md px-2.5 py-2 text-left text-[13px] transition-colors",
            selection.kind === "global"
              ? "bg-accent font-medium text-accent-foreground"
              : "text-foreground/80 hover:bg-muted",
          )}
        >
          <Globe className="size-3.5 shrink-0 opacity-75" aria-hidden="true" />
          <span>{t.global}</span>
        </button>
        <button
          type="button"
          onClick={() => setSelection({ kind: "full" })}
          className={cn(
            "flex items-center gap-2 rounded-md px-2.5 py-2 text-left text-[13px] transition-colors",
            selection.kind === "full"
              ? "bg-accent font-medium text-accent-foreground"
              : "text-foreground/80 hover:bg-muted",
          )}
        >
          <FileText className="size-3.5 shrink-0 opacity-75" aria-hidden="true" />
          <span>{t.full}</span>
        </button>
      </div>

      {sections.domains.length > 0 && (
        <div className="flex flex-col gap-1">
          <div className="px-2.5 text-[11px] font-medium tracking-wide text-muted-foreground uppercase">
            {t.domainsHeading} ({sections.domains.length})
          </div>
          <ul className="flex flex-col gap-0.5">
            {sections.domains.map((domain) => {
              const active = selection.kind === "domain" && selection.name === domain.name;
              return (
                <li key={domain.name}>
                  <button
                    type="button"
                    onClick={() => setSelection({ kind: "domain", name: domain.name })}
                    className={cn(
                      "flex w-full flex-col gap-0.5 rounded-md px-2.5 py-2 text-left transition-colors",
                      active ? "bg-accent text-accent-foreground" : "text-foreground/85 hover:bg-muted",
                    )}
                  >
                    <span className="flex items-center gap-1.5 text-[13px] font-medium">
                      <Tag className="size-3 shrink-0 opacity-70" aria-hidden="true" />
                      <span className="truncate font-mono text-[12.5px]">{domain.name}</span>
                    </span>
                    {domain.trigger && (
                      <span className="line-clamp-2 pl-4.5 text-[11.5px] text-muted-foreground">{domain.trigger}</span>
                    )}
                  </button>
                </li>
              );
            })}
          </ul>
        </div>
      )}
    </div>
  );

  const detail = (
    <div className="mx-auto flex max-w-3xl flex-col gap-5 px-8 py-7">
      {persona.isPending ? (
        <div className="flex flex-col gap-3">
          <Skeleton className="h-7 w-40" />
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-4 w-5/6" />
          <Skeleton className="h-4 w-3/4" />
        </div>
      ) : persona.isError ? (
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertTitle>{copy.common.loadFailed(persona.error.message)}</AlertTitle>
        </Alert>
      ) : !persona.data.text.trim() ? (
        <Empty className="py-16">
          <EmptyHeader>
            <EmptyTitle>{t.empty}</EmptyTitle>
            <EmptyDescription>{t.subtitle}</EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : (
        <>
          <header className="flex items-center justify-between gap-4 border-b border-border pb-4">
            <div className="min-w-0">
              <h1 className="text-lg font-semibold tracking-[-0.02em]">{activeHeading}</h1>
              <p className="mt-0.5 text-xs text-muted-foreground">{t.subtitle}</p>
            </div>
            <CopyButton value={activeMarkdown} label={t.copyMarkdown} variant="outline" size="sm" showText />
          </header>
          <MarkdownView markdown={activeMarkdown} />
        </>
      )}
    </div>
  );

  return (
    <SplitPane
      listClassName="w-64 xl:w-72"
      header={
        <div className="flex items-center justify-between">
          <span className="text-sm font-semibold">{t.title}</span>
          <span className="font-mono text-xs text-muted-foreground">persona.md</span>
        </div>
      }
      list={list}
      detail={detail}
    />
  );
}
