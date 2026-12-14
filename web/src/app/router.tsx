import { createBrowserRouter, type RouteObject } from "react-router";
import { paths, UI_BASE } from "@/lib/routes";
import { NotFoundPage } from "@/pages/NotFoundPage";
import { OverviewPage } from "@/pages/OverviewPage";
import { AppShell } from "./AppShell";

export const routes: RouteObject[] = [
  {
    element: <AppShell />,
    HydrateFallback: () => null,
    children: [
      { index: true, element: <OverviewPage /> },
      {
        path: paths.persona.slice(1),
        lazy: async () => ({ Component: (await import("@/pages/PersonaPage")).PersonaPage }),
      },
      {
        path: `${paths.workstreams.slice(1)}/:name?`,
        lazy: async () => ({ Component: (await import("@/pages/WorkstreamsPage")).WorkstreamsPage }),
      },
      {
        path: `${paths.pages.slice(1)}/:slug?`,
        lazy: async () => ({ Component: (await import("@/pages/PagesPage")).PagesPage }),
      },
      {
        path: `${paths.raw.slice(1)}/*`,
        lazy: async () => ({ Component: (await import("@/pages/RawPage")).RawPage }),
      },
      {
        path: `${paths.settings.slice(1)}/*`,
        lazy: async () => ({ Component: (await import("@/pages/settings/SettingsPage")).SettingsPage }),
      },
      {
        path: paths.about.slice(1),
        lazy: async () => ({ Component: (await import("@/pages/AboutPage")).AboutPage }),
      },
      { path: "*", element: <NotFoundPage /> },
    ],
  },
];

export const router = createBrowserRouter(routes, { basename: UI_BASE });
