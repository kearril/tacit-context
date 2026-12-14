export const UI_BASE = "/ui";

export const PROJECT_URL = "https://github.com/kearril/tacit-context";

export const paths = {
  overview: "/",
  persona: "/persona",
  workstreams: "/workstreams",
  pages: "/pages",
  raw: "/raw",
  settings: "/settings",
  logs: "/settings/logs",
  about: "/settings/about",
} as const;

export function workstreamPath(name: string): string {
  return `${paths.workstreams}/${encodeURIComponent(name)}`;
}

export function pagePath(slug: string): string {
  return `${paths.pages}/${encodeURIComponent(slug)}`;
}

export function rawSessionPath(id: string): string {
  return `${paths.raw}/${id.split("/").map(encodeURIComponent).join("/")}`;
}
