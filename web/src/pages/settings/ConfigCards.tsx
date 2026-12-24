import { useMutation } from "@tanstack/react-query";
import { ArrowLeft, CheckCircle2, Info, Plus, Terminal, Trash2, X, Zap } from "lucide-react";
import { type FormEvent, useState } from "react";
import { api, call } from "@/api/client";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
import { StatusDot } from "@/components/StatusIndicator";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Field, FieldDescription, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectGroup, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Spinner } from "@/components/ui/spinner";
import { Textarea } from "@/components/ui/textarea";
import { TooltipHint } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { cn } from "@/lib/utils";
import {
  type ClientForm,
  isHostName,
  type ModelForm,
  type ModelRole,
  newClient,
  parseCapture,
  type Problem,
  type Problems,
  problemsOf,
  type SettingsDocument,
  type SettingsForm,
} from "./draft";

const f = copy.settings.fields;
const s = copy.settings.sections;

function problemMessage(problem: Problem | undefined): string | null {
  if (!problem) {
    return null;
  }
  switch (problem.kind) {
    case "required":
      return copy.settings.problems.required;
    case "range":
      return copy.settings.problems.range(problem.min, problem.max);
    case "decimalRange":
      return copy.settings.problems.decimalRange(problem.min, problem.max);
    case "url":
      return copy.settings.problems.url;
    case "clientName":
      return copy.settings.problems.clientName;
    case "duplicateName":
      return copy.settings.problems.duplicateName;
    case "sharedFile":
      return copy.settings.problems.sharedFile;
    case "server":
      return problem.message;
  }
}

type ProbeResult = components["schemas"]["ProbeResult"];

function CardHeader({ title, action }: { readonly title: string; readonly action?: React.ReactNode }) {
  return (
    <div className="flex flex-wrap items-center justify-between gap-3">
      <h2 className="text-[15.5px] font-semibold tracking-[-0.015em] text-foreground">{title}</h2>
      {action && <div className="shrink-0">{action}</div>}
    </div>
  );
}

