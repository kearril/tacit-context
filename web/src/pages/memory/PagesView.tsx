import { AnimatePresence, motion } from "motion/react";
import { useState } from "react";
import { Link, NavLink, useParams } from "react-router";
import { ApiError } from "../../api/client";
import { ReferenceDoodle, SearchDoodle, TeacupDoodle } from "../../components/doodles";
import { EmptyState, TextButton } from "../../components/pen";
import { Prose } from "../../components/prose";
import { copy } from "../../copy";
import { pageBody } from "../../lib/memory";
import { memoryPaths, pagePath } from "../../lib/routes";
import { dateKey, dayOf } from "../../lib/today";
import { LIST, ListAndDetail, Loaded, PickOne, PREVIEW_ROW, ROW } from "./layout";
import { type PageItem, titlesOf, usePage, usePages } from "./queries";
import { useStepsToList } from "./steps";

const text = copy.memory.pages;

function matches(page: PageItem, rawWords: string): boolean {
  const words = rawWords.trim().toLowerCase();
  if (words === "") {
    return true;
  }
  return (
    page.title.toLowerCase().includes(words) ||
    page.slug.toLowerCase().includes(words) ||
    page.summary.toLowerCase().includes(words)
  );
}

function UpdatedNote({ page, today }: { readonly page: PageItem; readonly today: string }) {
  const updated = page.updated ? dayOf(page.updated) : null;
  const todayYear = dayOf(today).getFullYear();
  return (
    <span className="text-[12.5px] text-ink-muted tabular-nums">
      {updated === null ? text.neverUpdated : text.updated(updated, todayYear)}
    </span>
  );
}

function PageRow({
  page,
  today,
  steps,
  preview,
}: {
  readonly page: PageItem;
  readonly today: string;
  readonly steps: number | undefined;
  readonly preview: boolean;
}) {
  return (
    <NavLink to={pagePath(page.slug)} state={steps} className={`${ROW} ${preview ? PREVIEW_ROW : ""}`}>
      <span className="flex items-start gap-2.5">
        <span className="mt-0.5 flex-none">
          <ReferenceDoodle size={16} />
        </span>
        <span className="min-w-0 flex-1">
          <span className="block leading-snug font-medium [overflow-wrap:anywhere]">{page.title}</span>
          {page.summary && (
            <span className="mt-0.5 line-clamp-2 block text-[13.5px] leading-snug [overflow-wrap:anywhere] text-ink-soft">
              {page.summary}
            </span>
          )}
          <span className="mt-1 flex flex-wrap items-center gap-x-2.5 gap-y-1">
            <UpdatedNote page={page} today={today} />
          </span>
        </span>
      </span>
    </NavLink>
  );
}

function sortPages(pages: readonly PageItem[]): PageItem[] {
  return [...pages].sort((a, b) => {
    if (a.updated && b.updated) {
      return b.updated.localeCompare(a.updated) || a.slug.localeCompare(b.slug);
    }
    if (a.updated) {
      return -1;
    }
    if (b.updated) {
      return 1;
    }
    return a.slug.localeCompare(b.slug);
  });
}

