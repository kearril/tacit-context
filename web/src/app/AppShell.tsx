import { useMutation } from "@tanstack/react-query";
import { AnimatePresence, LazyMotion, MotionConfig, domMax, useIsPresent } from "motion/react";
import * as m from "motion/react-m";
import { type ReactNode, useEffect, useState } from "react";
import { NavLink, useLocation, useOutlet } from "react-router";
import { Toaster, toast } from "sonner";
import { api, call } from "@/api/client";
import { useStatus, useTodayWarnings } from "@/api/queries";
import {
  OverviewGraphIcon,
  PagesDocIcon,
  PersonaUserIcon,
  RawChatIcon,
  SettingsCogIcon,
  WorkstreamsLayersIcon,
} from "@/components/icons/AnimatedIcons";
import { ThemeToggle } from "@/components/ThemeToggle";
import { Spinner } from "@/components/ui/spinner";
import { Tooltip, TooltipContent, TooltipHint, TooltipProvider, TooltipTrigger } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { isNewerVersion } from "@/lib/format";
import { JELLY_SPRING, NAV_PILL_SPRING, VIEW_SWAP_ENTER, VIEW_SWAP_EXIT, VIEW_SWAP_FROM } from "@/lib/motion";
import { PROJECT_URL, paths } from "@/lib/routes";
import { useTheme } from "@/lib/theme";
import { cn } from "@/lib/utils";
import { preloadAllRoutes, preloadRoute } from "./route-loaders";

function routeGroupKey(pathname: string): string {
  const first = pathname.split("/").filter(Boolean)[0];
  return first ?? "overview";
}

const MAIN_NAV = [
  { to: paths.overview, label: copy.nav.overview, icon: OverviewGraphIcon, end: true },
  { to: paths.persona, label: copy.nav.persona, icon: PersonaUserIcon, end: false },
  { to: paths.workstreams, label: copy.nav.workstreams, icon: WorkstreamsLayersIcon, end: false },
  { to: paths.pages, label: copy.nav.pages, icon: PagesDocIcon, end: false },
  { to: paths.raw, label: copy.nav.raw, icon: RawChatIcon, end: false },
  { to: paths.settings, label: copy.nav.settings, icon: SettingsCogIcon, end: true },
] as const;

function RouteSwapLayer({ children }: { readonly children: ReactNode }) {
  const isPresent = useIsPresent();
  return (
    <m.div
      initial={VIEW_SWAP_FROM}
      animate={{ opacity: 1, y: 0 }}
      exit={{ opacity: 0, transition: VIEW_SWAP_EXIT }}
      transition={VIEW_SWAP_ENTER}
      aria-hidden={!isPresent}
      inert={!isPresent}
      className="col-start-1 row-start-1 flex min-h-0 flex-col overflow-hidden"
    >
      {children}
    </m.div>
  );
}

function TopNav({ pathname, warningCount }: { readonly pathname: string; readonly warningCount: number }) {
  const [hoveredNav, setHoveredNav] = useState<string | null>(null);
  return (
    <nav
      aria-label={copy.nav.label}
      className="jade-glass pointer-events-auto fixed bottom-[max(0.75rem,env(safe-area-inset-bottom))] left-1/2 z-40 inline-flex h-12 shrink-0 -translate-x-1/2 items-center gap-0.5 rounded-full p-1 sm:static sm:z-auto sm:h-11 sm:translate-x-0 sm:justify-self-center"
    >
      {MAIN_NAV.map(({ to, label, icon: Icon, end }) => {
        const active = end ? pathname === to : pathname === to || pathname.startsWith(`${to}/`);
        const iconActive = active || hoveredNav === to;
        return (
          <Tooltip key={to}>
            <TooltipTrigger
              render={
                <NavLink
                  to={to}
                  end={end}
                  onMouseEnter={() => {
                    setHoveredNav(to);
                    preloadRoute(to);
                  }}
                  onFocus={() => preloadRoute(to)}
                  onMouseLeave={() => setHoveredNav((cur) => (cur === to ? null : cur))}
                  className={cn(
                    "relative flex h-10 min-w-10 items-center justify-center gap-1.5 rounded-full px-2.5 text-[13.5px] whitespace-nowrap no-underline transition-colors select-none sm:h-9 sm:min-w-0 xl:px-3.5",
                    active
                      ? "font-semibold text-foreground"
                      : "font-medium text-muted-foreground hover:text-foreground",
                  )}
                >
                  {active && (
                    <m.span
                      layoutId="topbar-nav-pill"
                      transition={NAV_PILL_SPRING}
                      aria-hidden="true"
                      className="jade-pill-active pointer-events-none absolute inset-0 z-0 rounded-full"
                    />
                  )}
                  <span className="relative z-10 inline-flex items-center gap-1.5">
                    <Icon active={iconActive} className="size-4 shrink-0" />
                    <span className="sr-only lg:not-sr-only">{label}</span>
                    {to === paths.settings && warningCount > 0 && (
                      <span
                        aria-label={copy.nav.todayWarningsAria(warningCount)}
                        className="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-status-warn/18 px-1 font-mono text-[10.5px] font-semibold text-status-warn tabular-nums"
                      >
                        {warningCount}
                      </span>
                    )}
                  </span>
                </NavLink>
              }
            />
            <TooltipContent side="bottom" className="lg:hidden">
              {label}
            </TooltipContent>
          </Tooltip>
        );
      })}
    </nav>
  );
}