function ModelBlock({
  role,
  title,
  setting,
  value,
  problems,
  onChange,
}: {
  readonly role: ModelRole;
  readonly title: string;
  readonly setting: SettingsDocument["embedding"];
  readonly value: ModelForm;
  readonly problems: Problems;
  readonly onChange: (next: ModelForm) => void;
}) {
  const probeKey = JSON.stringify([role, value.url.trim(), value.model.trim(), value.provider, value.key]);
  const [probeState, setProbeState] = useState<{
    readonly key: string;
    readonly result: ProbeResult | null;
    readonly error: string | null;
  } | null>(null);

  const probe = useMutation({
    mutationFn: (snapshotKey: string) =>
      call(
        api.POST("/api/probe", {
          body: {
            role,
            url: value.url.trim(),
            model: value.model.trim(),
            provider: value.provider,
            apiKey: value.key.kind === "replace" ? value.key.value.trim() : null,
            clearApiKey: value.key.kind === "clear",
          },
        }),
      ).then((res) => ({ snapshotKey, result: res.results[0] ?? null })),
    onSuccess: ({ snapshotKey, result }) => {
      setProbeState({ key: snapshotKey, result, error: null });
    },
    onError: (err, snapshotKey) => {
      setProbeState({ key: snapshotKey, result: null, error: err instanceof Error ? err.message : String(err) });
    },
  });

  const activeProbe = probeState?.key === probeKey ? probeState : null;
  const probeResult = activeProbe?.result ?? null;
  const probeError = activeProbe?.error ?? null;

  const urlErr = problemMessage(problems[`${role}.url`]);
  const modelErr = problemMessage(problems[`${role}.model`]);
  const keyErr = problemMessage(problems[`${role}.apiKey`]);
  const queryPrefixErr = problemMessage(problems[`${role}.queryPrefix`]);
  const keyFromEnv = setting.apiKey.source === "environment";
  const hasSavedKey = setting.apiKey.source === "configFile";
  const configured = value.url.trim() !== "" && value.model.trim() !== "";
  const canProbe = configured && !urlErr && !modelErr;
  const statusTone =
    probeError || (probeResult && probeResult.outcome !== "succeeded") || urlErr || modelErr || keyErr || queryPrefixErr
      ? "error"
      : configured
        ? "ok"
        : "muted";

  return (
    <div className="flex flex-col gap-3.5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <StatusDot tone={statusTone} size="sm" />
          <h3 className="text-[13.5px] font-semibold text-foreground">{title}</h3>
        </div>
        <Button
          type="button"
          variant="outline"
          size="xs"
          className="pressable rounded-full px-3"
          disabled={!canProbe || probe.isPending}
          onClick={() => probe.mutate(probeKey)}
        >
          {probe.isPending ? <Spinner data-icon="inline-start" /> : <Zap data-icon="inline-start" />}
          {probe.isPending ? f.probing : f.probe}
        </Button>
      </div>

      <FieldGroup className="gap-3">
        {role === "decision" && (
          <Field>
            <FieldLabel>{f.provider}</FieldLabel>
            <div>
              <Select
                value={value.provider}
                onValueChange={(next) => {
                  if (next) {
                    onChange({ ...value, provider: next });
                  }
                }}
              >
                <SelectTrigger size="sm" aria-label={`${title} ${f.provider}`} className="w-fit min-w-40">
                  <SelectValue>{f.providers[value.provider] ?? value.provider}</SelectValue>
                </SelectTrigger>
                <SelectContent>
                  <SelectGroup>
                    <SelectItem value="generic">{f.providers.generic}</SelectItem>
                    <SelectItem value="cloudflare">{f.providers.cloudflare}</SelectItem>
                  </SelectGroup>
                </SelectContent>
              </Select>
            </div>
          </Field>
        )}

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field data-invalid={urlErr ? true : undefined}>
            <FieldLabel htmlFor={`${role}-url`}>{f.url}</FieldLabel>
            <Input
              id={`${role}-url`}
              type="url"
              spellCheck={false}
              autoComplete="off"
              value={value.url}
              placeholder="http://127.0.0.1:8000/v1"
              aria-invalid={urlErr ? true : undefined}
              onChange={(e) => onChange({ ...value, url: e.target.value })}
            />
            {urlErr && <FieldError>{urlErr}</FieldError>}
          </Field>

          <Field data-invalid={modelErr ? true : undefined}>
            <FieldLabel htmlFor={`${role}-model`}>{f.model}</FieldLabel>
            <Input
              id={`${role}-model`}
              spellCheck={false}
              autoComplete="off"
              value={value.model}
              placeholder={role === "embedding" ? "bge-m3" : "jev-latest"}
              aria-invalid={modelErr ? true : undefined}
              onChange={(e) => onChange({ ...value, model: e.target.value })}
            />
            {modelErr && <FieldError>{modelErr}</FieldError>}
          </Field>
        </div>

        <Field data-disabled={keyFromEnv ? true : undefined} data-invalid={keyErr ? true : undefined}>
          <div className="flex items-center justify-between gap-2">
            <FieldLabel htmlFor={`${role}-key`}>{f.apiKey}</FieldLabel>
            {hasSavedKey && !keyFromEnv && (
              <Button
                type="button"
                variant="ghost"
                size="xs"
                className="rounded-full"
                onClick={() =>
                  onChange({
                    ...value,
                    key: value.key.kind === "clear" ? { kind: "keep" } : { kind: "clear" },
                  })
                }
              >
                {value.key.kind === "clear" ? f.undoClearKey : f.clearKey}
              </Button>
            )}
          </div>
          <Input
            id={`${role}-key`}
            type="password"
            disabled={keyFromEnv || value.key.kind === "clear"}
            value={value.key.kind === "replace" ? value.key.value : ""}
            aria-invalid={keyErr ? true : undefined}
            placeholder={
              keyFromEnv
                ? f.apiKeyEnv
                : value.key.kind === "clear"
                  ? f.apiKeyClearing
                  : hasSavedKey
                    ? f.apiKeyConfigured
                    : f.apiKeyEmpty
            }
            onChange={(e) => {
              const next = e.target.value;
              onChange({ ...value, key: next === "" ? { kind: "keep" } : { kind: "replace", value: next } });
            }}
          />
          {keyFromEnv && (
            <FieldDescription>
              {f.envLocked} ({setting.apiKey.variable})
            </FieldDescription>
          )}
          {keyErr && <FieldError>{keyErr}</FieldError>}
        </Field>

        {role === "embedding" && (
          <Field data-invalid={queryPrefixErr ? true : undefined}>
            <div className="flex items-center gap-1.5">
              <FieldLabel htmlFor="embedding-queryPrefix">{f.queryPrefix}</FieldLabel>
              <TooltipHint content={f.queryPrefixHint} side="top">
                <button
                  type="button"
                  aria-label={f.queryPrefixHint}
                  className="inline-flex items-center rounded-full text-muted-foreground/75 transition-colors hover:text-foreground focus-visible:text-foreground focus-visible:outline-2 focus-visible:outline-ring"
                >
                  <Info className="size-3.5" aria-hidden="true" />
                </button>
              </TooltipHint>
            </div>
            <Textarea
              id="embedding-queryPrefix"
              rows={1}
              spellCheck={false}
              autoComplete="off"
              className="min-h-[34px] py-1.5 leading-[22px]"
              viewportClassName="max-h-40"
              value={value.queryPrefix}
              placeholder={f.queryPrefixPlaceholder}
              aria-invalid={queryPrefixErr ? true : undefined}
              onChange={(e) => onChange({ ...value, queryPrefix: e.target.value })}
            />
            {queryPrefixErr && <FieldError>{queryPrefixErr}</FieldError>}
          </Field>
        )}
      </FieldGroup>

      {probeResult && (
        <p
          className={
            probeResult.outcome === "succeeded"
              ? "flex items-center gap-1.5 text-xs text-status-ok"
              : "text-xs text-status-error"
          }
        >
          {probeResult.outcome === "succeeded" ? (
            <>
              <CheckCircle2 className="size-3.5 shrink-0" aria-hidden="true" />
              <span>{f.probeOk(probeResult.model, probeResult.elapsedMilliseconds ?? 0)}</span>
            </>
          ) : (
            <span>
              {f.probeFail(
                [
                  probeResult.failure,
                  probeResult.statusCode ? `HTTP ${probeResult.statusCode}` : null,
                  probeResult.responseBody,
                ]
                  .filter(Boolean)
                  .join(" · "),
              )}
            </span>
          )}
        </p>
      )}
      {probeError && <p className="text-xs text-status-error">{f.probeFail(probeError)}</p>}
    </div>
  );
}

