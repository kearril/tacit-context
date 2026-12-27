import { FieldError } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { copy } from "@/copy";
import { CardHeader, InfoHint } from "./CardHeader";
import type { Problem, Problems, SettingsDocument, SettingsForm } from "./draft";
import { problemMessage } from "./problemMessage";

const f = copy.settings.fields;
const s = copy.settings.sections;
const d = copy.settings.descriptions;

function SettingRow({
  id,
  label,
  codeKey,
  description,
  defaultHint,
  value,
  inputMode,
  unit,
  problem,
  onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly codeKey: string;
  readonly description: string;
  readonly defaultHint: string;
  readonly value: string;
  readonly inputMode: "numeric" | "decimal";
  readonly unit?: string;
  readonly problem: Problem | undefined;
  readonly onChange: (next: string) => void;
}) {
  const err = problemMessage(problem);
  return (
    <div
      data-invalid={err ? true : undefined}
      className="flex flex-col gap-2 py-3.5 first:pt-0 last:pb-0 sm:flex-row sm:items-center sm:justify-between sm:gap-8"
    >
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <div className="flex flex-wrap items-center gap-1.5">
          <label htmlFor={id} className="text-[13.5px] font-medium text-foreground">
            {label}
          </label>
          <code className="font-mono text-[11px] text-muted-foreground/80">{codeKey}</code>
          <InfoHint text={`${description}（${defaultHint}）`} />
        </div>
        {err && <FieldError>{err}</FieldError>}
      </div>

      <div className="flex shrink-0 items-center gap-2">
        <Input
          id={id}
          inputMode={inputMode}
          value={value}
          aria-invalid={err ? true : undefined}
          onChange={(e) => onChange(e.target.value)}
          className="w-24 text-right font-mono tabular-nums"
        />
        <span aria-hidden={!unit} className="w-8 text-xs text-muted-foreground">
          {unit ?? ""}
        </span>
      </div>
    </div>
  );
}

export function BehaviorCard({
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
    <section className="flex flex-col gap-6">
      <CardHeader title={s.behavior} description={d.behavior} />

      <div className="flex flex-col gap-3">
        <h3 className="text-[13px] font-semibold text-foreground">{f.behaviorGroups.sync}</h3>
        <div className="flex flex-col divide-y divide-border/45">
          <SettingRow
            id="pull-minutes"
            label={f.pullMinutes}
            codeKey="pullMinutes"
            description={f.pullMinutesDesc}
            defaultHint={f.defaultValue(`${doc.pullMinutes.default} ${f.unitMinutes}`)}
            value={form.pullMinutes}
            inputMode="numeric"
            unit={f.unitMinutes}
            problem={problems.pullMinutes}
            onChange={(pullMinutes) => onChange({ ...form, pullMinutes })}
          />
          <SettingRow
            id="scan-minutes"
            label={f.scanMinutes}
            codeKey="scanMinutes"
            description={f.scanMinutesDesc}
            defaultHint={f.defaultValue(`${doc.scanMinutes.default} ${f.unitMinutes}`)}
            value={form.scanMinutes}
            inputMode="numeric"
            unit={f.unitMinutes}
            problem={problems.scanMinutes}
            onChange={(scanMinutes) => onChange({ ...form, scanMinutes })}
          />
          <SettingRow
            id="idle-minutes"
            label={f.idleMinutes}
            codeKey="idleMinutes"
            description={f.idleMinutesDesc}
            defaultHint={f.defaultValue(`${doc.idleMinutes.default} ${f.unitMinutes}`)}
            value={form.idleMinutes}
            inputMode="numeric"
            unit={f.unitMinutes}
            problem={problems.idleMinutes}
            onChange={(idleMinutes) => onChange({ ...form, idleMinutes })}
          />
        </div>
      </div>

      <div className="flex flex-col gap-3 border-t border-border/55 pt-6">
        <h3 className="text-[13px] font-semibold text-foreground">{f.behaviorGroups.retrieval}</h3>
        <div className="flex flex-col divide-y divide-border/45">
          <SettingRow
            id="top-k"
            label={f.topK}
            codeKey="topK"
            description={f.topKDesc}
            defaultHint={f.defaultValue(`${doc.topK.default} ${f.unitItems}`)}
            value={form.topK}
            inputMode="numeric"
            unit={f.unitItems}
            problem={problems.topK}
            onChange={(topK) => onChange({ ...form, topK })}
          />
          <SettingRow
            id="abstain-threshold"
            label={f.abstainThreshold}
            codeKey="abstainThreshold"
            description={f.abstainThresholdDesc}
            defaultHint={f.defaultValue(doc.abstainThreshold.default)}
            value={form.abstainThreshold}
            inputMode="decimal"
            problem={problems.abstainThreshold}
            onChange={(abstainThreshold) => onChange({ ...form, abstainThreshold })}
          />
        </div>
      </div>
    </section>
  );
}