function VersionUpdatePill({ version }: { readonly version: string }) {
  const updateCheck = useMutation({
    mutationFn: () => call(api.GET("/api/update-check", { params: { query: { refresh: true } } })),
    onSuccess: (data) => {
      if (isNewerVersion(data.latestVersion, version)) {
        const releaseUrl = data.releaseUrl;
        const safeUrl = releaseUrl && /^https?:\/\//i.test(releaseUrl) ? releaseUrl : null;
        toast.info(
          copy.about.newer(data.latestVersion ?? ""),
          safeUrl
            ? {
                action: {
                  label: copy.about.viewRelease,
                  onClick: () => window.open(safeUrl, "_blank", "noopener,noreferrer"),
                },
              }
            : undefined,
        );
        return;
      }
      toast.success(copy.about.latest);
    },
    onError: (err) => {
      toast.error(copy.about.checkFailed(err instanceof Error ? err.message : String(err)));
    },
  });

  return (
    <TooltipHint content={updateCheck.isPending ? copy.about.checking : copy.nav.versionTip} side="bottom">
      <button
        type="button"
        disabled={updateCheck.isPending}
        aria-label={`v${version} · ${updateCheck.isPending ? copy.about.checking : copy.nav.versionTip}`}
        onClick={() => updateCheck.mutate()}
        className="jade-glass pressable hidden h-9 max-w-[184px] shrink-0 items-center gap-1.5 rounded-full px-3 font-mono text-[12px] font-medium text-muted-foreground tabular-nums transition-colors hover:text-foreground focus-visible:outline-2 focus-visible:outline-ring disabled:cursor-wait disabled:opacity-80 md:inline-flex"
      >
        {updateCheck.isPending && <Spinner className="size-3 shrink-0 text-primary" />}
        <span className="truncate">{`v${version}`}</span>
      </button>
    </TooltipHint>
  );
}

