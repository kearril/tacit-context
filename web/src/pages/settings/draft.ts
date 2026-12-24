import type { components } from "@/api/schema";

export type SettingsDocument = components["schemas"]["SettingsDocument"];
export type SettingsChanges = components["schemas"]["SettingsChanges"];
export type ClientEntry = components["schemas"]["ClientEntry"];
export type ClientPreset = components["schemas"]["ClientPreset"];
export type ModelProvider = components["schemas"]["ModelProvider"];
export type ModelRole = components["schemas"]["ModelRole"];
type ModelChange = components["schemas"]["ModelChange"];
type ModelSetting = components["schemas"]["ModelSetting"];

type KeyEdit =
  { readonly kind: "keep" } | { readonly kind: "replace"; readonly value: string } | { readonly kind: "clear" };

export interface ModelForm {
  readonly url: string;
  readonly model: string;
  readonly provider: ModelProvider;
  readonly key: KeyEdit;
  readonly queryPrefix: string;
}

export interface ClientForm {
  readonly id: string;
  readonly nameFixed: boolean;
  readonly name: string;
  readonly contextFile: string;
  readonly capture: string;
}

export interface SettingsForm {
  readonly description: string;
  readonly allowedHosts: readonly string[];
  readonly scanMinutes: string;
  readonly idleMinutes: string;
  readonly pullMinutes: string;
  readonly clients: readonly ClientForm[];
  readonly embedding: ModelForm;
  readonly decision: ModelForm;
  readonly topK: string;
  readonly abstainThreshold: string;
}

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

type MinutesKey = keyof typeof MINUTES;
const TOP_K = { min: 1, max: 16 } as const;

function modelForm(model: ModelSetting): ModelForm {
  return {
    url: model.url ?? "",
    model: model.model ?? "",
    provider: model.provider,
    key: { kind: "keep" },
    queryPrefix: model.queryPrefix ?? "",
  };
}

function normalizeQueryPrefix(value: string): string {
  return value.trim() === "" ? "" : value.replace(/\r\n?/g, "\n");
}

let addedCounter = 0;

function clientForm(client: ClientEntry, id: string): ClientForm {
  return {
    id,
    nameFixed: true,
    name: client.name,
    contextFile: client.contextFile,
    capture: (client.capture ?? []).join("\n"),
  };
}

export function formOf(doc: SettingsDocument): SettingsForm {
  return {
    description: doc.description.value ?? "",
    allowedHosts: doc.allowedHosts.value ?? [],
    scanMinutes: String(doc.scanMinutes.value),
    idleMinutes: String(doc.idleMinutes.value),
    pullMinutes: String(doc.pullMinutes.value),
    clients: (doc.clients.value ?? []).map((client) => clientForm(client, `saved-${client.name}`)),
    embedding: modelForm(doc.embedding),
    decision: modelForm(doc.decision),
    topK: String(doc.topK.value),
    abstainThreshold: String(doc.abstainThreshold.value),
  };
}

function sameList<T>(a: readonly T[], b: readonly T[], eq: (x: T, y: T) => boolean = Object.is): boolean {
  return a.length === b.length && a.every((item, i) => eq(item, b[i]));
}

function sameClient(a: ClientForm, b: ClientForm): boolean {
  const aCap = parseCapture(a.capture);
  const bCap = parseCapture(b.capture);
  return (
    a.name.trim() === b.name.trim() &&
    a.contextFile.trim() === b.contextFile.trim() &&
    ((aCap === null && bCap === null) || (aCap !== null && bCap !== null && sameList(aCap, bCap)))
  );
}

function entryOf(client: ClientForm): ClientEntry {
  const capture = parseCapture(client.capture);
  return {
    name: client.name.trim(),
    contextFile: client.contextFile.trim(),
    capture: capture === null ? null : [...capture],
  };
}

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
  const queryPrefix = normalizeQueryPrefix(form.queryPrefix);
  if (queryPrefix !== (saved.queryPrefix ?? "")) {
    change.queryPrefix = queryPrefix;
  }
  return Object.keys(change).length === 0 ? null : change;
}

