import type { components } from "../../api/schema";

// The settings page's form: the settings as the page edits them, what differs from what config.yaml holds, and the
// problems the page can find before the service checks the rest.

export type SettingsDocument = components["schemas"]["SettingsDocument"];
export type SettingsChanges = components["schemas"]["SettingsChanges"];
export type ClientEntry = components["schemas"]["ClientEntry"];
export type ClientPreset = components["schemas"]["ClientPreset"];
export type ModelProvider = components["schemas"]["ModelProvider"];
export type ModelRole = components["schemas"]["ModelRole"];
type ModelChange = components["schemas"]["ModelChange"];
type ModelSetting = components["schemas"]["ModelSetting"];

/** What becomes of a model's API key on save: kept as it is, replaced by one typed in, or dropped from config.yaml. */
export type KeyEdit =
  { readonly kind: "keep" } | { readonly kind: "replace"; readonly value: string } | { readonly kind: "clear" };

export interface ModelForm {
  readonly url: string;
  readonly model: string;
  readonly provider: ModelProvider;
  readonly key: KeyEdit;
}

/**
 * A client as the form holds it: every path as typed, an empty one meaning none. `id` tells rows apart while edited;
 * `nameFixed` is set for a client saved or taken from a preset, whose name raw/ folders and rules already use.
 */
export interface ClientForm {
  readonly id: string;
  readonly nameFixed: boolean;
  readonly name: string;
  readonly contextFile: string;
  readonly sessionsDir: string;
  /** Multiline capture plugin command (one argument per line; empty means not captured). */
  readonly capture: string;
}

export interface SettingsForm {
  readonly description: string;
  readonly allowedHosts: readonly string[];
  // Minutes as typed, so a field can be empty or half-typed while it is edited.
  readonly scanMinutes: string;
  readonly idleMinutes: string;
  readonly pullMinutes: string;
  readonly clients: readonly ClientForm[];
  readonly embedding: ModelForm;
  readonly decision: ModelForm;
  readonly topK: number;
  readonly abstainThreshold: number;
}

/** Parses a multiline capture textarea (one argument per line, ignoring blank lines) into null or string[]. */
export function parseCapture(text: string): readonly string[] | null {
  const args = text
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line !== "");
  return args.length === 0 ? null : args;
}

const MINUTES = {
  scanMinutes: { min: 0, max: 1440 },
  idleMinutes: { min: 1, max: 1440 },
  pullMinutes: { min: 0, max: 1440 },
} as const;

export type MinutesKey = keyof typeof MINUTES;

export const TOP_K = { min: 1, max: 16 } as const;

function modelForm(model: ModelSetting): ModelForm {
  return { url: model.url ?? "", model: model.model ?? "", provider: model.provider, key: { kind: "keep" } };
}

let added = 0;

function clientForm(client: ClientEntry, id: string): ClientForm {
  return {
    id,
    nameFixed: true,
    name: client.name,
    contextFile: client.contextFile,
    sessionsDir: client.sessionsDir ?? "",
    capture: (client.capture ?? []).join("\n"),
  };
}

export function formOf(document: SettingsDocument): SettingsForm {
  return {
    description: document.description.value ?? "",
    allowedHosts: document.allowedHosts.value ?? [],
    scanMinutes: String(document.scanMinutes.value),
    idleMinutes: String(document.idleMinutes.value),
    pullMinutes: String(document.pullMinutes.value),
    clients: (document.clients.value ?? []).map((client) => clientForm(client, `saved-${client.name}`)),
    embedding: modelForm(document.embedding),
    decision: modelForm(document.decision),
    topK: document.topK.value,
    abstainThreshold: document.abstainThreshold.value,
  };
}

function sameList<T>(a: readonly T[], b: readonly T[], same: (x: T, y: T) => boolean = Object.is): boolean {
  return a.length === b.length && a.every((item, i) => same(item, b[i] as T));
}

function sameClient(a: ClientForm, b: ClientForm): boolean {
  const aCap = parseCapture(a.capture);
  const bCap = parseCapture(b.capture);
  return (
    a.name.trim() === b.name.trim() &&
    a.contextFile.trim() === b.contextFile.trim() &&
    a.sessionsDir.trim() === b.sessionsDir.trim() &&
    ((aCap === null && bCap === null) || (aCap !== null && bCap !== null && sameList(aCap, bCap)))
  );
}

function entryOf(client: ClientForm): ClientEntry {
  const sessionsDir = client.sessionsDir.trim();
  const capture = parseCapture(client.capture);
  return {
    name: client.name.trim(),
    contextFile: client.contextFile.trim(),
    sessionsDir: sessionsDir === "" ? null : sessionsDir,
    capture: capture === null ? null : [...capture],
  };
}

