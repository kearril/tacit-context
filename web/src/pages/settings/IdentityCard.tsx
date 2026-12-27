import { X } from "lucide-react";
import { useState } from "react";
import { Button } from "@/components/ui/button";
import { Field, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { copy } from "@/copy";
import { CardHeader, InfoHint } from "./CardHeader";
import { isHostName, type Problems, type SettingsDocument, type SettingsForm } from "./draft";
import { problemMessage } from "./problemMessage";

const f = copy.settings.fields;
const s = copy.settings.sections;
const d = copy.settings.descriptions;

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
    <section className="flex flex-col gap-6">
      <CardHeader title={s.identity} description={d.identity} />

      <dl className="flex flex-wrap gap-x-10 gap-y-3 border-b border-border/55 pb-5">
        <div className="flex min-w-0 flex-col gap-0.5">
          <dt className="text-xs text-muted-foreground">{f.machineName}</dt>
          <dd className="font-mono text-[13.5px] font-medium text-foreground">{doc.machineName.value}</dd>
        </div>
        <div className="flex min-w-0 flex-col gap-0.5">
          <dt className="text-xs text-muted-foreground">{f.port}</dt>
          <dd className="font-mono text-[13.5px] font-medium text-foreground tabular-nums">{doc.port.value}</dd>
        </div>
      </dl>

      <FieldGroup className="gap-5">
        <Field data-invalid={problems.description ? true : undefined}>
          <div className="flex items-center gap-1.5">
            <FieldLabel htmlFor="machine-desc" className="text-[13.5px] font-medium text-foreground">
              {f.description}
            </FieldLabel>
            <InfoHint text={f.descriptionHint} />
          </div>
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
          <div className="flex items-center gap-1.5">
            <FieldLabel htmlFor="allowed-hosts-input" className="text-[13.5px] font-medium text-foreground">
              {f.allowedHosts}
            </FieldLabel>
            <InfoHint text={f.allowedHostsHint} />
          </div>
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
            <Button type="button" variant="outline" className="shrink-0" onClick={addHost}>
              {f.addHost}
            </Button>
          </div>
          {form.allowedHosts.length > 0 && (
            <div className="flex flex-wrap gap-1.5 pt-1">
              {form.allowedHosts.map((host) => (
                <span
                  key={host}
                  className="inline-flex h-7 items-center gap-1 rounded-full bg-surface pr-1.5 pl-3 font-mono text-xs text-foreground ring-1 ring-border/65"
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