export function changesOf(doc: SettingsDocument, form: SettingsForm): SettingsChanges {
  const saved = formOf(doc);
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
    const change = modelChange(doc[role], form[role]);
    if (change) {
      changes[role] = change;
    }
  }
  if (Number(form.topK) !== Number(saved.topK)) {
    changes.topK = Number(form.topK);
  }
  if (Number(form.abstainThreshold) !== Number(saved.abstainThreshold)) {
    changes.abstainThreshold = Number(form.abstainThreshold);
  }
  return changes;
}

const sameJson = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

export function rebaseForm(base: SettingsDocument, edited: SettingsForm, latest: SettingsDocument): SettingsForm {
  const before = formOf(base);
  const now = formOf(latest);
  const pick = <T>(was: T, edit: T, current: T): T => (sameJson(was, edit) ? current : edit);
  const model = (role: ModelRole): ModelForm => ({
    url: pick(before[role].url, edited[role].url, now[role].url),
    model: pick(before[role].model, edited[role].model, now[role].model),
    provider: pick(before[role].provider, edited[role].provider, now[role].provider),
    key: edited[role].key,
    queryPrefix: pick(before[role].queryPrefix, edited[role].queryPrefix, now[role].queryPrefix),
  });
  const hosts = [
    ...now.allowedHosts.filter((h) => edited.allowedHosts.includes(h) || !before.allowedHosts.includes(h)),
    ...edited.allowedHosts.filter((h) => !before.allowedHosts.includes(h) && !now.allowedHosts.includes(h)),
  ];
  const beforeClients = new Map(before.clients.map((c) => [c.id, c]));
  const editedClients = new Map(edited.clients.map((c) => [c.id, c]));
  const touched = (client: ClientForm) => {
    const was = beforeClients.get(client.id);
    return was === undefined || !sameJson(was, client);
  };
  const clients = [
    ...now.clients
      .filter((c) => !beforeClients.has(c.id) || editedClients.has(c.id))
      .map((c) => {
        const edit = editedClients.get(c.id);
        return edit && touched(edit) ? edit : c;
      }),
    ...edited.clients.filter((c) => touched(c) && !now.clients.some((item) => item.id === c.id)),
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

export type Problem =
  | { readonly kind: "required" }
  | { readonly kind: "range"; readonly min: number; readonly max: number }
  | { readonly kind: "decimalRange"; readonly min: number; readonly max: number }
  | { readonly kind: "url" }
  | { readonly kind: "clientName" }
  | { readonly kind: "duplicateName" }
  | { readonly kind: "sharedFile" }
  | { readonly kind: "server"; readonly message: string };

export type Problems = Readonly<Record<string, Problem>>;

const CLIENT_NAME = /^[a-z0-9-]{1,32}$/;
const WEB_URL = /^https?:\/\/\S+$/i;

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

  const topKText = form.topK.trim();
  const topKValue = Number(topKText);
  if (topKText === "" || !Number.isInteger(topKValue) || topKValue < TOP_K.min || topKValue > TOP_K.max) {
    problems.topK = { kind: "range", min: TOP_K.min, max: TOP_K.max };
  }

  const abstainText = form.abstainThreshold.trim();
  const abstainValue = Number(abstainText);
  if (abstainText === "" || !Number.isFinite(abstainValue) || abstainValue < 0 || abstainValue > 1) {
    problems.abstainThreshold = { kind: "decimalRange", min: 0, max: 1 };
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

const DNS_LABEL = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/i;

export function isHostName(text: string): boolean {
  if (text.length === 0 || text.length > 253) {
    return false;
  }
  const labels = text.split(".");
  // Match backend Uri.CheckHostName(...) == Dns: valid DNS labels only, and reject numeric IPv4 literals.
  if (!labels.every((label) => DNS_LABEL.test(label))) {
    return false;
  }
  if (labels.every((label) => /^\d+$/.test(label))) {
    return false;
  }
  return true;
}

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

export function newClient(preset?: ClientPreset): ClientForm {
  addedCounter += 1;
  const id = `added-${addedCounter}`;
  return preset
    ? clientForm({ name: preset.name, contextFile: preset.contextFile, capture: null }, id)
    : { id, nameFixed: false, name: "", contextFile: "", capture: "" };
}
