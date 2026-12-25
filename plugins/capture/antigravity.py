#!/usr/bin/env python3
"""TacitContext reference capture plugin for Antigravity (Capture Plugin Protocol v1.1).

Reads Antigravity conversation transcripts (default ~/.gemini/antigravity-cli/brain,
overridable via --sessions-dir), enriches title/cwd and subagent status from the
sibling conversation_summaries.db when present, keeps meta(title, cwd) + user +
assistant + action-only tool summaries, and emits NDJSON events on stdout.
"""

from __future__ import annotations

import argparse
import json
import re
import sqlite3
import sys
import time
import unicodedata
from datetime import datetime, timezone
from pathlib import Path
from typing import Any
from urllib.parse import unquote, urlparse

ACTION_TOOLS = frozenset(
    {
        "run_command",
        "write_file",
        "edit_file",
        "write_to_file",
        "replace_file_content",
        "multi_replace_file_content",
        "delete_file",
    }
)
COMMAND_KEYS = ("commandline", "command", "cmd")
PATH_KEYS = ("path", "absolutepath", "targetfile", "file_path", "filepath")
MIN_SINGLE_TURN_CHARS = 40

USER_REQUEST_RE = re.compile(r"<USER_REQUEST>\s*([\s\S]*?)\s*</USER_REQUEST>")
METADATA_TAG_RE = re.compile(r"<(ADDITIONAL_METADATA|USER_SETTINGS_CHANGE)>[\s\S]*?</\1>")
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


def file_uri_to_path(uri: str) -> str | None:
    parsed = urlparse(uri)
    if parsed.scheme != "file":
        return None
    path = unquote(parsed.path)
    netloc = unquote(parsed.netloc)
    if netloc and netloc.lower() != "localhost":
        if len(netloc) == 2 and netloc[1] == ":":
            return f"{netloc}{path}".strip() or None
        return f"//{netloc}{path}".strip() or None
    # Windows file:///C:/Users/... has a leading slash before the drive letter.
    if len(path) >= 3 and path[0] == "/" and path[2] == ":":
        path = path[1:]
    return path.strip() or None


def load_summaries(sessions_dir: Path) -> dict[str, dict[str, Any]]:
    db_path = sessions_dir.resolve().parent / "conversation_summaries.db"
    if not db_path.is_file():
        return {}
    result: dict[str, dict[str, Any]] = {}
    try:
        conn = sqlite3.connect(f"{db_path.resolve().as_uri()}?mode=ro", uri=True, timeout=2.0)
        try:
            rows = conn.execute(
                "SELECT conversation_id, title, workspace_uris, parent_conversation_id, nesting_depth "
                "FROM conversation_summaries"
            ).fetchall()
        finally:
            conn.close()
    except sqlite3.Error as exc:
        sys.stderr.write(f"Could not read {db_path}: {exc}\n")
        return {}

    for conv_id, title, workspace_uris, parent_id, nesting_depth in rows:
        if not isinstance(conv_id, str) or not conv_id:
            continue
        cwd: str | None = None
        if isinstance(workspace_uris, str) and workspace_uris.strip():
            try:
                uris = json.loads(workspace_uris)
            except json.JSONDecodeError:
                uris = []
            if isinstance(uris, list):
                for item in uris:
                    if isinstance(item, str):
                        cwd = file_uri_to_path(item)
                        if cwd:
                            break
        is_subagent = bool(parent_id) or (isinstance(nesting_depth, int) and nesting_depth > 0)
        result[conv_id] = {
            "title": clean_title(title if isinstance(title, str) else None),
            "cwd": cwd,
            "is_subagent": is_subagent,
        }
    return result


def unwrap_object(value: Any) -> dict[str, Any]:
    if isinstance(value, dict):
        return value
    if isinstance(value, str) and value.lstrip().startswith("{"):
        try:
            parsed = json.loads(value)
            if isinstance(parsed, dict):
                return parsed
        except json.JSONDecodeError:
            pass
    return {}


def strip_outer_quotes(text: str | None) -> str | None:
    if not text or not text.strip():
        return None
    trimmed = text.strip()
    if len(trimmed) >= 2 and trimmed[0] == '"' and trimmed[-1] == '"':
        trimmed = trimmed[1:-1].strip()
    return trimmed or None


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