/** The change to one model, field by field, or null when it is as config.yaml holds it. */
function modelChange(saved: ModelSetting, form: ModelForm): ModelChange | null {
  const url = form.url.trim();
  const model = form.model.trim();
  if (url === "" && model === "") {
    return saved.url === null && saved.model === null ? null : { remove: true };
  }
  const change: ModelChange = {};
  if (url !== (saved.url ?? "")) {
    change.url = url;
  }
  if (model !== (saved.model ?? "")) {
    change.model = model;
  }
  if (form.provider !== saved.provider) {
    change.provider = form.provider;
  }
  if (form.key.kind === "replace" && form.key.value.trim() !== "") {
    change.apiKey = form.key.value.trim();
  } else if (form.key.kind === "clear") {
    change.clearApiKey = true;
  }
  return Object.keys(change).length === 0 ? null : change;
}

/** What the form changes, each setting left out when it is as config.yaml holds it. */
export function changesOf(document: SettingsDocument, form: SettingsForm): SettingsChanges {
  const saved = formOf(document);
  const changes: SettingsChanges = {};
  if (form.description.trim() !== saved.description) {
    changes.description = form.description.trim();
  }
  if (!sameList(form.allowedHosts, saved.allowedHosts)) {
    changes.allowedHosts = [...form.allowedHosts];
  }
  for (const key of Object.keys(MINUTES) as MinutesKey[]) {
    if (Number(form[key]) !== Number(saved[key])) {
      changes[key] = Number(form[key]);
    }
  }
  if (!sameList(form.clients, saved.clients, sameClient)) {
    changes.clients = form.clients.map(entryOf);
  }
  for (const role of ["embedding", "decision"] as const) {
    const change = modelChange(document[role], form[role]);
    if (change) {
      changes[role] = change;
    }
  }
  if (form.topK !== saved.topK) {
    changes.topK = form.topK;
  }
  if (form.abstainThreshold !== saved.abstainThreshold) {
    changes.abstainThreshold = form.abstainThreshold;
  }
  return changes;
}

const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/**
 * Edits made on an earlier read of config.yaml, carried onto a newer one: what the edits changed keeps its edited
 * value, everything else takes what config.yaml holds now, so reading it again does not undo changes made elsewhere.
 */
export function rebase(base: SettingsDocument, edited: SettingsForm, latest: SettingsDocument): SettingsForm {
  const before = formOf(base);
  const now = formOf(latest);
  const pick = <T>(was: T, edit: T, current: T): T => (same(was, edit) ? current : edit);
  const model = (role: ModelRole): ModelForm => ({
    url: pick(before[role].url, edited[role].url, now[role].url),
    model: pick(before[role].model, edited[role].model, now[role].model),
    provider: pick(before[role].provider, edited[role].provider, now[role].provider),
    key: edited[role].key,
  });
  // Lists merge item by item: what the edits added or removed, applied to the list as it is now.
  const hosts = [
    ...now.allowedHosts.filter((host) => edited.allowedHosts.includes(host) || !before.allowedHosts.includes(host)),
    ...edited.allowedHosts.filter((host) => !before.allowedHosts.includes(host) && !now.allowedHosts.includes(host)),
  ];
  const beforeClients = new Map(before.clients.map((client) => [client.id, client]));
  const editedClients = new Map(edited.clients.map((client) => [client.id, client]));
  const touched = (client: ClientForm) => {
    const was = beforeClients.get(client.id);
    return was === undefined || !same(was, client);
  };
  const clients = [
    ...now.clients
      .filter((client) => !beforeClients.has(client.id) || editedClients.has(client.id))
      .map((client) => {
        const edit = editedClients.get(client.id);
        return edit && touched(edit) ? edit : client;
      }),
    ...edited.clients.filter((client) => touched(client) && !now.clients.some((item) => item.id === client.id)),
  ];
  return {
    description: pick(before.description, edited.description, now.description),
    allowedHosts: hosts,
    scanMinutes: pick(before.scanMinutes, edited.scanMinutes, now.scanMinutes),
    idleMinutes: pick(before.idleMinutes, edited.idleMinutes, now.idleMinutes),
    pullMinutes: pick(before.pullMinutes, edited.pullMinutes, now.pullMinutes),
    clients,
    embedding: model("embedding"),
    decision: model("decision"),
    topK: pick(before.topK, edited.topK, now.topK),
    abstainThreshold: pick(before.abstainThreshold, edited.abstainThreshold, now.abstainThreshold),
  };
}

/** How many things a save would change: each setting once, and each field of a model on its own. */
export function changeCount(changes: SettingsChanges): number {
  let count = 0;
  for (const [key, value] of Object.entries(changes)) {
    if (key === "embedding" || key === "decision") {
      const change = value as ModelChange;
      count += change.remove ? 1 : Object.keys(change).length;
    } else {
      count += 1;
    }
  }
  return count;
}

