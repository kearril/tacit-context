import { AnimatePresence, motion } from "motion/react";
import { useState } from "react";
import type { components } from "../../api/schema";
import { ClientIcon, ClientSticker } from "../../components/client-icons";
import { fieldLook } from "../../components/field-look";
import { FieldProblem, TextField } from "../../components/controls";
import {
  ArchiveDoodle,
  BinDoodle,
  BlockDoodle,
  ClockDoodle,
  FileDoodle,
  FolderDoodle,
  LockDoodle,
  PencilDoodle,
  PlusDoodle,
  TickDoodle,
} from "../../components/doodles";
import { PathText, SketchButton } from "../../components/pen";
import { Bubble, MoreMenu, Tip } from "../../components/popover";
import { copy } from "../../copy";
import { clientName } from "../../lib/client-name";
import { type ClientForm, type ClientPreset, newClient, parseCapture, type Problems } from "./draft";
import { problemAt } from "./problem-text";
import { SectionHeading } from "./SectionHeading";

const text = copy.settings.clients;

type ClientStatus = components["schemas"]["ClientStatus"];

/** Where a client stands: running with the service, saved and waiting for a restart, or only on this page. */
type Stage = "running" | "saved" | "unsaved";

const SKETCH_EDGE = "M.4 1C30-.6 70 .8 99.6 0c.8 30-.4 66 .4 99.4C70 100.8 30 99.2.8 100.4-.4 70 1 32 .4 1z";

function Edge() {
  return (
    <svg
      aria-hidden="true"
      className="pointer-events-none absolute inset-0 -z-10 size-full overflow-visible"
      viewBox="0 0 100 100"
      preserveAspectRatio="none"
    >
      <path className="fill-sheet stroke-pencil" d={SKETCH_EDGE} strokeWidth={1.4} vectorEffect="non-scaling-stroke" />
    </svg>
  );
}

function StatusMarks({
  client,
  stage,
  running,
}: {
  readonly client: ClientForm;
  readonly stage: Stage;
  readonly running?: ClientStatus;
}) {
  const archives = parseCapture(client.capture) !== null;
  const block =
    stage !== "running" || !running
      ? { tip: text.blockLater, look: "text-pencil-soft" }
      : running.injected
        ? { tip: text.blockWritten, look: "text-forest" }
        : { tip: text.blockMissing, look: "text-amber" };
  const archive = !archives
    ? { tip: text.notArchived, look: "text-pencil-soft", off: true }
    : stage !== "running" || !running?.captured
      ? { tip: text.archiveLater, look: "text-pencil-soft", off: false }
      : { tip: text.archiving, look: "text-forest", off: false };
  return (
    <>
      <Tip text={block.tip} className={block.look}>
        <BlockDoodle />
      </Tip>
      <Tip text={archive.tip} className={archive.look}>
        <ArchiveDoodle off={archive.off} />
      </Tip>
    </>
  );
}

function ClientEditor({
  client,
  index,
  problems,
  onChange,
  onDone,
}: {
  readonly client: ClientForm;
  readonly index: number;
  readonly problems: Problems;
  readonly onChange: (client: ClientForm) => void;
  readonly onDone: () => void;
}) {
  const at = (field: string) => problemAt(problems, `clients[${index}].${field}`);
  const captureProblem = at("capture");
  const fields = ["name", "contextFile", "sessionsDir", "capture"].map(at);
  return (
    <div className="mt-4 flex flex-col gap-3">
      {!client.nameFixed && (
        <TextField
          label={text.name}
          value={client.name}
          placeholder={text.nameHint}
          spellCheck={false}
          problem={at("name")}
          onChange={(event) => onChange({ ...client, name: event.currentTarget.value })}
        />
      )}
      <TextField
        label={text.contextFile}
        value={client.contextFile}
        spellCheck={false}
        problem={at("contextFile")}
        onChange={(event) => onChange({ ...client, contextFile: event.currentTarget.value })}
      />
      <TextField
        label={text.sessionsDir}
        value={client.sessionsDir}
        placeholder={text.sessionsDirHint}
        spellCheck={false}
        problem={at("sessionsDir")}
        onChange={(event) => onChange({ ...client, sessionsDir: event.currentTarget.value })}
      />
      <div className="flex flex-col gap-1.5 text-sm text-ink-soft">
        <label htmlFor={`${client.id}-capture`}>{text.capture}</label>
        <textarea
          id={`${client.id}-capture`}
          rows={3}
          value={client.capture}
          placeholder={text.captureHint}
          spellCheck={false}
          aria-invalid={captureProblem ? true : undefined}
          aria-describedby={captureProblem ? `${client.id}-capture-problem` : undefined}
          onChange={(event) => onChange({ ...client, capture: event.currentTarget.value })}
          className={`${fieldLook(Boolean(captureProblem))} font-mono text-xs leading-relaxed`}
        />
        {captureProblem && <FieldProblem id={`${client.id}-capture-problem`}>{captureProblem}</FieldProblem>}
      </div>
      <SketchButton
        variant="secondary"
        disabled={fields.some(Boolean)}
        onClick={onDone}
        className="min-h-9 self-end px-4 text-sm"
      >
        {text.done}
      </SketchButton>
    </div>
  );
}