export function ModelsCard({
  document: doc,
  form,
  problems,
  onChange,
}: {
  readonly document: SettingsDocument;
  readonly form: SettingsForm;
  readonly problems: Problems;
  readonly onChange: (next: SettingsForm) => void;
}) {
  return (
    <section className="jade-glass flex flex-col gap-6 rounded-[26px] p-6">
      <CardHeader title={s.models} />
      <ModelBlock
        role="embedding"
        title={f.embeddingTitle}
        setting={doc.embedding}
        value={form.embedding}
        problems={problems}
        onChange={(embedding) => onChange({ ...form, embedding })}
      />
      <ModelBlock
        role="decision"
        title={f.decisionTitle}
        setting={doc.decision}
        value={form.decision}
        problems={problems}
        onChange={(decision) => onChange({ ...form, decision })}
      />
    </section>
  );
}

export function IdentityCard({
  document: doc,
  form,
  problems,
  onChange,
}: {
  readonly document: SettingsDocument;
  readonly form: SettingsForm;
  readonly problems: Problems;
  readonly onChange: (next: SettingsForm) => void;
}) {
  const [hostDraft, setHostDraft] = useState("");
  const [hostError, setHostError] = useState<string | null>(null);

  function addHost() {
    const trimmed = hostDraft.trim();
    if (!trimmed) {
      return;
    }
    if (!isHostName(trimmed)) {
      setHostError(copy.settings.problems.invalidHost);
      return;
    }
    const normalized = trimmed.toLowerCase();
    if (!form.allowedHosts.some((h) => h.toLowerCase() === normalized)) {
      onChange({ ...form, allowedHosts: [...form.allowedHosts, normalized] });
    }
    setHostDraft("");
    setHostError(null);
  }

  return (
    <section className="jade-glass flex flex-col gap-4 rounded-[26px] p-6">
      <CardHeader title={s.identity} />

      <dl className="grid grid-cols-2 gap-3 rounded-2xl bg-surface/65 px-4 py-2.5 text-xs">
        <div className="flex min-w-0 flex-col gap-0.5">
          <dt className="text-[11px] text-muted-foreground">{f.machineName}</dt>
          <dd className="truncate font-mono text-[13px] font-medium text-foreground">{doc.machineName.value}</dd>
        </div>
        <div className="flex min-w-0 flex-col gap-0.5">
          <dt className="text-[11px] text-muted-foreground">{f.port}</dt>
          <dd className="font-mono text-[13px] font-medium text-foreground tabular-nums">{doc.port.value}</dd>
        </div>
      </dl>

      <FieldGroup className="gap-3.5">
        <Field data-invalid={problems.description ? true : undefined}>
          <FieldLabel htmlFor="machine-desc">{f.description}</FieldLabel>
          <Input
            id="machine-desc"
            value={form.description}
            placeholder={f.descriptionPlaceholder}
            aria-invalid={problems.description ? true : undefined}
            onChange={(e) => onChange({ ...form, description: e.target.value })}
          />
          {problems.description && <FieldError>{problemMessage(problems.description)}</FieldError>}
        </Field>

        <Field data-invalid={problems.allowedHosts || hostError ? true : undefined}>
          <FieldLabel htmlFor="allowed-hosts-input">{f.allowedHosts}</FieldLabel>
          <div className="flex gap-2">
            <Input
              id="allowed-hosts-input"
              spellCheck={false}
              autoComplete="off"
              value={hostDraft}
              placeholder={f.allowedHostsPlaceholder}
              onChange={(e) => {
                setHostDraft(e.target.value);
                setHostError(null);
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter") {
                  e.preventDefault();
                  addHost();
                }
              }}
            />
            <Button
              type="button"
              variant="outline"
              size="default"
              className="pressable h-9 shrink-0 rounded-full px-4"
              onClick={addHost}
            >
              {f.addHost}
            </Button>
          </div>
          {form.allowedHosts.length > 0 && (
            <div className="flex flex-wrap gap-1.5 pt-1">
              {form.allowedHosts.map((host) => (
                <span
                  key={host}
                  className="inline-flex h-6 items-center gap-1 rounded-full bg-surface/80 pr-1.5 pl-2.5 font-mono text-xs text-foreground ring-1 ring-border/55"
                >
                  <span>{host}</span>
                  <button
                    type="button"
                    aria-label={f.removeHostAria(host)}
                    onClick={() => onChange({ ...form, allowedHosts: form.allowedHosts.filter((h) => h !== host) })}
                    className="inline-flex size-4 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-foreground/10 hover:text-foreground"
                  >
                    <X className="size-3" aria-hidden="true" />
                  </button>
                </span>
              ))}
            </div>
          )}
          {(hostError || problems.allowedHosts) && (
            <FieldError>{hostError ?? problemMessage(problems.allowedHosts)}</FieldError>
          )}
        </Field>
      </FieldGroup>
    </section>
  );
}

