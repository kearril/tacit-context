import { useMutation } from "@tanstack/react-query";
import { CheckCircle2, Info, Zap } from "lucide-react";
import { useState } from "react";
import { api, call } from "@/api/client";
import type { components } from "@/api/schema";
import { StatusDot, type StatusTone } from "@/components/StatusIndicator";
import { Button } from "@/components/ui/button";
import { Field, FieldDescription, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectGroup, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Spinner } from "@/components/ui/spinner";
import { Textarea } from "@/components/ui/textarea";
import { copy } from "@/copy";
import { cn } from "@/lib/utils";
import { CardHeader, InfoHint } from "./CardHeader";
import type { ModelForm, ModelRole, Problems, SettingsDocument, SettingsForm } from "./draft";
import { problemMessage } from "./problemMessage";

const f = copy.settings.fields;
const s = copy.settings.sections;
const d = copy.settings.descriptions;

type ProbeResult = components["schemas"]["ProbeResult"];

function ModelBlock({
  role,
  title,
  description,
  setting,
  value,
  problems,
  onChange,
}: {
  readonly role: ModelRole;
  readonly title: string;
  readonly description: string;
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

  let statusTone: StatusTone = "muted";
  let statusLabel: string = f.modelStatus.unconfigured;
  if (urlErr || modelErr || keyErr || queryPrefixErr) {
    statusTone = "error";
    statusLabel = f.modelStatus.invalid;
  } else if (probeError || (probeResult && probeResult.outcome !== "succeeded")) {
    statusTone = "error";
    statusLabel = f.modelStatus.probeFailed;
  } else if (probeResult?.outcome === "succeeded") {
    statusTone = "ok";
    statusLabel = f.modelStatus.connected(probeResult.elapsedMilliseconds ?? 0);
  } else if (configured) {
    statusTone = "ok";
    statusLabel = f.modelStatus.configured;
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-2">
          <h3 className="text-[14.5px] font-semibold text-foreground">{title}</h3>
          <InfoHint text={description} />
          <span
            className={cn(
              "ml-0.5 inline-flex items-center gap-1.5 text-xs font-medium",
              statusTone === "ok"
                ? "text-status-ok"
                : statusTone === "error"
                  ? "text-status-error"
                  : "text-muted-foreground",
            )}
          >
            <StatusDot tone={statusTone} size="sm" />
            <span className="tabular-nums">{statusLabel}</span>
          </span>
        </div>
        <Button
          type="button"
          variant="outline"
          size="xs"
          className="shrink-0"
          disabled={!canProbe || probe.isPending}
          onClick={() => probe.mutate(probeKey)}
        >
          {probe.isPending ? <Spinner data-icon="inline-start" /> : <Zap data-icon="inline-start" />}
          {probe.isPending ? f.probing : f.probe}
        </Button>
      </div>

      <FieldGroup className="gap-4">
        {role === "decision" && (
          <Field>
            <FieldLabel>{f.provider}</FieldLabel>
            <Select
              value={value.provider}
              onValueChange={(next) => {
                if (next) {
                  onChange({ ...value, provider: next });
                }
              }}
            >
              <SelectTrigger size="default" aria-label={`${title} ${f.provider}`} className="w-full sm:max-w-64">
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

        <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
          <Field data-invalid={urlErr ? true : undefined}>
            <FieldLabel htmlFor={`${role}-url`}>{f.url}</FieldLabel>
            <Input
              id={`${role}-url`}
              type="url"
              spellCheck={false}
              autoComplete="off"
              value={value.url}
              placeholder={f.urlPlaceholder}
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
            <div className="flex items-center gap-1.5">
              <FieldLabel htmlFor={`${role}-key`}>{f.apiKey}</FieldLabel>
              {!keyFromEnv && <InfoHint text={f.apiKeyHint} />}
            </div>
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
              {f.envLocked}（{setting.apiKey.variable}）
            </FieldDescription>
          )}
          {keyErr && <FieldError>{keyErr}</FieldError>}
        </Field>

        {role === "embedding" && (
          <Field data-invalid={queryPrefixErr ? true : undefined}>
            <div className="flex items-center gap-1.5">
              <FieldLabel htmlFor="embedding-queryPrefix">{f.queryPrefix}</FieldLabel>
              <code className="font-mono text-[11px] text-muted-foreground/80">queryPrefix</code>
              <InfoHint text={f.queryPrefixHint} />
            </div>
            <Textarea
              id="embedding-queryPrefix"
              rows={1}
              spellCheck={false}
              autoComplete="off"
              className="min-h-[36px] py-1.5 leading-[22px]"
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
  const embeddingConfigured = form.embedding.url.trim() !== "" && form.embedding.model.trim() !== "";
  const decisionConfigured = form.decision.url.trim() !== "" && form.decision.model.trim() !== "";
  const neitherConfigured = !embeddingConfigured && !decisionConfigured;

  return (
    <section className="flex flex-col gap-6">
      <CardHeader title={s.models} description={d.models} />

      {neitherConfigured && (
        <div className="flex items-start gap-2.5 rounded-xl border border-border/65 bg-surface/75 px-4 py-3 text-[12.5px] leading-relaxed text-muted-foreground">
          <Info className="mt-0.5 size-4 shrink-0 text-primary/80" aria-hidden="true" />
          <p>{f.modelsFallbackNotice}</p>
        </div>
      )}

      <ModelBlock
        role="embedding"
        title={f.embeddingTitle}
        description={f.embeddingDesc}
        setting={doc.embedding}
        value={form.embedding}
        problems={problems}
        onChange={(embedding) => onChange({ ...form, embedding })}
      />

      <div className="border-t border-border/55 pt-6">
        <ModelBlock
          role="decision"
          title={f.decisionTitle}
          description={f.decisionDesc}
          setting={doc.decision}
          value={form.decision}
          problems={problems}
          onChange={(decision) => onChange({ ...form, decision })}
        />
      </div>
    </section>
  );
}
