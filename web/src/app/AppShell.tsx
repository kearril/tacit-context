import { LazyMotion, MotionConfig, domMax } from "motion/react";
import * as m from "motion/react-m";
import { useState } from "react";
import { NavLink, Outlet, useLocation } from "react-router";
import { Toaster } from "sonner";
import { useTodayWarnings } from "@/api/queries";
import {
  BrandJadeMark,
  OverviewGraphIcon,
  PagesDocIcon,
  PersonaUserIcon,
  RawChatIcon,
  SettingsCogIcon,
  WorkstreamsLayersIcon,
} from "@/components/icons/AnimatedIcons";
import { StatusPill } from "@/components/StatusPill";
import { ThemeToggle } from "@/components/ThemeToggle";
import { Tooltip, TooltipContent, TooltipHint, TooltipProvider, TooltipTrigger } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { JELLY_SPRING, NAV_PILL_SPRING, PAGE_SLIDE } from "@/lib/motion";
import { PROJECT_URL, paths } from "@/lib/routes";
import { useTheme } from "@/lib/theme";
import { cn } from "@/lib/utils";
import { OverviewPage } from "@/pages/OverviewPage";

const ROUTE_ORDER: Readonly<Record<string, number>> = {
  overview: 0,
  persona: 1,
  workstreams: 2,
  pages: 3,
  raw: 4,
  settings: 5,
};

function routeGroupKey(pathname: string): string {
  const first = pathname.split("/").filter(Boolean)[0];
  return first ?? "overview";
}

function routeOrderIndex(key: string): number {
  return ROUTE_ORDER[key] ?? 6;
}

const MAIN_NAV = [
  { to: paths.overview, label: copy.nav.overview, icon: OverviewGraphIcon, end: true },
  { to: paths.persona, label: copy.nav.persona, icon: PersonaUserIcon, end: false },
  { to: paths.workstreams, label: copy.nav.workstreams, icon: WorkstreamsLayersIcon, end: false },
  { to: paths.pages, label: copy.nav.pages, icon: PagesDocIcon, end: false },
  { to: paths.raw, label: copy.nav.raw, icon: RawChatIcon, end: false },
  { to: paths.settings, label: copy.nav.settings, icon: SettingsCogIcon, end: false },
] as const;