export function AppShell() {
  const location = useLocation();
  const status = useStatus();
  const warnings = useTodayWarnings();
  const { resolved } = useTheme();
  const warningCount = warnings.data?.count ?? 0;
  const outlet = useOutlet();
  const topRouteKey = routeGroupKey(location.pathname);

  useEffect(() => {
    const win = window as Window & {
      requestIdleCallback?: (cb: () => void, opts?: { timeout: number }) => number;
      cancelIdleCallback?: (id: number) => void;
    };
    if (typeof win.requestIdleCallback === "function") {
      const id = win.requestIdleCallback(preloadAllRoutes, { timeout: 2_000 });
      return () => win.cancelIdleCallback?.(id);
    }
    const timer = window.setTimeout(preloadAllRoutes, 800);
    return () => window.clearTimeout(timer);
  }, []);

  return (
    <LazyMotion features={domMax}>
      <MotionConfig reducedMotion="user">
        <TooltipProvider>
          <div className="relative flex h-dvh w-full flex-col overflow-hidden bg-background text-foreground">
            {/* Subtle full-bleed porcelain skylight wash (no colored corner blobs) */}
            <div
              aria-hidden="true"
              className="pointer-events-none fixed inset-0 z-0"
              style={{
                background:
                  "radial-gradient(120% 72% at 50% -12%, var(--ambient-1) 0%, transparent 68%), linear-gradient(180deg, transparent 58%, var(--ambient-2) 100%)",
              }}
            />

            <a
              href="#content"
              className="sr-only z-50 rounded-full bg-primary px-3.5 py-1.5 text-xs font-medium text-primary-foreground focus:not-sr-only focus:fixed focus:top-3 focus:left-3"
            >
              {copy.skipToContent}
            </a>

            {/* Floating 3-section top bar (nav docks to bottom on phones < sm) */}
            <header className="pointer-events-none fixed inset-x-3 top-[max(0.75rem,env(safe-area-inset-top))] z-40 flex h-12 items-center justify-between gap-2 sm:inset-x-4 sm:top-3.5 xl:inset-x-5 xl:grid xl:grid-cols-[1fr_auto_1fr] xl:gap-3">
              {/* Left: Bare brand mark & title (icon-only on phones < sm) */}
              <div className="pointer-events-auto justify-self-start">
                <NavLink
                  to={paths.overview}
                  aria-label={copy.brand}
                  className="group inline-flex items-center gap-2.5 px-1 py-1 text-foreground no-underline select-none"
                >
                  <m.img
                    src={`${import.meta.env.BASE_URL}favicon.svg`}
                    alt=""
                    width={32}
                    height={32}
                    decoding="async"
                    aria-hidden="true"
                    whileHover={{ rotate: -8, scale: 1.08 }}
                    whileTap={{ scale: 0.92 }}
                    transition={JELLY_SPRING}
                    className="size-8 shrink-0 drop-shadow-[0_6px_14px_oklch(0.28_0.03_264/0.3)]"
                  />
                  <span className="hidden text-[15.5px] font-semibold tracking-[-0.025em] sm:inline">{copy.brand}</span>
                </NavLink>
              </div>

              {/* Center: Floating 6-route jade pill navigation */}
              <TopNav pathname={location.pathname} warningCount={warningCount} />

              {/* Right: Independent Version Pill + GitHub + Theme Toggle */}
              <div className="pointer-events-auto flex items-center gap-2 justify-self-end">
                {status.data?.version && <VersionUpdatePill version={status.data.version} />}
                <TooltipHint content={copy.about.github} side="bottom">
                  <m.a
                    href={PROJECT_URL}
                    target="_blank"
                    rel="noreferrer"
                    aria-label={copy.about.github}
                    whileHover={{ y: -1, scale: 1.04 }}
                    whileTap={{ scale: 0.93 }}
                    transition={JELLY_SPRING}
                    className="jade-glass inline-flex size-9 shrink-0 items-center justify-center rounded-full text-muted-foreground transition-colors hover:text-foreground"
                  >
                    <GitHubMark className="size-[17px]" />
                  </m.a>
                </TooltipHint>
                <ThemeToggle />
              </div>
            </header>

            <main
              id="content"
              className="relative z-10 grid min-h-0 min-w-0 flex-1 grid-rows-[minmax(0,1fr)] overflow-hidden pt-[calc(3.75rem+env(safe-area-inset-top))] pb-[calc(4.25rem+env(safe-area-inset-bottom))] sm:pt-16 sm:pb-0"
            >
              <AnimatePresence initial={false} mode="sync">
                <RouteSwapLayer key={topRouteKey}>{outlet}</RouteSwapLayer>
              </AnimatePresence>
            </main>

            <Toaster
              theme={resolved}
              position="bottom-center"
              offset={72}
              mobileOffset={{ bottom: "calc(4.5rem + env(safe-area-inset-bottom))" }}
              toastOptions={{
                className: "jade-glass-strong !rounded-2xl !text-[13px] !text-foreground",
              }}
            />
          </div>
        </TooltipProvider>
      </MotionConfig>
    </LazyMotion>
  );
}

function GitHubMark({ className }: { readonly className?: string }) {
  return (
    <svg viewBox="0 0 24 24" fill="currentColor" className={className} aria-hidden="true">
      <path d="M12 .5C5.65.5.5 5.65.5 12c0 5.08 3.29 9.39 7.86 10.91.58.11.79-.25.79-.56 0-.28-.01-1.02-.02-2-3.2.7-3.88-1.54-3.88-1.54-.52-1.33-1.28-1.69-1.28-1.69-1.05-.71.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.76 2.7 1.25 3.36.96.1-.75.4-1.25.73-1.54-2.55-.29-5.24-1.28-5.24-5.68 0-1.25.45-2.28 1.19-3.08-.12-.29-.52-1.46.11-3.05 0 0 .97-.31 3.17 1.18a11 11 0 0 1 5.77 0c2.2-1.49 3.17-1.18 3.17-1.18.63 1.59.23 2.76.11 3.05.74.8 1.19 1.83 1.19 3.08 0 4.41-2.69 5.39-5.26 5.67.41.36.78 1.06.78 2.14 0 1.54-.01 2.79-.01 3.17 0 .31.21.67.8.56A11.51 11.51 0 0 0 23.5 12C23.5 5.65 18.35.5 12 .5z" />
    </svg>
  );
}