function ClientCard({
  client,
  index,
  stage,
  running,
  preset,
  editing,
  problems,
  onEdit,
  onChange,
  onRemove,
}: {
  readonly client: ClientForm;
  readonly index: number;
  readonly stage: Stage;
  readonly running?: ClientStatus;
  readonly preset?: ClientPreset;
  readonly editing: boolean;
  readonly problems: Problems;
  readonly onEdit: (editing: boolean) => void;
  readonly onChange: (client: ClientForm) => void;
  readonly onRemove: () => void;
}) {
  const label = preset?.label ?? (client.name.trim() === "" ? text.custom : clientName(client.name.trim()));
  const ownProblems = Object.keys(problems).some((path) => path.startsWith(`clients[${index}]`));
  return (
    <motion.li
      layout
      initial={{ opacity: 0, y: -14, rotate: -2, scale: 0.96 }}
      animate={{ opacity: 1, y: 0, rotate: 0, scale: 1 }}
      exit={{ opacity: 0, scale: 0.94, transition: { duration: 0.18 } }}
      transition={{ type: "spring", stiffness: 380, damping: 26 }}
      className="relative isolate list-none px-4.5 pt-4.5 pb-4"
    >
      <Edge />
      <div className="flex items-center gap-3">
        <span className="-rotate-3">
          <ClientSticker client={client.name.trim()} size={22} />
        </span>
        <div className="min-w-0 flex-1">
          <h3 className="m-0 truncate text-base font-semibold">{label}</h3>
          <p className="m-0 font-mono text-xs text-ink-muted">{client.name}</p>
        </div>
        <StatusMarks client={client} stage={stage} running={running} />
        <MoreMenu
          label={copy.settings.more}
          items={[
            { label: text.edit, icon: <PencilDoodle className="text-forest" />, onSelect: () => onEdit(true) },
            { label: text.remove, icon: <BinDoodle />, tone: "danger", onSelect: onRemove },
          ]}
        />
      </div>
      {editing || ownProblems ? (
        <ClientEditor
          client={client}
          index={index}
          problems={problems}
          onChange={onChange}
          onDone={() => onEdit(false)}
        />
      ) : (
        <div className="mt-3.5 flex flex-col gap-1.5 text-ink-soft">
          <p className="m-0 flex min-w-0 items-center gap-2">
            <FileDoodle className="flex-none text-pencil" />
            <PathText path={client.contextFile} />
          </p>
          {client.sessionsDir.trim() !== "" && (
            <p className="m-0 flex min-w-0 items-center gap-2">
              <FolderDoodle className="flex-none text-pencil" />
              <PathText path={client.sessionsDir} />
            </p>
          )}
        </div>
      )}
      {stage !== "running" && (
        <p className="pen-enter m-0 mt-3 flex items-center gap-1.5 text-[13px] text-amber-ink">
          <ClockDoodle size={14} className="text-amber" />
          {stage === "unsaved" ? text.afterSave : text.afterRestart}
        </p>
      )}
      {client.nameFixed && editing && (
        <p className="m-0 mt-2 flex items-center gap-1.5 text-xs text-ink-muted">
          <LockDoodle size={12} />
          {text.nameLocked}
        </p>
      )}
    </motion.li>
  );
}

