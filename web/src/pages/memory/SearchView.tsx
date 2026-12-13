import { Fragment, type ReactNode, useEffect } from "react";
import { Link, useSearchParams } from "react-router";
import { Segmented } from "../../components/controls";
import { BubblesDoodle, InfoDoodle, ReferenceDoodle, RummageDoodle, TeacupDoodle } from "../../components/doodles";
import { EmptyState, InkBar, SketchButton } from "../../components/pen";
import { copy } from "../../copy";
import { clientName } from "../../lib/client-name";
import { markedWords } from "../../lib/memory";
import { setPaperRummaging } from "../../lib/paper-world";
import { pagePath, rawPath } from "../../lib/routes";
import { type PageSearchHit, type RawSearchHit, type SearchScope, useSearch } from "./queries";

const text = copy.memory.search;

const SCOPES = ["pages", "raw"] as const satisfies readonly SearchScope[];

function scopeOf(value: string | null): SearchScope {
  return value === "raw" ? "raw" : "pages";
}

/** The words of the query, marked where they appear in a passage. */
function Marked({ passage, query }: { readonly passage: string; readonly query: string }): ReactNode {
  const words = markedWords(query);
  if (words.length === 0) {
    return passage;
  }
  const pattern = new RegExp(`(${words.map((word) => word.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")).join("|")})`, "giu");
  return passage.split(pattern).map((part, i) =>
    i % 2 === 1 ? (
      <mark key={i} className="rounded-[3px] bg-amber-fill/70 px-0.5 text-ink">
        {part}
      </mark>
    ) : (
      <Fragment key={i}>{part}</Fragment>
    ),
  );
}

function rawTitleOf(hit: RawSearchHit): string {
  if (hit.title) {
    return hit.title;
  }
  const [, client = "", month = ""] = hit.source.split("/");
  return text.rawTitle(clientName(client), month);
}

function Confidence({ probability }: { readonly probability: number }) {
  return (
    <div className="hidden w-28 flex-none flex-col items-end gap-1.5 pt-1.5 desk:flex">
      <InkBar
        value={probability}
        label={`${text.confidence}：${text.confidenceLevel(probability)}`}
        className="w-full"
      />
      <span aria-hidden="true" className="font-hand text-[17px] leading-none text-ink-soft">
        {text.confidenceLevel(probability)}
      </span>
    </div>
  );
}

function PageResult({
  hit,
  query,
  index,
}: {
  readonly hit: PageSearchHit;
  readonly query: string;
  readonly index: number;
}) {
  return (
    <li
      className="pen-enter -mx-3.5 flex gap-4 rounded-lg border-b border-dashed border-pencil-soft/80 px-3.5 py-5 transition-colors duration-200 last:border-b-0 hover:bg-sheet/75 motion-reduce:transition-none desk:gap-5"
      style={{ animationDelay: `${Math.min(index, 6) * 45}ms` }}
    >
      <span className="mt-1 flex-none">
        <ReferenceDoodle />
      </span>
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
          <Link
            to={pagePath(hit.slug)}
            className="font-serif text-lg leading-snug font-semibold text-ink no-underline decoration-pencil underline-offset-4 hover:underline"
          >
            {hit.title}
          </Link>
          <span className="text-[13px] text-ink-muted">
            {text.layers.page}
            {hit.lineFrom !== null && `，${text.lines(hit.lineFrom, hit.lineTo ?? hit.lineFrom)}`}
          </span>
          {hit.probability !== null && (
            <span className="font-hand text-base leading-none text-ink-muted desk:hidden">
              {text.confidenceLevel(hit.probability)}
            </span>
          )}
        </div>
        {hit.summary && (
          <p className="mt-1 mb-0 text-[14px] leading-snug [overflow-wrap:anywhere] text-ink-muted">{hit.summary}</p>
        )}
        <p className="mt-1.5 mb-0 line-clamp-3 text-[15px] leading-relaxed [overflow-wrap:anywhere] text-ink-soft">
          <Marked passage={hit.match} query={query} />
        </p>
      </div>
      {hit.probability !== null && <Confidence probability={hit.probability} />}
    </li>
  );
}

