import { paths } from "@/lib/routes";

export const routeLoaders = {
  [paths.overview]: () => import("@/pages/OverviewPage").then((m) => ({ Component: m.OverviewPage })),
  [paths.persona]: () => import("@/pages/PersonaPage").then((m) => ({ Component: m.PersonaPage })),
  [paths.workstreams]: () => import("@/pages/WorkstreamsPage").then((m) => ({ Component: m.WorkstreamsPage })),
  [paths.pages]: () => import("@/pages/PagesPage").then((m) => ({ Component: m.PagesPage })),
  [paths.raw]: () => import("@/pages/RawPage").then((m) => ({ Component: m.RawPage })),
  [paths.settings]: () => import("@/pages/settings/SettingsPage").then((m) => ({ Component: m.SettingsPage })),
} as const;

export type PreloadablePath = keyof typeof routeLoaders;

export const notFoundLoader = () => import("@/pages/NotFoundPage").then((m) => ({ Component: m.NotFoundPage }));

const prefetched = new Set<PreloadablePath>();

export function preloadRoute(to: PreloadablePath): void {
  if (prefetched.has(to)) return;
  prefetched.add(to);
  void routeLoaders[to]().catch(() => {
    prefetched.delete(to);
  });
}

const PRELOADABLE_PATHS: readonly PreloadablePath[] = [
  paths.overview,
  paths.persona,
  paths.workstreams,
  paths.pages,
  paths.raw,
  paths.settings,
];

export function preloadAllRoutes(): void {
  for (const to of PRELOADABLE_PATHS) {
    preloadRoute(to);
  }
}
