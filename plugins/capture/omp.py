#!/usr/bin/env python3
"""TacitContext reference capture plugin for Oh My Pi / omp (Capture Plugin Protocol v1.1).

Reads omp JSONL sessions (default ~/.omp/agent/sessions, overridable via
--sessions-dir), skips subagent directories (folders with a sibling
<folder>.jsonl), keeps meta(title, cwd) + user + assistant + action-only tool
summaries (shell commands and file edits), and emits NDJSON events on stdout.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import time
import unicodedata
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

ACTION_TOOLS = frozenset({"bash", "sh", "shell", "exec", "eval", "edit", "write", "patch", "delete", "notebookedit", "notebook_edit"})
COMMAND_KEYS = ("commandline", "command", "cmd")
PATH_KEYS = ("file_path", "filepath", "path", "notebook_path")
FALLBACK_KEYS = (*PATH_KEYS, "description")
CONTINUED_PREFIX = "this session is being continued from a previous conversation"
MIN_SINGLE_TURN_CHARS = 40

SYSTEM_REMINDER_RE = re.compile(r"<system-reminder>[\s\S]*?</system-reminder>")
SLASH_TAG_RE = re.compile(r"<(command-name|command-message|command-args)>([\s\S]*?)</\1>")
WHITESPACE_RE = re.compile(r"\s+")


def configure_stdio() -> None:
    if hasattr(sys.stdin, "reconfigure"):
        sys.stdin.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")


def emit(event: dict[str, Any]) -> None:
    sys.stdout.write(json.dumps(event, ensure_ascii=False) + "\n")


def iso_from_mtime(mtime_s: float) -> str:
    dt = datetime.fromtimestamp(mtime_s, tz=timezone.utc)
    return dt.strftime("%Y-%m-%dT%H:%M:%S.") + f"{dt.microsecond // 1000:03d}Z"


def clean_title(raw: str | None) -> str | None:
    if not raw or not raw.strip():
        return None
    chars: list[str] = []
    leading = True
    for ch in raw:
        if leading and (ch.isspace() or unicodedata.category(ch) == "Co"):
            continue
        leading = False
        chars.append(ch)
    cleaned = WHITESPACE_RE.sub(" ", "".join(chars)).strip()
    return cleaned or None


def replace_slash_commands(text: str) -> str:
    if "<command-name>" not in text:
        return text
    matches = list(SLASH_TAG_RE.finditer(text))
    if not matches:
        return text

    out: list[str] = []
    cursor = 0
    idx = 0
    while idx < len(matches):
        group_start = matches[idx].start()
        group_end = matches[idx].end()
        name: str | None = None
        args: str | None = None
        seen: set[str] = set()
        while idx < len(matches):
            cur = matches[idx]
            tag = cur.group(1)
            if seen and (text[group_end : cur.start()].strip() != "" or tag in seen):
                break
            seen.add(tag)
            if tag == "command-name":
                name = cur.group(2).strip().lstrip("/")
            elif tag == "command-args":
                args = cur.group(2).strip()
            group_end = cur.end()
            idx += 1

        out.append(text[cursor:group_start])
        if name is not None:
            parts: list[str] = []
            if name:
                parts.append("/" + name)
            if args:
                parts.append(args)
            out.append(" ".join(parts))
        else:
            out.append(text[group_start:group_end])
        cursor = group_end

    out.append(text[cursor:])
    return "".join(out)


def clean_user_text(raw: str) -> str | None:
    cleaned = replace_slash_commands(SYSTEM_REMINDER_RE.sub("", raw)).strip()
    if not cleaned or cleaned.lower().startswith(CONTINUED_PREFIX):
        return None
    return cleaned


def is_noise_assistant_text(text: str, has_tool_call: bool) -> bool:
    cleaned = text.strip()
    if not cleaned:
        return True
    if not any(ch.isalnum() for ch in cleaned):
        return True
    return has_tool_call and len(cleaned) == 1


def short_path(path: str | None, intent: str) -> str | None:
    if not path or not path.strip():
        return None
    flat = WHITESPACE_RE.sub(" ", path).strip()
    segments = [s.strip() for s in re.split(r"[/\\]+", flat) if s.strip() and not s.strip().endswith(":")]
    if not segments:
        return None
    filename = segments[-1]
    if filename.lower() in intent.lower():
        return None
    return f"{segments[-2]}/{filename}" if len(segments) >= 2 else filename


def tool_summary(name: str, arguments: Any, intent: str | None) -> str:
    head = name.strip() or "tool"
    fields = arguments if isinstance(arguments, dict) else {}
    lower_strings = {k.lower(): v for k, v in fields.items() if isinstance(v, str)}

    cmd = next((lower_strings[k] for k in COMMAND_KEYS if lower_strings.get(k, "").strip()), None)
    if cmd:
        line = WHITESPACE_RE.sub(" ", cmd).strip()
        if line:
            return f"{head}: {line}"

    clean_intent = WHITESPACE_RE.sub(" ", intent).strip() if isinstance(intent, str) and intent.strip() else ""
    if clean_intent:
        path = next((lower_strings[k] for k in PATH_KEYS if lower_strings.get(k, "").strip()), None)
        suffix = short_path(path, clean_intent)
        return f"{head}: {clean_intent} ({suffix})" if suffix else f"{head}: {clean_intent}"

    if head.lower() == "eval":
        title = lower_strings.get("title", "").strip()
        if title:
            return f"{head}: {WHITESPACE_RE.sub(' ', title).strip()}"
        for code_line in lower_strings.get("code", "").splitlines():
            line = WHITESPACE_RE.sub(" ", code_line).strip()
            if line:
                return f"{head}: {line}"
        return head

    arg = next((lower_strings[k] for k in FALLBACK_KEYS if lower_strings.get(k, "").strip()), None)
    if arg is None:
        arg = next((v for v in lower_strings.values() if v.strip() and "\n" not in v), None)
    if arg:
        line = WHITESPACE_RE.sub(" ", arg).strip()
        if line:
            return f"{head}: {line}"
    return head


def is_substantive(entries: list[dict[str, str]]) -> bool:
    users = [e["text"] for e in entries if e["role"] == "user"]
    assistants = [e["text"] for e in entries if e["role"] == "assistant"]
    tools = sum(1 for e in entries if e["role"] == "tool")
    if tools > 0 and (users or assistants):
        return True
    if not users or not assistants:
        return False
    if len(users) > 1 or len(assistants) > 1:
        return True
    return len(users[0]) + len(assistants[0]) > MIN_SINGLE_TURN_CHARS


def parse_session(path: Path, fallback_ts: str) -> tuple[dict[str, str], list[dict[str, str]]]:
    entries: list[dict[str, str]] = []
    title: str | None = None
    cwd: str | None = None
    last_ts = fallback_ts

    with path.open("r", encoding="utf-8", errors="replace") as handle:
        for raw_line in handle:
            line = raw_line.strip()
            if not line:
                continue
            try:
                record = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(record, dict):
                continue

            rec_ts = record.get("timestamp")
            if isinstance(rec_ts, str) and rec_ts.strip():
                last_ts = rec_ts.strip()

            rec_type = record.get("type")
            if rec_type == "session":
                rec_cwd = record.get("cwd")
                if isinstance(rec_cwd, str) and rec_cwd.strip():
                    cwd = rec_cwd.strip()
                continue
            if rec_type in ("title", "title_change"):
                cand = clean_title(record.get("title"))
                if cand:
                    title = cand
                continue
            if rec_type != "message":
                continue

            message = record.get("message")
            if not isinstance(message, dict) or "content" not in message:
                continue
            role = message.get("role")
            if role not in ("user", "assistant"):
                continue
            content = message["content"]
            has_tool_call = role == "assistant" and isinstance(content, list) and any(
                isinstance(block, dict) and block.get("type") == "toolCall" for block in content
            )

            def add_text(text_val: Any) -> None:
                if not isinstance(text_val, str) or not text_val.strip():
                    return
                if role == "assistant":
                    cleaned = text_val.strip()
                    if not is_noise_assistant_text(cleaned, has_tool_call):
                        entries.append({"ts": last_ts, "role": "assistant", "text": cleaned})
                else:
                    cleaned = clean_user_text(text_val)
                    if cleaned:
                        entries.append({"ts": last_ts, "role": "user", "text": cleaned})

            if isinstance(content, str):
                add_text(content)
            elif isinstance(content, list):
                for block in content:
                    if not isinstance(block, dict):
                        continue
                    btype = block.get("type")
                    if btype == "text":
                        add_text(block.get("text"))
                    elif btype == "toolCall" and role == "assistant":
                        tname = block.get("name")
                        if isinstance(tname, str) and tname.strip().lower() in ACTION_TOOLS:
                            entries.append(
                                {
                                    "ts": last_ts,
                                    "role": "tool",
                                    "summary": tool_summary(tname, block.get("arguments"), block.get("intent")),
                                }
                            )

    meta: dict[str, str] = {}
    if title:
        meta["title"] = title
    if cwd:
        meta["cwd"] = cwd
    return meta, entries


def discover(sessions_dir: Path) -> list[Path]:
    found: list[Path] = []
    for root, dirs, files in os.walk(sessions_dir):
        root_path = Path(root)
        # omp keeps subagent logs in a folder named after the parent session file; prune whole subtrees in place.
        dirs[:] = [d for d in dirs if not (root_path / (d + ".jsonl")).is_file()]
        for name in sorted(files):
            if name.endswith(".jsonl"):
                found.append(root_path / name)
    return found


def parse_sessions_dir(argv: list[str] | None = None) -> Path:
    parser = argparse.ArgumentParser(description="TacitContext reference capture plugin for Oh My Pi (omp).")
    parser.add_argument("--sessions-dir", help="Override default sessions directory (~/.omp/agent/sessions).")
    args = parser.parse_args(argv)
    if args.sessions_dir is not None:
        raw = args.sessions_dir.strip()
        if not raw:
            parser.error("--sessions-dir must not be empty.")
        return Path(raw).expanduser()
    return Path.home() / ".omp" / "agent" / "sessions"


def main() -> int:
    configure_stdio()
    sessions_dir = parse_sessions_dir()
    raw_in = sys.stdin.read()
    if not raw_in.strip():
        return 0
    req = json.loads(raw_in)
    if not sessions_dir.is_dir():
        return 0

    idle_ns = max(0, int(req.get("idleMinutes", 5))) * 60 * 1_000_000_000
    force = bool(req.get("force", False))
    known: dict[str, str] = req.get("known") or {}
    now_ns = time.time_ns()
    waiting = 0

    for path in discover(sessions_dir):
        try:
            st = path.stat()
        except OSError:
            continue
        if not force and (now_ns - st.st_mtime_ns) < idle_ns:
            waiting += 1
            continue

        rel = path.relative_to(sessions_dir).as_posix()
        cursor = f"{st.st_mtime_ns}:{st.st_size}"
        if known.get(rel) == cursor:
            continue

        try:
            meta, entries = parse_session(path, iso_from_mtime(st.st_mtime))
        except OSError as exc:
            sys.stderr.write(f"Skipped {path}: {exc}\n")
            continue

        if not is_substantive(entries):
            emit({"type": "skip", "key": rel, "cursor": cursor})
            continue

        event: dict[str, Any] = {
            "type": "session",
            "key": rel,
            "id": path.stem,
            "cursor": cursor,
            "entries": entries,
        }
        if meta:
            event["meta"] = meta
        emit(event)

    if waiting > 0:
        emit({"type": "waiting", "count": waiting})
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
