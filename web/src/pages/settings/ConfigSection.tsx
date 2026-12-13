import { useMutation } from "@tanstack/react-query";
import { CheckCircle2, Plus, Trash2, X, Zap } from "lucide-react";
import { useState } from "react";
import { api, call } from "@/api/client";
import type { components } from "@/api/schema";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Field, FieldDescription, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectGroup, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Separator } from "@/components/ui/separator";
import { Spinner } from "@/components/ui/spinner";
import { Textarea } from "@/components/ui/textarea";
import { copy } from "@/copy";
import {
  type ClientForm,
  isHostName,
  type ModelForm,
  type ModelProvider,
  type ModelRole,
  newClient,
  type Problem,
  type Problems,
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

function ModelEditor({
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
  const [probeResult, setProbeResult] = useState<ProbeResult | null>(null);
  const [probeError, setProbeError] = useState<string | null>(null);

  const probe = useMutation({
    mutationFn: () =>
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
      ),
    onSuccess: (res) => {
      setProbeError(null);
      setProbeResult(res.results[0] ?? null);
    },
    onError: (err) => {
      setProbeResult(null);
      setProbeError(err instanceof Error ? err.message : String(err));
    },
  });

  const urlErr = problemMessage(problems[`${role}.url`]);
  const modelErr = problemMessage(problems[`${role}.model`]);
  const keyErr = problemMessage(problems[`${role}.apiKey`]);
  const keyFromEnv = setting.apiKey.source === "environment";
  const hasSavedKey = setting.apiKey.source === "configFile";
  const canProbe = value.url.trim() !== "" && value.model.trim() !== "" && !urlErr && !modelErr;

  return (
    <div className="flex flex-col gap-4 rounded-lg border border-border bg-surface/40 p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="text-sm font-semibold">{title}</h3>
        <Button
          type="button"
          variant="outline"
          size="xs"
          className="pressable"
          disabled={!canProbe || probe.isPending}
          onClick={() => probe.mutate()}
        >
          {probe.isPending ? <Spinner data-icon="inline-start" /> : <Zap data-icon="inline-start" />}
          {probe.isPending ? f.probing : f.probe}
        </Button>
      </div>

      <FieldGroup className="gap-3.5">
        {role === "decision" && (
          <Field>
            <FieldLabel>{f.provider}</FieldLabel>
            <Select
              value={value.provider}
              onValueChange={(next) => {
                if (next) {
                  onChange({ ...value, provider: next as ModelProvider });
                }
              }}
            >
              <SelectTrigger size="sm" aria-label={`${title} ${f.provider}`} className="w-56">
                <SelectValue>{f.providers[value.provider] ?? value.provider}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                <SelectGroup>
                  <SelectItem value="generic">{f.providers.generic}</SelectItem>
                  <SelectItem value="cloudflare">{f.providers.cloudflare}</SelectItem>
                </SelectGroup>
              </SelectContent>
            </Select>
          </Field>
        )}

        <div className="grid grid-cols-1 gap-3.5 sm:grid-cols-2">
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

export function ConfigSection({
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

  const availablePresets = doc.presets.filter((preset) => !form.clients.some((c) => c.name.trim() === preset.name));

  function addHost() {
    const trimmed = hostDraft.trim();
    if (!trimmed) {
      return;
    }
    if (!isHostName(trimmed)) {
      setHostError(copy.settings.problems.invalidHost);
      return;
    }
    if (!form.allowedHosts.includes(trimmed)) {
      onChange({ ...form, allowedHosts: [...form.allowedHosts, trimmed] });
    }
    setHostDraft("");
    setHostError(null);
  }

  function updateClient(index: number, patch: Partial<ClientForm>) {
    const next = form.clients.map((item, i) => (i === index ? { ...item, ...patch } : item));
    onChange({ ...form, clients: next });
  }

  return (
    <div className="flex flex-col gap-9 pb-24">
      {/* 1. Identity & Server */}
      <section className="flex flex-col gap-4">
        <div>
          <h2 className="text-[15px] font-semibold">{s.identity}</h2>
          <p className="mt-0.5 text-xs text-muted-foreground">{s.identityDesc}</p>
        </div>

        <div className="grid grid-cols-1 gap-x-8 gap-y-2.5 rounded-lg border border-border bg-surface/40 px-4 py-3 text-xs sm:grid-cols-2">
          <div className="flex items-center justify-between gap-2">
            <span className="text-muted-foreground">{f.machineName}</span>
            <span className="font-mono text-foreground">{doc.machineName.value}</span>
          </div>
          <div className="flex items-center justify-between gap-2">
            <span className="text-muted-foreground">{f.port}</span>
            <span className="font-mono text-foreground tabular-nums">{doc.port.value}</span>
          </div>
          <div className="flex items-center justify-between gap-2 sm:col-span-2">
            <span className="text-muted-foreground">{f.contextPath}</span>
            <code className="truncate font-mono text-foreground">{doc.contextPath.value}</code>
          </div>
          <div className="flex items-center justify-between gap-2 sm:col-span-2">
            <span className="text-muted-foreground">{f.rawPath}</span>
            <code className="truncate font-mono text-foreground">{doc.rawPath.value}</code>
          </div>
        </div>

        <FieldGroup className="gap-4">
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
              <Button type="button" variant="outline" size="default" onClick={addHost}>
                {f.addHost}
              </Button>
            </div>
            {form.allowedHosts.length > 0 && (
              <div className="flex flex-wrap gap-1.5 pt-1">
                {form.allowedHosts.map((host) => (
                  <Badge key={host} variant="secondary" className="gap-1 font-mono text-xs">
                    <span>{host}</span>
                    <button
                      type="button"
                      aria-label={f.removeHostAria(host)}
                      onClick={() => onChange({ ...form, allowedHosts: form.allowedHosts.filter((h) => h !== host) })}
                      className="rounded-full p-0.5 hover:bg-foreground/10"
                    >
                      <X className="size-3" />
                    </button>
                  </Badge>
                ))}
              </div>
            )}
            {(hostError || problems.allowedHosts) && (
              <FieldError>{hostError ?? problemMessage(problems.allowedHosts)}</FieldError>
            )}
          </Field>
        </FieldGroup>
      </section>

      <Separator />

      {/* 2. Auxiliary models */}
      <section className="flex flex-col gap-4">
        <div>
          <h2 className="text-[15px] font-semibold">{s.models}</h2>
          <p className="mt-0.5 text-xs text-muted-foreground">{s.modelsDesc}</p>
        </div>

        <ModelEditor
          role="embedding"
          title={f.embeddingTitle}
          setting={doc.embedding}
          value={form.embedding}
          problems={problems}
          onChange={(embedding) => onChange({ ...form, embedding })}
        />

        <ModelEditor
          role="decision"
          title={f.decisionTitle}
          setting={doc.decision}
          value={form.decision}
          problems={problems}
          onChange={(decision) => onChange({ ...form, decision })}
        />
      </section>

      <Separator />

      {/* 3. Clients */}
      <section className="flex flex-col gap-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="text-[15px] font-semibold">{s.clients}</h2>
            <p className="mt-0.5 text-xs text-muted-foreground">{s.clientsDesc}</p>
          </div>
          <div className="flex flex-wrap items-center gap-1.5">
            {availablePresets.map((preset) => (
              <Button
                key={preset.name}
                type="button"
                variant="outline"
                size="xs"
                onClick={() => onChange({ ...form, clients: [...form.clients, newClient(preset)] })}
              >
                <Plus data-icon="inline-start" />
                {preset.name}
              </Button>
            ))}
            <Button
              type="button"
              variant="secondary"
              size="xs"
              onClick={() => onChange({ ...form, clients: [...form.clients, newClient()] })}
            >
              <Plus data-icon="inline-start" />
              {f.addClient}
            </Button>
          </div>
        </div>

        {form.clients.length === 0 ? (
          <p className="text-xs text-muted-foreground">{copy.overview.side.noClients}</p>
        ) : (
          <div className="flex flex-col gap-3">
            {form.clients.map((client, i) => {
              const nameErr = problemMessage(problems[`clients[${i}].name`]);
              const fileErr = problemMessage(problems[`clients[${i}].contextFile`]);
              const sessionsErr = problemMessage(problems[`clients[${i}].sessionsDir`]);
              const capErr = problemMessage(problems[`clients[${i}].capture`]);
              return (
                <div key={client.id} className="flex flex-col gap-3 rounded-lg border border-border bg-surface/40 p-4">
                  <div className="flex items-center justify-between gap-2">
                    <span className="font-mono text-xs font-medium text-muted-foreground">
                      {client.name.trim() || `#${i + 1}`}
                    </span>
                    <Button
                      type="button"
                      variant="ghost"
                      size="xs"
                      aria-label={`${f.removeClient} ${client.name || i + 1}`}
                      onClick={() => onChange({ ...form, clients: form.clients.filter((_, idx) => idx !== i) })}
                    >
                      <Trash2 data-icon="inline-start" />
                      {f.removeClient}
                    </Button>
                  </div>

                  <FieldGroup className="gap-3">
                    <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                      <Field
                        data-disabled={client.nameFixed ? true : undefined}
                        data-invalid={nameErr ? true : undefined}
                      >
                        <FieldLabel htmlFor={`client-name-${client.id}`}>{f.clientName}</FieldLabel>
                        <Input
                          id={`client-name-${client.id}`}
                          disabled={client.nameFixed}
                          value={client.name}
                          placeholder="claude"
                          aria-invalid={nameErr ? true : undefined}
                          onChange={(e) => updateClient(i, { name: e.target.value })}
                        />
                        {nameErr && <FieldError>{nameErr}</FieldError>}
                      </Field>

                      <Field data-invalid={fileErr ? true : undefined}>
                        <FieldLabel htmlFor={`client-file-${client.id}`}>{f.contextFile}</FieldLabel>
                        <Input
                          id={`client-file-${client.id}`}
                          value={client.contextFile}
                          placeholder="~/.claude/CLAUDE.md"
                          aria-invalid={fileErr ? true : undefined}
                          onChange={(e) => updateClient(i, { contextFile: e.target.value })}
                        />
                        {fileErr && <FieldError>{fileErr}</FieldError>}
                      </Field>
                    </div>

                    <Field data-invalid={sessionsErr ? true : undefined}>
                      <FieldLabel htmlFor={`client-sessions-${client.id}`}>{f.sessionsDir}</FieldLabel>
                      <Input
                        id={`client-sessions-${client.id}`}
                        spellCheck={false}
                        autoComplete="off"
                        value={client.sessionsDir}
                        placeholder="~/.claude/projects"
                        aria-invalid={sessionsErr ? true : undefined}
                        onChange={(e) => updateClient(i, { sessionsDir: e.target.value })}
                      />
                      {sessionsErr && <FieldError>{sessionsErr}</FieldError>}
                    </Field>

                    <Field data-invalid={capErr ? true : undefined}>
                      <FieldLabel htmlFor={`client-capture-${client.id}`}>{f.captureCmd}</FieldLabel>
                      <Textarea
                        id={`client-capture-${client.id}`}
                        rows={2}
                        value={client.capture}
                        placeholder={"python3\n/path/to/plugin.py"}
                        className="font-mono text-xs"
                        aria-invalid={capErr ? true : undefined}
                        onChange={(e) => updateClient(i, { capture: e.target.value })}
                      />
                      {capErr && <FieldError>{capErr}</FieldError>}
                    </Field>
                  </FieldGroup>
                </div>
              );
            })}
          </div>
        )}
      </section>

      <Separator />

      {/* 4. Sync & retrieval behavior */}
      <section className="flex flex-col gap-4">
        <div>
          <h2 className="text-[15px] font-semibold">{s.behavior}</h2>
          <p className="mt-0.5 text-xs text-muted-foreground">{s.behaviorDesc}</p>
        </div>

        <FieldGroup className="grid grid-cols-1 gap-4 sm:grid-cols-3">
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

          <Field data-invalid={problems.idleMinutes ? true : undefined}>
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

        <FieldGroup className="grid grid-cols-1 gap-4 sm:grid-cols-2">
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
    </div>
  );
}
