import { Activity, BookOpen, FileText, Info, Layers, MessageSquareText, Settings, UserRound } from "lucide-react";
import { NavLink, Outlet } from "react-router";
import { useStatus, useTodayWarnings } from "@/api/queries";
import { ThemeToggle } from "@/components/ThemeToggle";
import { TooltipProvider } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { paths } from "@/lib/routes";
import { cn } from "@/lib/utils";

const MAIN_NAV = [
  { to: paths.overview, label: copy.nav.overview, icon: Activity, end: true },
  { to: paths.persona, label: copy.nav.persona, icon: UserRound, end: false },
  { to: paths.workstreams, label: copy.nav.workstreams, icon: Layers, end: false },
  { to: paths.pages, label: copy.nav.pages, icon: FileText, end: false },
  { to: paths.raw, label: copy.nav.raw, icon: MessageSquareText, end: false },
  { to: paths.settings, label: copy.nav.settings, icon: Settings, end: false },
] as const;

export function AppShell() {
  const status = useStatus();
  const warnings = useTodayWarnings();
  const warningCount = warnings.data?.count ?? 0;

  return (
    <TooltipProvider delay={350}>
      <div className="flex h-dvh w-full overflow-hidden bg-background text-foreground">
        <a
          href="#content"
          className="sr-only z-50 rounded-md bg-primary px-3 py-1.5 text-xs font-medium text-primary-foreground focus:not-sr-only focus:fixed focus:top-3 focus:left-3"
        >
          {copy.skipToContent}
        </a>
        <aside className="flex w-56 shrink-0 flex-col border-r border-sidebar-border bg-sidebar">
          <div className="flex h-14 items-center px-4">
            <NavLink to={paths.overview} className="flex items-center gap-2.5 text-sidebar-foreground no-underline">
              <span className="flex size-7 shrink-0 items-center justify-center rounded-lg bg-primary text-primary-foreground">
                <BookOpen className="size-4" aria-hidden="true" />
              </span>
              <span className="text-[15px] font-semibold tracking-[-0.02em]">{copy.brand}</span>
            </NavLink>
          </div>

          <nav aria-label={copy.nav.label} className="flex flex-1 flex-col gap-0.5 overflow-y-auto px-2.5 py-2">
            {MAIN_NAV.map(({ to, label, icon: Icon, end }) => (
              <NavLink
                key={to}
                to={to}
                end={end}
                className={({ isActive }) =>
                  cn(
                    "flex h-9 items-center gap-2.5 rounded-md px-2.5 text-[13.5px] transition-colors duration-100 select-none",
                    isActive
                      ? "bg-sidebar-accent font-medium text-sidebar-accent-foreground"
                      : "text-sidebar-foreground/75 hover:bg-sidebar-accent/55 hover:text-sidebar-foreground",
                  )
                }
              >
                <Icon className="size-4 shrink-0 opacity-80" aria-hidden="true" />
                <span className="flex-1 truncate">{label}</span>
                {to === paths.settings && warningCount > 0 && (
                  <span
                    aria-label={copy.nav.todayWarningsAria(warningCount)}
                    className="inline-flex h-4.5 min-w-4.5 items-center justify-center rounded-full bg-status-warn/15 px-1.5 font-mono text-[11px] font-medium text-status-warn tabular-nums"
                  >
                    {warningCount}
                  </span>
                )}
              </NavLink>
            ))}
          </nav>

          <div className="flex flex-col gap-2.5 border-t border-sidebar-border px-2.5 py-3">
            <NavLink
              to={paths.about}
              className={({ isActive }) =>
                cn(
                  "flex h-8.5 items-center gap-2.5 rounded-md px-2.5 text-[13px] transition-colors duration-100 select-none",
                  isActive
                    ? "bg-sidebar-accent font-medium text-sidebar-accent-foreground"
                    : "text-sidebar-foreground/70 hover:bg-sidebar-accent/55 hover:text-sidebar-foreground",
                )
              }
            >
              <Info className="size-3.5 shrink-0 opacity-80" aria-hidden="true" />
              <span className="shrink-0">{copy.nav.about}</span>
              {status.data?.version && (
                <span className="ml-auto truncate font-mono text-[11px] text-muted-foreground tabular-nums">
                  v{status.data.version}
                </span>
              )}
            </NavLink>
            <ThemeToggle />
          </div>
        </aside>

        <main id="content" className="flex min-w-0 flex-1 flex-col overflow-hidden bg-background">
          <Outlet />
        </main>
      </div>
    </TooltipProvider>
  );
}