function RawResult({
  hit,
  query,
  index,
}: {
  readonly hit: RawSearchHit;
  readonly query: string;
  readonly index: number;
}) {
  return (
    <li
      className="pen-enter -mx-3.5 flex gap-4 rounded-lg border-b border-dashed border-pencil-soft/80 px-3.5 py-5 transition-colors duration-200 last:border-b-0 hover:bg-sheet/75 motion-reduce:transition-none desk:gap-5"
      style={{ animationDelay: `${Math.min(index, 6) * 45}ms` }}
    >
      <span className="mt-1 flex-none">
        <BubblesDoodle />
      </span>
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
          <Link
            to={rawPath(hit.source, hit.lineFrom, hit.lineTo)}
            className="font-serif text-lg leading-snug font-semibold text-ink no-underline decoration-pencil underline-offset-4 hover:underline"
          >
            {rawTitleOf(hit)}
          </Link>
          <span className="text-[13px] text-ink-muted">
            {text.layers.raw}
            {hit.date && ` · ${hit.date}`}
            {hit.project && ` · ${hit.project}`}
            {hit.lineFrom !== null && `，${text.lines(hit.lineFrom, hit.lineTo ?? hit.lineFrom)}`}
          </span>
          {hit.probability !== null && (
            <span className="font-hand text-base leading-none text-ink-muted desk:hidden">
              {text.confidenceLevel(hit.probability)}
            </span>
          )}
        </div>
        <p className="mt-1.5 mb-0 line-clamp-3 text-[15px] leading-relaxed [overflow-wrap:anywhere] text-ink-soft">
          <Marked passage={hit.match} query={query} />
        </p>
      </div>
      {hit.probability !== null && <Confidence probability={hit.probability} />}
    </li>
  );
}

/** What memory says about a question, as the agents' own recall finds it: ranked by the decision model, or nothing. */
export function SearchView() {
  const [params, setParams] = useSearchParams();
  const query = params.get("q") ?? "";
  const scope = scopeOf(params.get("scope"));
  const search = useSearch(query, scope);
  const rummaging = query.trim() !== "" && search.isFetching;

  useEffect(() => {
    setPaperRummaging(rummaging);
    return () => setPaperRummaging(false);
  }, [rummaging]);

  if (query.trim() === "") {
    return <EmptyState picture={<TeacupDoodle />} message={text.empty} />;
  }

  return (
    <section className="mx-auto mt-8 max-w-4xl" aria-busy={search.isFetching}>
      <div className="flex flex-wrap items-center justify-between gap-x-8 gap-y-4 border-b border-pencil-soft/60 pb-4">
        <h2 className="m-0 min-w-0 font-serif text-2xl font-semibold [overflow-wrap:anywhere] desk:text-[28px]">
          {text.heading(query)}
        </h2>
        <Segmented
          label={text.scope}
          value={scope}
          options={SCOPES.map((value) => ({ value, label: text.scopes[value] }))}
          onChange={(next) =>
            setParams((now) => {
              const nextParams = new URLSearchParams(now);
              nextParams.set("scope", next);
              return nextParams;
            })
          }
        />
      </div>

      {search.isFetching ? (
        <div role="status" className="mt-14 flex flex-col items-center gap-3 text-center">
          <RummageDoodle />
          <p className="m-0 font-hand text-3xl text-ink-soft">{text.searching}</p>
          <p className="m-0 text-sm text-ink-muted">{text.searchingWhy}</p>
        </div>
      ) : search.isError ? (
        <div role="alert" className="mt-10 flex flex-wrap items-center gap-4">
          <p className="m-0 [overflow-wrap:anywhere] text-amber-ink">{text.failed(search.error.message)}</p>
          <SketchButton variant="secondary" size="sm" onClick={() => void search.refetch()}>
            {copy.memory.retry}
          </SketchButton>
        </div>
      ) : (
        search.data && (
          <>
            {search.data.reply.notes.map((note) => (
              <p key={note} className="mt-6 mb-0 flex items-start gap-2 text-sm text-amber-ink">
                <InfoDoodle className="mt-0.5 flex-none" />
                {text.notes[note] ?? note}
              </p>
            ))}
            {search.data.reply.items.length === 0 ? (
              <div className="mt-12 flex flex-col items-start gap-2">
                <TeacupDoodle />
                <p className="m-0 font-hand text-3xl text-ink-soft">{text.none}</p>
                <p className="m-0 text-sm text-ink-muted">{text.noneWhy}</p>
              </div>
            ) : (
              <>
                <p className="sr-only" role="status">
                  {text.results(search.data.reply.items.length)}
                </p>
                <ol className="mt-2 mb-0 flex list-none flex-col p-0">
                  {search.data.scope === "pages"
                    ? [...search.data.reply.items]
                        .sort((a, b) => (b.probability ?? 0) - (a.probability ?? 0))
                        .map((hit, i) => (
                          <PageResult key={`${hit.slug}:${hit.lineFrom ?? ""}`} hit={hit} query={query} index={i} />
                        ))
                    : [...search.data.reply.items]
                        .sort((a, b) => (b.probability ?? 0) - (a.probability ?? 0))
                        .map((hit, i) => (
                          <RawResult key={`${hit.source}:${hit.lineFrom ?? ""}`} hit={hit} query={query} index={i} />
                        ))}
                </ol>
              </>
            )}
          </>
        )
      )}
    </section>
  );
}