export function BehaviorCard({
  form,
  problems,
  onChange,
}: {
  readonly form: SettingsForm;
  readonly problems: Problems;
  readonly onChange: (next: SettingsForm) => void;
}) {
  return (
    <section className="jade-glass flex flex-col gap-5 rounded-[26px] p-6">
      <CardHeader title={s.behavior} />

      <FieldGroup className="grid grid-cols-1 gap-3.5 sm:grid-cols-2">
        <Field data-invalid={problems.pullMinutes ? true : undefined}>
          <FieldLabel htmlFor="pull-minutes">{f.pullMinutes}</FieldLabel>
          <Input
            id="pull-minutes"
            inputMode="numeric"
            value={form.pullMinutes}
            aria-invalid={problems.pullMinutes ? true : undefined}
            onChange={(e) => onChange({ ...form, pullMinutes: e.target.value })}
          />
          {problems.pullMinutes && <FieldError>{problemMessage(problems.pullMinutes)}</FieldError>}
        </Field>

        <Field data-invalid={problems.scanMinutes ? true : undefined}>
          <FieldLabel htmlFor="scan-minutes">{f.scanMinutes}</FieldLabel>
          <Input
            id="scan-minutes"
            inputMode="numeric"
            value={form.scanMinutes}
            aria-invalid={problems.scanMinutes ? true : undefined}
            onChange={(e) => onChange({ ...form, scanMinutes: e.target.value })}
          />
          {problems.scanMinutes && <FieldError>{problemMessage(problems.scanMinutes)}</FieldError>}
        </Field>

        <Field className="sm:col-span-2" data-invalid={problems.idleMinutes ? true : undefined}>
          <FieldLabel htmlFor="idle-minutes">{f.idleMinutes}</FieldLabel>
          <Input
            id="idle-minutes"
            inputMode="numeric"
            value={form.idleMinutes}
            aria-invalid={problems.idleMinutes ? true : undefined}
            onChange={(e) => onChange({ ...form, idleMinutes: e.target.value })}
          />
          {problems.idleMinutes && <FieldError>{problemMessage(problems.idleMinutes)}</FieldError>}
        </Field>
      </FieldGroup>

      <FieldGroup className="grid grid-cols-1 gap-3.5 sm:grid-cols-2">
        <Field data-invalid={problems.topK ? true : undefined}>
          <FieldLabel htmlFor="top-k">{f.topK}</FieldLabel>
          <Input
            id="top-k"
            inputMode="numeric"
            value={form.topK}
            aria-invalid={problems.topK ? true : undefined}
            onChange={(e) => onChange({ ...form, topK: e.target.value })}
          />
          {problems.topK && <FieldError>{problemMessage(problems.topK)}</FieldError>}
        </Field>

        <Field data-invalid={problems.abstainThreshold ? true : undefined}>
          <FieldLabel htmlFor="abstain-threshold">{f.abstainThreshold}</FieldLabel>
          <Input
            id="abstain-threshold"
            inputMode="decimal"
            value={form.abstainThreshold}
            aria-invalid={problems.abstainThreshold ? true : undefined}
            onChange={(e) => onChange({ ...form, abstainThreshold: e.target.value })}
          />
          {problems.abstainThreshold && <FieldError>{problemMessage(problems.abstainThreshold)}</FieldError>}
        </Field>
      </FieldGroup>
    </section>
  );
}

