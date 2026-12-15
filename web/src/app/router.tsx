import { createBrowserRouter, type RouteObject } from "react-router";
import { paths, UI_BASE } from "@/lib/routes";
import { NotFoundPage } from "@/pages/NotFoundPage";
import { PagesPage } from "@/pages/PagesPage";
import { PersonaPage } from "@/pages/PersonaPage";
import { RawPage } from "@/pages/RawPage";
import { SettingsPage } from "@/pages/settings/SettingsPage";
import { WorkstreamsPage } from "@/pages/WorkstreamsPage";
import { AppShell } from "./AppShell";

export const routes: RouteObject[] = [
  {
    element: <AppShell />,
    children: [
      // OverviewPage is kept alive inside AppShell so switching routes never tears down its WebGL starfield.
      { index: true, element: null },
      { path: paths.persona.slice(1), element: <PersonaPage /> },
      { path: `${paths.workstreams.slice(1)}/:name?`, element: <WorkstreamsPage /> },
      { path: `${paths.pages.slice(1)}/:slug?`, element: <PagesPage /> },
      { path: `${paths.raw.slice(1)}/*`, element: <RawPage /> },
      { path: `${paths.settings.slice(1)}/*`, element: <SettingsPage /> },
      { path: "*", element: <NotFoundPage /> },
    ],
  },
];

export const router = createBrowserRouter(routes, { basename: UI_BASE });
