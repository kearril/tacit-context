import { useEffect, useRef, useState, type ReactNode } from "react";
import { Link, NavLink, Outlet, ScrollRestoration, useMatch, useNavigate, useSearchParams } from "react-router";
import { BrandDoodle, GearDoodle, MoonDoodle, NotebookDoodle, SearchDoodle, SunDoodle } from "../components/doodles";
import { PaperCanvas } from "../components/PaperCanvas";
import { PaperHint } from "../components/pen";
import { copy } from "../copy";
import { isDaytime } from "../lib/daytime";
import { dayPath, memoryPaths, paths, searchPath } from "../lib/routes";
import { isSearchShortcut } from "./search-shortcut";

interface Page {
  readonly path: string;
  readonly label: string;
  readonly icon: ReactNode;
}

function pages(daytime: boolean): readonly Page[] {
  return [
    { path: paths.today, label: copy.nav.today, icon: daytime ? <SunDoodle /> : <MoonDoodle /> },
    { path: paths.memory, label: copy.nav.memory, icon: <NotebookDoodle /> },
    { path: paths.settings, label: copy.nav.settings, icon: <GearDoodle /> },
  ];
}

/** The frame around every page: the product's mark, the three pages, the search box, and the page itself. */
export function AppShell() {
  const searchBox = useRef<HTMLInputElement>(null);
  // On a phone the search box folds into a button until it is wanted.
  const [searchOpen, setSearchOpen] = useState(false);
  const items = pages(isDaytime(new Date()));
  // Another day of the history is still the today page.
  const onTodayIndex = useMatch({ path: paths.today, end: true });
  const onOtherDay = useMatch(dayPath(":date"));
  const onToday = onTodayIndex !== null || onOtherDay !== null;
  const navigate = useNavigate();
  const onSearch = useMatch(memoryPaths.search) !== null;
  const [params] = useSearchParams();
  const asked = onSearch ? (params.get("q") ?? "") : "";

  useEffect(() => {
    if (searchOpen) {
      searchBox.current?.focus();
    }
  }, [searchOpen]);

  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if (isSearchShortcut(event)) {
        event.preventDefault();
        setSearchOpen(true);
        searchBox.current?.focus();
      }
    }
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, []);

  const link = (page: Page, look: string) =>
    page.path === paths.today ? (
      <Link key={page.path} to={page.path} aria-current={onToday ? "page" : undefined} className={look}>
        {page.icon}
        <span>{page.label}</span>
      </Link>
    ) : (
      <NavLink key={page.path} to={page.path} className={look}>
        {page.icon}
        <span>{page.label}</span>
      </NavLink>
    );

  return (
    <>
      <PaperCanvas />
      <div className="relative z-10 mx-auto flex min-h-dvh max-w-(--page-width) flex-col px-5 desk:px-10">
        <a
          href="#content"
          className="sr-only rounded-sketch bg-sheet px-4 py-2 text-forest focus:not-sr-only focus:absolute focus:top-3 focus:left-3"
        >
          {copy.skipToContent}
        </a>
        <header className="flex items-center gap-7 border-b border-pencil-soft/45 py-4.5">
          <NavLink to={paths.today} className="flex items-center gap-2.5 text-ink no-underline">
            <BrandDoodle />
            <span className="font-serif text-[22px] font-semibold tracking-[-0.015em]">{copy.brand}</span>
          </NavLink>
          <nav
            aria-label={copy.nav.label}
            className="slide-mark hidden items-center gap-6 [--mark:--tab-mark] before:top-auto before:h-[2px] before:rounded-full before:bg-forest desk:flex forced-colors:before:bg-[CanvasText]"
          >
            {items.map((page) =>
              link(
                page,
                "flex min-h-10 items-center gap-1.5 border-b-2 border-transparent px-1 text-[15px] text-ink-muted no-underline transition-colors hover:text-ink aria-[current=page]:font-semibold aria-[current=page]:text-ink not-supports-[anchor-name:--a]:aria-[current=page]:border-forest motion-reduce:transition-none",
              ),
            )}
          </nav>
          <search className="ml-auto flex min-w-0">
            <button
              type="button"
              aria-label={copy.search.open}
              onClick={() => setSearchOpen(true)}
              className={`min-h-11 min-w-11 cursor-pointer items-center justify-center rounded-sketch border-pen border-pencil bg-sheet text-ink-muted desk:hidden ${searchOpen || asked ? "hidden" : "flex"}`}
            >
              <SearchDoodle />
            </button>
            <form
              className={`min-w-0 desk:flex ${searchOpen || asked ? "flex" : "hidden"}`}
              onSubmit={(event) => {
                event.preventDefault();
                const query = new FormData(event.currentTarget).get("q")?.toString().trim() ?? "";
                if (query !== "") {
                  const scope = onSearch && params.get("scope") === "raw" ? "raw" : "pages";
                  navigate(searchPath(query, scope));
                }
              }}
            >
              <label className="flex min-h-11 min-w-0 items-center gap-2 rounded-sketch border-pen border-pencil bg-sheet px-4 text-ink-muted focus-within:border-forest focus-within:outline-2 focus-within:outline-offset-3 focus-within:outline-forest desk:w-72">
                <SearchDoodle />
                <span className="sr-only">{copy.search.label}</span>
                <input
                  // A new search, or leaving the results, sets the box to what is being asked, if anything.
                  key={asked}
                  ref={searchBox}
                  name="q"
                  type="search"
                  enterKeyHint="search"
                  defaultValue={asked}
                  placeholder={copy.search.placeholder}
                  aria-keyshortcuts="/"
                  onBlur={(event) => setSearchOpen(event.currentTarget.value !== "")}
                  className="w-full min-w-0 border-0 bg-transparent text-[15px] text-ink outline-none placeholder:text-ink-muted desk:w-56"
                />
                <span className="group relative hidden desk:inline">
                  <kbd className="rounded-sketch border-pen border-pencil-soft px-1.5 font-sans text-xs">/</kbd>
                  <PaperHint className="top-full right-0 mt-2 hidden group-hover:block">
                    {copy.search.shortcutHint}
                  </PaperHint>
                </span>
              </label>
            </form>
          </search>
        </header>
        <ScrollRestoration />
        <main id="content" tabIndex={-1} className="flex-1 pt-6 pb-28 outline-none desk:pt-8 desk:pb-16">
          <Outlet />
        </main>
        <nav
          aria-label={copy.nav.label}
          className="slide-mark fixed inset-x-0 bottom-0 z-20 flex justify-around border-t-(length:--pen) border-pencil bg-sheet pb-[env(safe-area-inset-bottom)] [--mark-x:-1.25rem] [--mark:--bar-mark] before:bottom-auto before:h-[3px] before:rounded-full before:bg-forest desk:hidden"
        >
          {items.map((page) =>
            link(
              page,
              "flex min-h-14 min-w-20 flex-col items-center justify-center gap-0.5 text-xs text-ink-muted no-underline transition-colors aria-[current=page]:text-forest motion-reduce:transition-none",
            ),
          )}
        </nav>
      </div>
    </>
  );
}