type ClientField = "name" | "contextFile" | "capture";

type ClientDialogState =
  | { readonly step: "pick" }
  | {
      readonly step: "form";
      readonly mode: "add";
      readonly draft: ClientForm;
      readonly touched: ReadonlySet<ClientField>;
    }
  | {
      readonly step: "form";
      readonly mode: "edit";
      readonly clientId: string;
      readonly draft: ClientForm;
      readonly touched: ReadonlySet<ClientField>;
    };

function displayClientName(name: string, presets: SettingsDocument["presets"]): string {
  const key = name.trim().toLowerCase();
  if (!key) {
    return "";
  }
  const fromCopy = copy.clients.names[key];
  if (fromCopy) {
    return fromCopy;
  }
  const fromPreset = presets.find((p) => p.name.toLowerCase() === key)?.label;
  return fromPreset ?? name.trim();
}

function clientRowError(index: number, problems: Problems): string | null {
  const itemKey = `clients[${index}]`;
  if (problems[itemKey]) {
    return problemMessage(problems[itemKey]);
  }
  const prefix = `${itemKey}.`;
  for (const [key, problem] of Object.entries(problems)) {
    if (key.startsWith(prefix)) {
      return problemMessage(problem);
    }
  }
  return null;
}

export function ClientsCard({
  document: doc,
  form,
  problems,
  onChange,
}: {
  readonly document: SettingsDocument;
  readonly form: SettingsForm;
  readonly problems: Problems;
  readonly onChange: (next: SettingsForm) => void;
}) {
  const [dialog, setDialog] = useState<ClientDialogState | null>(null);
  const [submitted, setSubmitted] = useState(false);

  const availablePresets = doc.presets.filter((preset) => !form.clients.some((c) => c.name.trim() === preset.name));

  function openPicker() {
    setSubmitted(false);
    setDialog({ step: "pick" });
  }

  function enterAddForm(preset?: SettingsDocument["presets"][number]) {
    setSubmitted(false);
    setDialog({ step: "form", mode: "add", draft: newClient(preset), touched: new Set() });
  }

  function openEdit(clientId: string) {
    const existing = form.clients.find((c) => c.id === clientId);
    if (!existing) {
      return;
    }
    setSubmitted(false);
    setDialog({ step: "form", mode: "edit", clientId, draft: { ...existing }, touched: new Set() });
  }

  function removeById(clientId: string) {
    onChange({ ...form, clients: form.clients.filter((item) => item.id !== clientId) });
  }

  function updateDraft(field: ClientField, patch: Partial<ClientForm>) {
    setDialog((cur) => {
      if (!cur || cur.step !== "form") {
        return cur;
      }
      const nextTouched = new Set(cur.touched);
      nextTouched.add(field);
      return { ...cur, draft: { ...cur.draft, ...patch }, touched: nextTouched };
    });
  }

  const editIndex =
    dialog?.step === "form" && dialog.mode === "edit"
      ? form.clients.findIndex((item) => item.id === dialog.clientId)
      : -1;

  // Place the candidate client last so duplicate-name / shared-file conflicts always attribute to the open dialog.
  const dialogProblems = (() => {
    if (!dialog || dialog.step !== "form") {
      return { name: null, contextFile: null, capture: null, hasAny: false };
    }
    const siblings = dialog.mode === "edit" ? form.clients.filter((item) => item.id !== dialog.clientId) : form.clients;
    const candidateClients = [...siblings, dialog.draft];
    const targetIdx = candidateClients.length - 1;
    const computed = problemsOf({ ...form, clients: candidateClients });
    const pick = (field: ClientField) => {
      const local = computed[`clients[${targetIdx}].${field}`];
      const server =
        dialog.mode === "edit" && editIndex >= 0 && !dialog.touched.has(field)
          ? problems[`clients[${editIndex}].${field}`]
          : undefined;
      return problemMessage(local ?? server);
    };
    const name = pick("name");
    const contextFile = pick("contextFile");
    const capture = pick("capture");
    return { name, contextFile, capture, hasAny: Boolean(name || contextFile || capture) };
  })();

  function fieldError(field: ClientField): string | null {
    if (!dialog || dialog.step !== "form") {
      return null;
    }
    const visible = submitted || dialog.mode === "edit" || dialog.touched.has(field);
    return visible ? dialogProblems[field] : null;
  }

  const nameError = fieldError("name");
  const contextFileError = fieldError("contextFile");
  const captureError = fieldError("capture");

  function handleDialogSubmit(event: FormEvent) {
    event.preventDefault();
    if (!dialog || dialog.step !== "form") {
      return;
    }
    setSubmitted(true);
    if (dialogProblems.hasAny) {
      return;
    }
    if (dialog.mode === "edit" && editIndex >= 0) {
      const next = form.clients.map((item) => (item.id === dialog.clientId ? dialog.draft : item));
      onChange({ ...form, clients: next });
    } else {
      onChange({ ...form, clients: [...form.clients, dialog.draft] });
    }
    setDialog(null);
  }

  return (
    <section className="jade-glass flex flex-col gap-4 rounded-[26px] p-6">
      <CardHeader
        title={s.clients}
        action={
          <Button
            type="button"
            variant="outline"
            size="xs"
            className="pressable rounded-full px-3"
            onClick={openPicker}
          >
            <Plus data-icon="inline-start" />
            {f.addClient}
          </Button>
        }
      />

      {problems.clients && <FieldError>{problemMessage(problems.clients)}</FieldError>}

      {form.clients.length === 0 ? (
        <p className="py-5 text-center text-xs text-muted-foreground">{copy.overview.side.noClients}</p>
      ) : (
        <div className="grid grid-cols-[repeat(auto-fill,minmax(108px,1fr))] gap-2.5">
          {form.clients.map((client, i) => {
            const label = displayClientName(client.name, doc.presets) || `#${i + 1}`;
            const hasCapture = parseCapture(client.capture) !== null;
            const rowErr = clientRowError(i, problems);
            const tip = rowErr ?? (client.contextFile.trim() || undefined);

            return (
              <TooltipHint key={client.id} content={tip} side="top">
                <button
                  type="button"
                  aria-label={f.editClientAria(client.name.trim() || `#${i + 1}`)}
                  onClick={() => openEdit(client.id)}
                  className={cn(
                    "pressable relative flex aspect-square flex-col items-center justify-center gap-2.5 rounded-2xl border px-2.5 py-3 text-center transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                    rowErr
                      ? "border-status-error/45 bg-status-error/8 hover:bg-status-error/12"
                      : "border-border/55 bg-surface/65 hover:border-primary/40 hover:bg-card/90",
                  )}
                >
                  {(rowErr || hasCapture) && (
                    <StatusDot tone={rowErr ? "error" : "ok"} size="sm" className="absolute top-2.5 right-2.5" />
                  )}
                  <ClientIcon client={client.name} className="size-8" />
                  <span className="max-w-full truncate text-[12.5px] font-medium text-foreground">{label}</span>
                </button>
              </TooltipHint>
            );
          })}
        </div>
      )}

      <Dialog
        open={dialog !== null}
        onOpenChange={(open) => {
          if (!open) {
            setDialog(null);
          }
        }}
      >
        <DialogContent closeLabel={copy.common.close}>
          {dialog?.step === "pick" ? (
            <div className="flex flex-col gap-4">
              <DialogHeader>
                <DialogTitle>{f.clientPickerTitle}</DialogTitle>
              </DialogHeader>

              <div className="grid grid-cols-3 gap-2.5 sm:grid-cols-4">
                {availablePresets.map((preset) => {
                  const presetLabel = displayClientName(preset.name, doc.presets) || preset.name;
                  return (
                    <button
                      key={preset.name}
                      type="button"
                      onClick={() => enterAddForm(preset)}
                      className="pressable flex aspect-square flex-col items-center justify-center gap-2.5 rounded-2xl border border-border/55 bg-surface/65 px-2 py-3 text-center transition-colors hover:border-primary/40 hover:bg-card/90 focus-visible:outline-2 focus-visible:outline-ring"
                    >
                      <ClientIcon client={preset.name} className="size-8" />
                      <span className="max-w-full truncate text-[12.5px] font-medium text-foreground">
                        {presetLabel}
                      </span>
                    </button>
                  );
                })}
                <button
                  type="button"
                  onClick={() => enterAddForm()}
                  className="pressable flex aspect-square flex-col items-center justify-center gap-2.5 rounded-2xl border border-border/55 bg-surface/65 px-2 py-3 text-center transition-colors hover:border-primary/40 hover:bg-card/90 focus-visible:outline-2 focus-visible:outline-ring"
                >
                  <Terminal aria-hidden="true" className="size-7 text-muted-foreground" />
                  <span className="max-w-full truncate text-[12.5px] font-medium text-foreground">
                    {f.clientCustom}
                  </span>
                </button>
              </div>
            </div>
          ) : dialog?.step === "form" ? (
            <form onSubmit={handleDialogSubmit} className="flex flex-col gap-4">
              <DialogHeader>
                {dialog.mode === "add" && (
                  <button
                    type="button"
                    onClick={openPicker}
                    className="mb-1 inline-flex w-fit items-center gap-1 rounded-full py-0.5 pr-2 text-xs font-medium text-muted-foreground transition-colors hover:text-foreground"
                  >
                    <ArrowLeft className="size-3.5" aria-hidden="true" />
                    <span>{f.clientBack}</span>
                  </button>
                )}
                <DialogTitle className="flex items-center gap-2">
                  {dialog.draft.name.trim() && <ClientIcon client={dialog.draft.name} className="size-5" />}
                  <span>
                    {dialog.mode === "edit"
                      ? displayClientName(dialog.draft.name, doc.presets) || `#${Math.max(editIndex, 0) + 1}`
                      : dialog.draft.name.trim()
                        ? displayClientName(dialog.draft.name, doc.presets)
                        : f.clientDialogAddTitle}
                  </span>
                </DialogTitle>
              </DialogHeader>

              <FieldGroup className="gap-3.5">
                <div className="grid grid-cols-1 gap-3.5 sm:grid-cols-2">
                  <Field
                    data-disabled={dialog.draft.nameFixed ? true : undefined}
                    data-invalid={nameError ? true : undefined}
                  >
                    <FieldLabel htmlFor="dialog-client-name">{f.clientName}</FieldLabel>
                    <Input
                      id="dialog-client-name"
                      disabled={dialog.draft.nameFixed}
                      autoFocus={!dialog.draft.nameFixed}
                      spellCheck={false}
                      autoComplete="off"
                      value={dialog.draft.name}
                      placeholder="claude"
                      aria-invalid={nameError ? true : undefined}
                      onChange={(e) => updateDraft("name", { name: e.target.value })}
                    />
                    {nameError && <FieldError>{nameError}</FieldError>}
                  </Field>

                  <Field data-invalid={contextFileError ? true : undefined}>
                    <FieldLabel htmlFor="dialog-client-file">{f.contextFile}</FieldLabel>
                    <Input
                      id="dialog-client-file"
                      autoFocus={dialog.draft.nameFixed}
                      spellCheck={false}
                      autoComplete="off"
                      value={dialog.draft.contextFile}
                      placeholder="~/.claude/CLAUDE.md"
                      aria-invalid={contextFileError ? true : undefined}
                      onChange={(e) => updateDraft("contextFile", { contextFile: e.target.value })}
                    />
                    {contextFileError && <FieldError>{contextFileError}</FieldError>}
                  </Field>
                </div>

                <Field data-invalid={captureError ? true : undefined}>
                  <FieldLabel htmlFor="dialog-client-capture">{f.captureCmd}</FieldLabel>
                  <Textarea
                    id="dialog-client-capture"
                    rows={3}
                    spellCheck={false}
                    value={dialog.draft.capture}
                    placeholder={"python3\n/path/to/plugin.py"}
                    className="font-mono text-xs"
                    aria-invalid={captureError ? true : undefined}
                    onChange={(e) => updateDraft("capture", { capture: e.target.value })}
                  />
                  {captureError && <FieldError>{captureError}</FieldError>}
                </Field>
              </FieldGroup>

              <DialogFooter className="sm:justify-between">
                {dialog.mode === "edit" && editIndex >= 0 ? (
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    className="rounded-full text-destructive hover:bg-destructive/10 hover:text-destructive"
                    onClick={() => {
                      removeById(dialog.clientId);
                      setDialog(null);
                    }}
                  >
                    <Trash2 data-icon="inline-start" />
                    {f.removeClient}
                  </Button>
                ) : (
                  <span />
                )}
                <div className="flex flex-col-reverse gap-2 sm:flex-row">
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="rounded-full px-4"
                    onClick={() => setDialog(null)}
                  >
                    {copy.common.cancel}
                  </Button>
                  <Button type="submit" variant="default" size="sm" className="pressable rounded-full px-4">
                    {dialog.mode === "edit" ? f.clientDialogConfirmEdit : f.clientDialogConfirmAdd}
                  </Button>
                </div>
              </DialogFooter>
            </form>
          ) : null}
        </DialogContent>
      </Dialog>
    </section>
  );
}
