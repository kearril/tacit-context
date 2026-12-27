import { Field, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { copy } from "@/copy";
import { CardHeader } from "./CardHeader";
import type { Problems, SettingsForm } from "./draft";
import { problemMessage } from "./problemMessage";

const f = copy.settings.fields;
const s = copy.settings.sections;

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
    <section className="panel-surface flex flex-col gap-5 rounded-2xl p-6">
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