def tool_summary(name: str, raw_args: Any) -> str:
    head = name.strip() or "tool"
    fields = unwrap_object(raw_args)
    lower_strings = {k.lower(): v for k, v in fields.items() if isinstance(v, str)}

    cmd = next((lower_strings[k] for k in COMMAND_KEYS if lower_strings.get(k, "").strip()), None)
    if cmd:
        line = WHITESPACE_RE.sub(" ", cmd).strip()
        if line:
            return f"{head}: {line}"

    summary = strip_outer_quotes(lower_strings.get("toolsummary"))
    clean_intent = WHITESPACE_RE.sub(" ", summary).strip() if summary else ""
    if clean_intent:
        path = next((lower_strings[k] for k in PATH_KEYS if lower_strings.get(k, "").strip()), None)
        suffix = short_path(path, clean_intent)
        return f"{head}: {clean_intent} ({suffix})" if suffix else f"{head}: {clean_intent}"

    arg = next((lower_strings[k] for k in PATH_KEYS if lower_strings.get(k, "").strip()), None)
    if arg is None:
        arg = next((v for v in lower_strings.values() if v.strip() and "\n" not in v), None)
    if arg:
        line = WHITESPACE_RE.sub(" ", arg).strip()
        if line:
            return f"{head}: {line}"
    return head


def extract_user_request(content: str | None) -> str | None:
    if not content:
        return None
    match = USER_REQUEST_RE.search(content)
    cleaned = match.group(1).strip() if match else METADATA_TAG_RE.sub("", content).strip()
    return cleaned or None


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


def parse_session(path: Path, fallback_ts: str) -> list[dict[str, str]]:
    entries: list[dict[str, str]] = []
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

            rec_ts = record.get("created_at")
            if isinstance(rec_ts, str) and rec_ts.strip():
                last_ts = rec_ts.strip()

            rec_type = record.get("type")
            if rec_type == "USER_INPUT":
                text = extract_user_request(record.get("content") if isinstance(record.get("content"), str) else None)
                if text:
                    entries.append({"ts": last_ts, "role": "user", "text": text})
            elif rec_type == "PLANNER_RESPONSE":
                content = record.get("content")
                if isinstance(content, str) and content.strip():
                    entries.append({"ts": last_ts, "role": "assistant", "text": content.strip()})
                tool_calls = record.get("tool_calls")
                if isinstance(tool_calls, list):
                    for call in tool_calls:
                        if not isinstance(call, dict):
                            continue
                        tname = call.get("name")
                        if isinstance(tname, str) and tname.strip().lower() in ACTION_TOOLS:
                            entries.append(
                                {"ts": last_ts, "role": "tool", "summary": tool_summary(tname, call.get("args"))}
                            )

    return entries


def discover(sessions_dir: Path) -> list[tuple[str, Path]]:
    found: list[tuple[str, Path]] = []
    try:
        entries = sorted(sessions_dir.iterdir(), key=lambda p: p.name)
    except OSError:
        return found
    for entry in entries:
        try:
            if not entry.is_dir():
                continue
            logs = entry / ".system_generated" / "logs"
            full = logs / "transcript_full.jsonl"
            target = full if full.is_file() else logs / "transcript.jsonl"
            if target.is_file():
                found.append((entry.name, target))
        except OSError:
            continue
    return found


def parse_sessions_dir(argv: list[str] | None = None) -> Path:
    parser = argparse.ArgumentParser(description="TacitContext reference capture plugin for Antigravity.")
    parser.add_argument(
        "--sessions-dir",
        help="Override default sessions directory (~/.gemini/antigravity-cli/brain).",
    )
    args = parser.parse_args(argv)
    if args.sessions_dir is not None:
        raw = args.sessions_dir.strip()
        if not raw:
            parser.error("--sessions-dir must not be empty.")
        return Path(raw).expanduser()
    return Path.home() / ".gemini" / "antigravity-cli" / "brain"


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
    summaries = load_summaries(sessions_dir)
    now_ns = time.time_ns()
    waiting = 0

    for conv_id, path in discover(sessions_dir):
        try:
            st = path.stat()
        except OSError:
            continue
        if not force and (now_ns - st.st_mtime_ns) < idle_ns:
            waiting += 1
            continue

        # Include filename in cursor so upgrading from transcript.jsonl to transcript_full.jsonl re-captures.
        cursor = f"{path.name}:{st.st_mtime_ns}:{st.st_size}"
        if known.get(conv_id) == cursor:
            continue

        info = summaries.get(conv_id)
        if info and info.get("is_subagent"):
            emit({"type": "skip", "key": conv_id, "cursor": cursor})
            continue

        try:
            entries = parse_session(path, iso_from_mtime(st.st_mtime))
        except OSError as exc:
            sys.stderr.write(f"Skipped {path}: {exc}\n")
            continue

        if not is_substantive(entries):
            emit({"type": "skip", "key": conv_id, "cursor": cursor})
            continue

        meta: dict[str, str] = {}
        if info:
            if info.get("title"):
                meta["title"] = info["title"]
            if info.get("cwd"):
                meta["cwd"] = info["cwd"]

        event: dict[str, Any] = {
            "type": "session",
            "key": conv_id,
            "id": conv_id,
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