export function AppShell() {
  const location = useLocation();
  const warnings = useTodayWarnings();
  const { resolved } = useTheme();
  const warningCount = warnings.data?.count ?? 0;
  const [hoveredNav, setHoveredNav] = useState<string | null>(null);
  const isOverview = location.pathname === paths.overview;
  const [overviewMounted, setOverviewMounted] = useState(isOverview);
  if (isOverview && !overviewMounted) {
    setOverviewMounted(true);
  }
  const topRouteKey = routeGroupKey(location.pathname);
  const currentIdx = routeOrderIndex(topRouteKey);
  const [navTrack, setNavTrack] = useState({ idx: currentIdx, dir: 1 as 1 | -1 });
  if (currentIdx !== navTrack.idx) {
    setNavTrack({ idx: currentIdx, dir: currentIdx > navTrack.idx ? 1 : -1 });
  }
  const slideOffset = navTrack.dir * 24;

  return (
    <LazyMotion features={domMax}>
      <MotionConfig reducedMotion="user">
        <TooltipProvider>
          <div className="relative flex h-dvh w-full flex-col overflow-hidden bg-background text-foreground">
            {/* Soft ambient jade aura behind floating chrome (pure radial gradients avoid costly large CSS blurs) */}
            <div aria-hidden="true" className="pointer-events-none fixed inset-0 z-0 overflow-hidden">
              <div
                className="absolute -top-48 left-[8%] h-[46vw] w-[46vw] rounded-full"
                style={{ background: "radial-gradient(circle, var(--ambient-1) 0%, transparent 66%)" }}
              />
              <div
                className="absolute right-[2%] -bottom-44 h-[40vw] w-[40vw] rounded-full"
                style={{ background: "radial-gradient(circle, var(--ambient-2) 0%, transparent 66%)" }}
              />
              <div
                className="absolute top-[26%] -left-32 h-[34vw] w-[34vw] rounded-full"
                style={{ background: "radial-gradient(circle, var(--ambient-3) 0%, transparent 66%)" }}
              />
            </div>

            <a
              href="#content"
              className="sr-only z-50 rounded-full bg-primary px-3.5 py-1.5 text-xs font-medium text-primary-foreground focus:not-sr-only focus:fixed focus:top-3 focus:left-3"
            >
              {copy.skipToContent}
            </a>

            {/* Floating 3-section top bar: bare brand left, 6-route bouncy pill center, tools + liquid status right */}
            <header className="pointer-events-none fixed inset-x-5 top-3.5 z-40 grid h-12 grid-cols-[1fr_auto_1fr] items-center gap-3">
              {/* Left: Bare brand mark & title (no capsule shell) */}
              <div className="pointer-events-auto justify-self-start">
                <NavLink
                  to={paths.overview}
                  className="group inline-flex items-center gap-2.5 px-1 py-1 text-foreground no-underline select-none"
                >
                  <m.span
                    whileHover={{ rotate: -8, scale: 1.08 }}
                    whileTap={{ scale: 0.92 }}
                    transition={JELLY_SPRING}
                    className="flex size-8 shrink-0 items-center justify-center rounded-xl text-white shadow-[0_6px_16px_-4px_oklch(0.52_0.165_248/0.48),inset_0_1px_1px_rgba(255,255,255,0.45)]"
                    style={{ background: "linear-gradient(135deg, var(--primary), var(--status-ok))" }}
                  >
                    <BrandJadeMark className="size-4" />
                  </m.span>
                  <span className="text-[15.5px] font-semibold tracking-[-0.025em]">{copy.brand}</span>
                </NavLink>
              </div>

              {/* Center: Floating 6-route jade pill navigation */}
              <nav
                aria-label={copy.nav.label}
                className="jade-glass pointer-events-auto relative inline-flex h-11 items-center gap-0.5 justify-self-center rounded-full p-1"
              >
                {MAIN_NAV.map(({ to, label, icon: Icon, end }) => {
                  const active = end
                    ? location.pathname === to
                    : location.pathname === to || location.pathname.startsWith(`${to}/`);
                  const iconActive = active || hoveredNav === to;
                  return (
                    <Tooltip key={to}>
                      <TooltipTrigger
                        render={
                          <NavLink
                            to={to}
                            end={end}
                            onMouseEnter={() => setHoveredNav(to)}
                            onMouseLeave={() => setHoveredNav((cur) => (cur === to ? null : cur))}
                            className={cn(
                              "relative flex h-9 items-center gap-1.5 rounded-full px-3.5 text-[13.5px] whitespace-nowrap no-underline transition-colors select-none",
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

              {/* Right: Independent GitHub + Independent Theme Toggle + Liquid Status Pill */}
              <div className="pointer-events-auto flex items-center gap-2 justify-self-end">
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
                <StatusPill />
              </div>
            </header>

            <main id="content" className="relative z-10 flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden pt-16">
              {overviewMounted && (
                <m.div
                  hidden={!isOverview}
                  aria-hidden={!isOverview}
                  initial={false}
                  animate={
                    isOverview
                      ? { opacity: 1, x: 0, transition: PAGE_SLIDE }
                      : { opacity: 0, x: -24, transition: { duration: 0 } }
                  }
                  className={cn("min-h-0 flex-1 flex-col overflow-hidden", isOverview ? "flex" : "hidden")}
                >
                  <OverviewPage active={isOverview} />
                </m.div>
              )}
              {!isOverview && (
                <m.div
                  key={topRouteKey}
                  initial={{ opacity: 0, x: slideOffset }}
                  animate={{ opacity: 1, x: 0 }}
                  transition={PAGE_SLIDE}
                  className="flex min-h-0 flex-1 flex-col overflow-hidden"
                >
                  <Outlet />
                </m.div>
              )}
            </main>

            <Toaster
              theme={resolved}
              position="bottom-center"
              offset={72}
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