/** A problem with a field, by its path in the form, such as `clients[2].capture` or `embedding.url`. */
export type Problems = Readonly<Record<string, Problem>>;

export type Problem =
  | { readonly kind: "required" }
  | { readonly kind: "range"; readonly min: number; readonly max: number }
  | { readonly kind: "url" }
  | { readonly kind: "clientName" }
  | { readonly kind: "duplicateName" }
  | { readonly kind: "sharedFile" }
  | { readonly kind: "server"; readonly message: string };

const CLIENT_NAME = /^[a-z0-9-]{1,32}$/;
const WEB_URL = /^https?:\/\/\S+$/i;

/** The problems the page finds itself: what is missing, out of range or clashing. The service checks the rest on save. */
export function problemsOf(form: SettingsForm): Problems {
  const problems: Record<string, Problem> = {};
  for (const key of Object.keys(MINUTES) as MinutesKey[]) {
    const { min, max } = MINUTES[key];
    const text = form[key].trim();
    const value = Number(text);
    if (text === "" || !Number.isInteger(value) || value < min || value > max) {
      problems[key] = { kind: "range", min, max };
    }
  }

  for (const role of ["embedding", "decision"] as const) {
    const url = form[role].url.trim();
    const model = form[role].model.trim();
    if (url === "" && model === "") {
      continue;
    }
    if (url === "") {
      problems[`${role}.url`] = { kind: "required" };
    } else if (!WEB_URL.test(url)) {
      problems[`${role}.url`] = { kind: "url" };
    }
    if (model === "") {
      problems[`${role}.model`] = { kind: "required" };
    }
  }

  const names = new Map<string, number>();
  const files = new Map<string, number>();
  form.clients.forEach((client, i) => {
    const path = `clients[${i}]`;
    const name = client.name.trim();
    const file = client.contextFile.trim();
    if (name === "") {
      problems[`${path}.name`] = { kind: "required" };
    } else if (!CLIENT_NAME.test(name)) {
      problems[`${path}.name`] = { kind: "clientName" };
    } else if (names.has(name)) {
      problems[`${path}.name`] = { kind: "duplicateName" };
    } else {
      names.set(name, i);
    }
    // Context files are told apart regardless of case, as on macOS and Windows.
    const fileKey = file.toLowerCase();
    if (file === "") {
      problems[`${path}.contextFile`] = { kind: "required" };
    } else if (files.has(fileKey)) {
      problems[`${path}.contextFile`] = { kind: "sharedFile" };
    } else {
      files.set(fileKey, i);
    }
  });
  return problems;
}

/** Whether a host name may go into allowedHosts: a bare DNS name, without a scheme, a port or a path. */
export function isHostName(text: string): boolean {
  return /^(?!-)[a-z0-9-]+(\.[a-z0-9-]+)*$/i.test(text) && !text.endsWith("-");
}

// Where config.yaml keeps each setting the page edits; the service names problems by these paths.
const FILE_PATHS: readonly (readonly [RegExp, string])[] = [
  [/^machine\.description$/, "description"],
  [/^server\.allowedHosts(\[\d+\])?$/, "allowedHosts"],
  [/^raw\.(scanMinutes|idleMinutes)$/, "$1"],
  [/^sync\.pullMinutes$/, "pullMinutes"],
  [/^retrieval\.(topK|abstainThreshold)$/, "$1"],
  [/^models\.(embedding|decision)(\.\w+)?$/, "$1$2"],
  [/^(clients\[\d+\]\.capture)\[\d+\]$/, "$1"],
  [/^(clients(\[\d+\](\.\w+)?)?)$/, "$1"],
];

/**
 * The problems in a save the service refused because config.yaml would not load: each one placed on its field when its
 * path names one, the rest returned as they are.
 */
export function serverProblems(message: string): { readonly fields: Problems; readonly other: readonly string[] } {
  const fields: Record<string, Problem> = {};
  const other: string[] = [];
  const lines = message.split("\n").filter((line) => line.startsWith("- "));
  for (const line of lines.length === 0 ? [message] : lines.map((line) => line.slice(2))) {
    const colon = line.indexOf(": ");
    const path = colon < 0 ? "" : line.slice(0, colon);
    const rule = FILE_PATHS.find(([pattern]) => pattern.test(path));
    if (rule) {
      fields[path.replace(rule[0], rule[1])] = { kind: "server", message: line.slice(colon + 2) };
    } else {
      other.push(line);
    }
  }
  return { fields, other };
}

/** A new client from a preset, or an empty one to fill in. */
export function newClient(preset?: ClientPreset): ClientForm {
  added += 1;
  const id = `added-${added}`;
  return preset
    ? clientForm(
        { name: preset.name, contextFile: preset.contextFile, sessionsDir: preset.sessionsDir, capture: null },
        id,
      )
    : { id, nameFixed: false, name: "", contextFile: "", sessionsDir: "", capture: "" };
}