function PageList({
  total,
  shown,
  words,
  onChange,
  today,
  previewSlug,
}: {
  readonly total: number;
  readonly shown: readonly PageItem[];
  readonly words: string;
  readonly onChange: (words: string) => void;
  readonly today: string;
  readonly previewSlug: string | null;
}) {
  const currentSlug = useParams().slug;
  const steps = useStepsToList(currentSlug !== undefined);
  return (
    <div className="flex flex-col gap-5">
      <label className="flex min-h-11 items-center gap-2 rounded-sketch border-pen border-pencil bg-sheet px-3.5 text-ink-muted focus-within:border-forest">
        <SearchDoodle />
        <span className="sr-only">{copy.memory.filter}</span>
        <input
          type="search"
          value={words}
          placeholder={copy.memory.filterHint}
          onChange={(event) => onChange(event.target.value)}
          className="w-full min-w-0 border-0 bg-transparent text-[15px] text-ink outline-none placeholder:text-ink-muted"
        />
      </label>
      <p className="m-0 px-1 text-[13px] text-ink-muted">{text.count(shown.length, total)}</p>
      {shown.length === 0 ? (
        <div className="flex flex-col items-start gap-3 px-1">
          <p className="m-0 font-hand text-2xl text-ink-soft">{text.noMatch}</p>
          <TextButton onClick={() => onChange("")}>{copy.memory.clearFilters}</TextButton>
        </div>
      ) : (
        <nav aria-label={copy.memory.tabs.pages}>
          <ul className={`${LIST} [--mark:--page-row]`}>
            {/* Rows a filter takes away fade at once; the rest slide up to close the gap. */}
            <AnimatePresence initial={false} mode="popLayout">
              {shown.map((page) => (
                <motion.li
                  key={page.slug}
                  layout="position"
                  initial={{ opacity: 0, y: 6 }}
                  animate={{ opacity: 1, y: 0 }}
                  exit={{ opacity: 0, scale: 0.97, transition: { duration: 0.14 } }}
                  transition={{ type: "spring", duration: 0.4, bounce: 0.18 }}
                >
                  <PageRow
                    page={page}
                    today={today}
                    steps={steps}
                    preview={currentSlug === undefined && page.slug === previewSlug}
                  />
                </motion.li>
              ))}
            </AnimatePresence>
          </ul>
        </nav>
      )}
    </div>
  );
}

function Detail({
  slug,
  pages,
  today,
}: {
  readonly slug: string;
  readonly pages: ReadonlyMap<string, PageItem>;
  readonly today: string;
}) {
  const doc = usePage(slug);
  const item = pages.get(slug);
  if ((doc.error instanceof ApiError && doc.error.status === 404) || (doc.data && !item)) {
    return (
      <EmptyState
        picture={<TeacupDoodle />}
        message={text.notFound(slug)}
        action={
          // Narrower, the detail's own way back already stands above it.
          <Link to={memoryPaths.pages} className="hidden text-forest lg:inline">
            {copy.memory.back}
          </Link>
        }
      />
    );
  }
  return (
    <Loaded query={doc}>
      {(reply) =>
        item && (
          <article key={slug} className="pen-enter max-w-[46rem]">
            <h2 className="mt-2 mb-0 font-serif text-3xl leading-tight font-semibold [overflow-wrap:anywhere] desk:text-[34px]">
              {item.title}
            </h2>
            {item.summary && (
              <p className="mt-3 mb-0 text-[16px] leading-relaxed [overflow-wrap:anywhere] text-ink-soft">
                {item.summary}
              </p>
            )}
            <div className="mt-3.5 flex flex-wrap items-center gap-x-3 gap-y-2 text-sm">
              <UpdatedNote page={item} today={today} />
            </div>
            <Prose text={pageBody(reply.text)} pages={titlesOf([...pages.values()])} className="mt-9" />
          </article>
        )
      }
    </Loaded>
  );
}

/** The pages, filtered and sorted by when each was last updated; one picked is read in full beside them. */
export function PagesView() {
  const { slug } = useParams();
  const list = usePages();
  const [words, setWords] = useState("");
  const today = dateKey(new Date());
  return (
    <Loaded query={list}>
      {(reply) => {
        if (reply.pages.length === 0 && slug === undefined) {
          return <EmptyState picture={<TeacupDoodle />} message={text.empty} />;
        }
        const pageMap = new Map(reply.pages.map((page) => [page.slug, page]));
        const shown = sortPages(reply.pages.filter((page) => matches(page, words)));
        const first = shown[0] ?? null;
        return (
          <ListAndDetail
            list={
              <PageList
                total={reply.pages.length}
                shown={shown}
                words={words}
                onChange={setWords}
                today={today}
                previewSlug={first?.slug ?? null}
              />
            }
            detail={slug === undefined ? null : <Detail key={slug} slug={slug} today={today} pages={pageMap} />}
            preview={
              first === null ? null : <Detail key={first.slug} slug={first.slug} today={today} pages={pageMap} />
            }
            activeKey={slug}
            backTo={memoryPaths.pages}
            empty={<PickOne message={text.pick} />}
          />
        );
      }}
    </Loaded>
  );
}