function AddClient({
  presets,
  taken,
  onAdd,
}: {
  readonly presets: readonly ClientPreset[];
  readonly taken: ReadonlySet<string>;
  readonly onAdd: (client: ClientForm) => void;
}) {
  const tile =
    "relative flex cursor-pointer flex-col items-center justify-center gap-2 rounded-sketch border-pen px-2 py-4 text-sm transition-[translate,box-shadow] duration-150 enabled:hover:-translate-y-0.5 enabled:hover:shadow-[2px_3px_0_var(--color-pencil-soft)] disabled:cursor-default disabled:opacity-50 motion-reduce:transition-none";
  return (
    <li className="list-none">
      <Bubble
        align="center"
        className="w-[min(34rem,calc(100vw-1rem))]"
        buttonClassName="flex min-h-32 w-full cursor-pointer flex-col items-center justify-center gap-2.5 rounded-sketch border-[1.8px] border-dashed border-pencil font-medium text-forest transition-[background-color,translate] duration-200 hover:-translate-y-0.5 hover:bg-forest-wash/50 motion-reduce:transition-none"
        label={
          <>
            <PlusDoodle size={26} />
            {text.add}
          </>
        }
      >
        {(close) => (
          <div>
            <h3 className="m-0 mb-3.5 font-serif text-lg font-semibold">{text.pick}</h3>
            <div className="grid grid-cols-[repeat(auto-fill,minmax(8.5rem,1fr))] gap-2.5">
              {presets.map((preset) => {
                const used = taken.has(preset.name);
                return (
                  <button
                    key={preset.name}
                    type="button"
                    disabled={used}
                    aria-label={used ? text.presetAdded(preset.label) : preset.label}
                    onClick={() => {
                      onAdd(newClient(preset));
                      close();
                    }}
                    className={`${tile} ${used ? "border-pencil-soft" : "border-pencil bg-sheet"}`}
                  >
                    <ClientIcon client={preset.name} tone="brand" size={26} />
                    {preset.label}
                    {used && <TickDoodle size={14} className="absolute top-2 right-2.5 text-forest" />}
                  </button>
                );
              })}
              <button
                type="button"
                onClick={() => {
                  onAdd(newClient());
                  close();
                }}
                className={`${tile} border-dashed border-pencil`}
              >
                <PencilDoodle size={26} className="text-forest" />
                {text.custom}
              </button>
            </div>
          </div>
        )}
      </Bubble>
    </li>
  );
}

/** The clients tacit looks after on this machine, each with where it stands, and the presets to add more. */
export function ClientsSection({
  clients,
  saved,
  presets,
  running,
  problems,
  onChange,
}: {
  readonly clients: readonly ClientForm[];
  readonly saved: readonly string[];
  readonly presets: readonly ClientPreset[];
  readonly running: readonly ClientStatus[] | undefined;
  readonly problems: Problems;
  readonly onChange: (clients: readonly ClientForm[]) => void;
}) {
  const [editing, setEditing] = useState<ReadonlySet<string>>(new Set());
  const edit = (id: string, on: boolean) =>
    setEditing((now) => {
      const next = new Set(now);
      if (on) {
        next.add(id);
      } else {
        next.delete(id);
      }
      return next;
    });
  const taken = new Set(clients.map((client) => client.name.trim()));
  const listProblem = problemAt(problems, "clients");

  return (
    <section aria-labelledby="settings-clients">
      <SectionHeading id="settings-clients" about={text.about}>
        {text.heading}
      </SectionHeading>
      {listProblem && (
        <p className="mb-4">
          <FieldProblem id="settings-clients-problem">{listProblem}</FieldProblem>
        </p>
      )}
      <ul className="m-0 grid grid-cols-[repeat(auto-fill,minmax(min(100%,18.5rem),1fr))] gap-6 p-0">
        <AnimatePresence initial={false}>
          {clients.map((client, index) => {
            const name = client.name.trim();
            const status = running?.find((item) => item.name === name);
            const stage: Stage = status ? "running" : saved.includes(name) ? "saved" : "unsaved";
            return (
              <ClientCard
                key={client.id}
                client={client}
                index={index}
                stage={stage}
                running={status}
                preset={presets.find((preset) => preset.name === name)}
                editing={editing.has(client.id)}
                problems={problems}
                onEdit={(on) => edit(client.id, on)}
                onChange={(next) => onChange(clients.map((item) => (item.id === client.id ? next : item)))}
                onRemove={() => onChange(clients.filter((item) => item.id !== client.id))}
              />
            );
          })}
        </AnimatePresence>
        <AddClient
          presets={presets}
          taken={taken}
          onAdd={(client) => {
            onChange([...clients, client]);
            if (!client.nameFixed) {
              edit(client.id, true);
            }
          }}
        />
      </ul>
    </section>
  );
}
