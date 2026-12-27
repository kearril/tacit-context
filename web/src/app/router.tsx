import { createBrowserRouter, type RouteObject } from "react-router";
import { paths, UI_BASE } from "@/lib/routes";
import { AppShell } from "./AppShell";
import { notFoundLoader, routeLoaders } from "./route-loaders";

export const routes: RouteObject[] = [
  {
    element: <AppShell />,
    HydrateFallback: () => null,
    children: [
      { index: true, lazy: routeLoaders[paths.overview] },
      { path: paths.persona.slice(1), lazy: routeLoaders[paths.persona] },
      { path: `${paths.workstreams.slice(1)}/:name?`, lazy: routeLoaders[paths.workstreams] },
      { path: `${paths.pages.slice(1)}/:slug?`, lazy: routeLoaders[paths.pages] },
      { path: `${paths.raw.slice(1)}/*`, lazy: routeLoaders[paths.raw] },
      { path: paths.settings.slice(1), lazy: routeLoaders[paths.settings] },
      { path: "*", lazy: notFoundLoader },
    ],
  },
];

export const router = createBrowserRouter(routes, { basename: UI_BASE });
