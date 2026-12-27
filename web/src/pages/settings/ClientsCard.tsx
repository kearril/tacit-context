import { ArrowLeft, ChevronRight, Plus, Terminal, Trash2 } from "lucide-react";
import { type FormEvent, useState } from "react";
import { ClientIcon } from "@/components/ClientIcon";
import { StatusDot } from "@/components/StatusIndicator";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { Field, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { copy } from "@/copy";
import { cn } from "@/lib/utils";
import { CardHeader, InfoHint } from "./CardHeader";
import {
  type ClientForm,
  newClient,
  parseCapture,
  type Problems,
  problemsOf,
  type SettingsDocument,
  type SettingsForm,
} from "./draft";
import { problemMessage } from "./problemMessage";

const f = copy.settings.fields;
const s = copy.settings.sections;
const d = copy.settings.descriptions;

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
    <section id="clients" className="flex flex-col gap-4">
      <CardHeader
        title={s.clients}
        description={d.clients}
        action={
          <Button type="button" variant="outline" size="sm" onClick={openPicker}>
            <Plus data-icon="inline-start" />
            {f.addClient}
          </Button>
        }
      />

      {problems.clients && <FieldError>{problemMessage(problems.clients)}</FieldError>}

      {form.clients.length === 0 ? (
        <Empty className="py-12">
          <EmptyHeader>
            <EmptyTitle className="text-sm">{copy.overview.side.noClients}</EmptyTitle>
            <EmptyDescription>{f.clientEmptyHint}</EmptyDescription>
          </EmptyHeader>
          <Button type="button" variant="outline" size="sm" onClick={openPicker}>
            <Plus data-icon="inline-start" />
            {f.addClient}
          </Button>
        </Empty>
      ) : (
        <ul className="flex flex-col divide-y divide-border/50">
          {form.clients.map((client, i) => {
            const label = displayClientName(client.name, doc.presets) || `#${i + 1}`;
            const hasCapture = parseCapture(client.capture) !== null;
            const rowErr = clientRowError(i, problems);
            const statusText = rowErr ? f.clientInvalid : hasCapture ? f.clientCaptureEnabled : f.clientInjectOnly;
            const statusTone = rowErr ? "error" : hasCapture ? "ok" : "muted";

            return (
              <li key={client.id}>
                <button
                  type="button"
                  aria-label={f.editClientAria(client.name.trim() || `#${i + 1}`)}
                  onClick={() => openEdit(client.id)}
                  className="group -mx-2.5 flex w-[calc(100%+1.25rem)] items-center gap-3.5 rounded-xl px-2.5 py-3 text-left transition-colors hover:bg-muted/45 focus-visible:outline-2 focus-visible:outline-ring"
                >
                  <span className="flex size-9 shrink-0 items-center justify-center rounded-lg bg-surface ring-1 ring-border/55">
                    <ClientIcon client={client.name} className="size-5" />
                  </span>

                  <div className="flex min-w-0 flex-1 flex-col gap-0.5">
                    <div className="flex items-center gap-2">
                      <span className="truncate text-[13.5px] font-medium text-foreground">{label}</span>
                      <span className="hidden font-mono text-[11px] text-muted-foreground/80 sm:inline">
                        {client.name}
                      </span>
                    </div>
                    <p
                      className={cn(
                        "truncate text-xs",
                        rowErr ? "text-status-error" : "font-mono text-muted-foreground",
                      )}
                    >
                      {rowErr ?? client.contextFile.trim()}
                    </p>
                  </div>

                  <span
                    className={cn(
                      "hidden shrink-0 items-center gap-1.5 text-xs font-medium sm:inline-flex",
                      statusTone === "ok"
                        ? "text-status-ok"
                        : statusTone === "error"
                          ? "text-status-error"
                          : "text-muted-foreground",
                    )}
                  >
                    <StatusDot tone={statusTone} size="sm" />
                    <span>{statusText}</span>
                  </span>

                  <ChevronRight
                    className="size-4 shrink-0 text-muted-foreground/60 transition-transform duration-150 group-hover:translate-x-0.5 group-hover:text-foreground"
                    aria-hidden="true"
                  />
                </button>
              </li>
            );
          })}
        </ul>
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

              <FieldGroup className="gap-4">
                <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                  <Field
                    data-disabled={dialog.draft.nameFixed ? true : undefined}
                    data-invalid={nameError ? true : undefined}
                  >
                    <div className="flex items-center gap-1.5">
                      <FieldLabel htmlFor="dialog-client-name">{f.clientName}</FieldLabel>
                      <InfoHint text={f.clientNameHint} />
                    </div>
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
                    <div className="flex items-center gap-1.5">
                      <FieldLabel htmlFor="dialog-client-file">{f.contextFile}</FieldLabel>
                      <InfoHint text={f.contextFileHint} />
                    </div>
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
                  <div className="flex items-center gap-1.5">
                    <FieldLabel htmlFor="dialog-client-capture">{f.captureCmd}</FieldLabel>
                    <InfoHint text={f.captureCmdHint} />
                  </div>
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
                    className="text-destructive hover:bg-destructive/10 hover:text-destructive"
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
                  <Button type="button" variant="outline" size="sm" onClick={() => setDialog(null)}>
                    {copy.common.cancel}
                  </Button>
                  <Button type="submit" variant="default" size="sm">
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
