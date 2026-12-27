import { ChevronDown, ChevronRight, Wrench } from "lucide-react";
import { memo, useState } from "react";
import { ClientIcon } from "@/components/ClientIcon";
import { MarkdownView } from "@/components/MarkdownView";
import { clientDisplayName, copy } from "@/copy";
import { formatClock } from "@/lib/format";
import { cn } from "@/lib/utils";
import type { ParsedTurn } from "./transcript";

const t = copy.raw;
const USER_COLLAPSE_CHARS = 520;
const USER_COLLAPSE_LINES = 10;

function isLongUserText(text: string): boolean {
  if (text.length > USER_COLLAPSE_CHARS) {
    return true;
  }
  let lines = 1;
  for (let i = 0; i < text.length; i++) {
    if (text.charCodeAt(i) === 10) {
      lines += 1;
      if (lines > USER_COLLAPSE_LINES) {
        return true;
      }
    }
  }
  return false;
}

export const ToolGroupRow = memo(function ToolGroupRow({
  groupId,
  turns,
  open,
  onToggle,
}: {
  readonly groupId: number;
  readonly turns: readonly ParsedTurn[];
  readonly open: boolean;
  readonly onToggle: (groupId: number, nextOpen: boolean) => void;
}) {
  const first = turns[0];
  const last = turns[turns.length - 1];
  const preview = first?.summary ?? first?.text ?? first?.rawLine ?? "";
  const firstTime = first?.ts ? formatClock(first.ts) : "";
  const lastTime = last?.ts ? formatClock(last.ts) : "";
  const timeLabel =
    firstTime && lastTime && firstTime !== lastTime ? `${firstTime}–${lastTime}` : firstTime || lastTime || null;

  return (
    <li className="turn-row-virtual min-w-0">
      <details
        className="raw-tool-group group min-w-0 rounded-2xl bg-surface/65 text-xs text-muted-foreground transition-colors open:bg-surface/75 hover:bg-surface/85"
        open={open}
        onToggle={(event) => {
          const nextOpen = event.currentTarget.open;
          if (nextOpen !== open) {
            onToggle(groupId, nextOpen);
          }
        }}
      >
        <summary className="flex cursor-pointer items-center gap-2 rounded-2xl px-3.5 py-2 select-none focus-visible:outline-2 focus-visible:outline-ring">
          <ChevronRight
            className="size-3.5 shrink-0 text-muted-foreground/75 transition-transform duration-150 group-open:rotate-90"
            aria-hidden="true"
          />
          <Wrench className="size-3.5 shrink-0 opacity-70" aria-hidden="true" />
          <span className="shrink-0 font-medium text-foreground/80">{t.toolGroupSummary(turns.length)}</span>
          {preview && (
            <span className="min-w-0 flex-1 truncate font-mono text-[11.5px] text-muted-foreground/80">{preview}</span>
          )}
          {timeLabel && <span className="shrink-0 font-mono text-[11px] tabular-nums">{timeLabel}</span>}
        </summary>
        <ul className="divide-y divide-border/40 border-t border-border/45 px-3.5 py-1 font-mono text-[11.5px]">
          {turns.map((turn, idx) => (
            <li key={idx} className="flex items-start gap-2.5 py-1.5">
              <span className="min-w-0 flex-1 leading-relaxed [overflow-wrap:anywhere] text-foreground/80">
                {turn.summary ?? turn.text ?? turn.rawLine}
              </span>
              {turn.ts && (
                <span className="shrink-0 text-[11px] text-muted-foreground/80 tabular-nums">
                  {formatClock(turn.ts)}
                </span>
              )}
            </li>
          ))}
        </ul>
      </details>
    </li>
  );
});

export const TranscriptTurnRow = memo(function TranscriptTurnRow({
  entryId,
  turn,
  client,
}: {
  readonly entryId: number;
  readonly turn: ParsedTurn;
  readonly client: string | null;
}) {
  const isUser = turn.role === "user";
  const isAssistant = turn.role === "assistant";
  const roleLabel = isAssistant && client ? clientDisplayName(client) : (t.roles[turn.role] ?? turn.role);
  const text = turn.text ?? "";
  const collapsible = isUser && isLongUserText(text);
  const [expanded, setExpanded] = useState(false);

  return (
    <li
      data-turn-id={entryId}
      data-line={turn.lineNumber}
      className={cn(
        "turn-row-virtual flex min-w-0 scroll-mt-4 flex-col gap-2",
        isUser ? "rounded-2xl bg-surface/85 px-4.5 py-3.5" : "px-1 py-0.5",
      )}
    >
      <div className="flex items-center justify-between gap-2 text-xs text-muted-foreground">
        <span className="inline-flex items-center gap-1.5 font-medium text-foreground/80">
          {isAssistant && client && <ClientIcon client={client} className="size-3.5" />}
          <span>{roleLabel}</span>
        </span>
        {turn.ts && <span className="font-mono text-[11px] tabular-nums">{formatClock(turn.ts)}</span>}
      </div>
      {isUser ? (
        <div className="flex flex-col gap-2">
          <div className={cn(collapsible && !expanded && "relative max-h-48 overflow-hidden")}>
            <p className="text-[14.5px] leading-relaxed [overflow-wrap:anywhere] whitespace-pre-wrap text-foreground">
              {text}
            </p>
            {collapsible && !expanded && (
              <div
                aria-hidden="true"
                className="pointer-events-none absolute inset-x-0 bottom-0 h-14 bg-gradient-to-t from-surface to-transparent"
              />
            )}
          </div>
          {collapsible && (
            <button
              type="button"
              aria-expanded={expanded}
              onClick={() => setExpanded((prev) => !prev)}
              className="pressable inline-flex items-center gap-1 self-start rounded-full px-2 py-0.5 text-xs font-medium text-muted-foreground transition-colors hover:bg-muted/75 hover:text-foreground"
            >
              <ChevronDown
                className={cn("size-3.5 transition-transform duration-150", expanded && "rotate-180")}
                aria-hidden="true"
              />
              <span>{expanded ? t.collapseUserText : t.expandUserText}</span>
            </button>
          )}
        </div>
      ) : (
        <MarkdownView markdown={text} compactHeadings className="text-[14.5px]" />
      )}
    </li>
  );
});
