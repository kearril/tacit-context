#!/usr/bin/env python3
"""Fixture tests for the three official reference capture plugins."""

from __future__ import annotations

import importlib.util
import io
import json
import os
import sqlite3
import subprocess
import sys
import tempfile
import time
import types
import unittest
from pathlib import Path
from unittest import mock

PLUGINS_DIR = Path(__file__).resolve().parent
_MODULE_CACHE: dict[str, types.ModuleType] = {}


def load_plugin_module(script: str) -> types.ModuleType:
    mod = _MODULE_CACHE.get(script)
    if mod is None:
        mod_name = f"capture_plugin_{Path(script).stem}"
        spec = importlib.util.spec_from_file_location(mod_name, PLUGINS_DIR / script)
        assert spec is not None and spec.loader is not None
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        _MODULE_CACHE[script] = mod
    return mod


def run_plugin_in_process_raw(
    script: str,
    payload: dict,
    args: list[str] | None = None,
    env: dict[str, str] | None = None,
) -> tuple[int, str, str]:
    mod = load_plugin_module(script)
    stdin = io.StringIO(json.dumps(payload))
    stdout = io.StringIO()
    stderr = io.StringIO()
    argv = [str(PLUGINS_DIR / script), *(args or [])]
    env_ctx = mock.patch.dict(os.environ, env, clear=True) if env is not None else mock.patch.dict(os.environ, {}, clear=False)
    with (
        env_ctx,
        mock.patch.object(sys, "argv", argv),
        mock.patch.object(sys, "stdin", stdin),
        mock.patch.object(sys, "stdout", stdout),
        mock.patch.object(sys, "stderr", stderr),
    ):
        try:
            code = mod.main()
        except SystemExit as exc:
            code = exc.code if isinstance(exc.code, int) else (1 if exc.code else 0)
    return code, stdout.getvalue(), stderr.getvalue()


def run_plugin_in_process(
    script: str,
    payload: dict,
    args: list[str] | None = None,
    env: dict[str, str] | None = None,
) -> list[dict]:
    returncode, stdout, stderr = run_plugin_in_process_raw(script, payload, args=args, env=env)
    if returncode != 0:
        raise AssertionError(f"{script} failed ({returncode}): {stderr}")
    return [json.loads(line) for line in stdout.splitlines() if line.strip()]


def run_plugin_raw(
    script: str,
    payload: dict,
    args: list[str] | None = None,
    env: dict[str, str] | None = None,
) -> subprocess.CompletedProcess[str]:
    cmd = [sys.executable, str(PLUGINS_DIR / script), *(args or [])]
    return subprocess.run(
        cmd,
        input=json.dumps(payload),
        text=True,
        capture_output=True,
        check=False,
        encoding="utf-8",
        env=env,
    )


def run_plugin(
    script: str,
    payload: dict,
    args: list[str] | None = None,
    env: dict[str, str] | None = None,
) -> list[dict]:
    proc = run_plugin_raw(script, payload, args=args, env=env)
    if proc.returncode != 0:
        raise AssertionError(f"{script} failed ({proc.returncode}): {proc.stderr}")
    return [json.loads(line) for line in proc.stdout.splitlines() if line.strip()]


def isolated_home_env(home: Path) -> dict[str, str]:
    env = os.environ.copy()
    env["HOME"] = str(home)
    env["USERPROFILE"] = str(home)
    return env


def make_old(path: Path, seconds_ago: int = 600) -> None:
    ts = time.time() - seconds_ago
    os.utime(path, (ts, ts))


class ReferencePluginTests(unittest.TestCase):
    def test_claude_extracts_action_tools_cleans_noise_skips_subagents_and_known(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            proj = root / "my-app"
            proj.mkdir()

            main_file = proj / "sess-1.jsonl"
            main_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "ai-title", "aiTitle": "\ue0b0 AI generated title"}),
                        json.dumps({"type": "custom-title", "customTitle": "Fix SQLite lock"}),
                        json.dumps(
                            {
                                "type": "user",
                                "cwd": "/work/my-app",
                                "timestamp": "2026-11-12T10:00:00Z",
                                "message": {
                                    "content": "<system-reminder>ignore</system-reminder><command-name>review</command-name><command-args>src/db.cs</command-args>"
                                },
                            }
                        ),
                        json.dumps(
                            {
                                "type": "assistant",
                                "timestamp": "2026-11-12T10:00:05Z",
                                "message": {
                                    "content": [
                                        {"type": "thinking", "thinking": "secret internal monologue"},
                                        {"type": "tool_use", "name": "Read", "input": {"file_path": "/work/my-app/src/db.cs"}},
                                        {"type": "tool_use", "name": "Grep", "input": {"pattern": "WAL"}},
                                        {
                                            "type": "tool_use",
                                            "name": "Edit",
                                            "input": {"file_path": "/work/my-app/src/db.cs", "description": "Disable pooling"},
                                        },
                                        {"type": "tool_use", "name": "Bash", "input": {"command": "dotnet test"}},
                                        {"type": "text", "text": "Disabled SQLite connection pooling and verified tests."},
                                    ]
                                },
                            }
                        ),
                        json.dumps(
                            {
                                "type": "user",
                                "isSidechain": True,
                                "timestamp": "2026-11-12T10:00:06Z",
                                "message": {"content": "Subagent sidechain turn"},
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(main_file)

            sub_dir = proj / "subagents"
            sub_dir.mkdir()
            sub_file = sub_dir / "agent-1.jsonl"
            sub_file.write_text(main_file.read_text(encoding="utf-8"), encoding="utf-8")
            make_old(sub_file)

            tiny_file = proj / "tiny.jsonl"
            tiny_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "user", "timestamp": "2026-11-12T10:01:00Z", "message": {"content": "hi"}}),
                        json.dumps({"type": "assistant", "timestamp": "2026-11-12T10:01:01Z", "message": {"content": "hello"}}),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(tiny_file)

            active_file = proj / "active.jsonl"
            active_file.write_text(main_file.read_text(encoding="utf-8"), encoding="utf-8")

            events = run_plugin(
                "claude.py",
                {
                    "version": "1.1",
                    "client": "claude",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": {},
                },
                args=["--sessions-dir", str(root)],
            )

            sessions = [e for e in events if e["type"] == "session"]
            skips = [e for e in events if e["type"] == "skip"]
            waiting = [e for e in events if e["type"] == "waiting"]

            self.assertEqual(len(sessions), 1)
            sess = sessions[0]
            self.assertEqual(sess["id"], "sess-1")
            self.assertEqual(sess["meta"], {"title": "Fix SQLite lock", "cwd": "/work/my-app"})
            self.assertEqual([e["role"] for e in sess["entries"]], ["user", "tool", "tool", "assistant"])
            self.assertEqual(sess["entries"][0]["text"], "/review src/db.cs")
            self.assertEqual(sess["entries"][1]["summary"], "Edit: Disable pooling (src/db.cs)")
            self.assertEqual(sess["entries"][2]["summary"], "Bash: dotnet test")
            self.assertNotIn("secret internal monologue", json.dumps(sess))

            self.assertEqual(len(skips), 1)
            self.assertEqual(skips[0]["key"], "my-app/tiny.jsonl")
            self.assertEqual(waiting, [{"type": "waiting", "count": 1}])

            # Incremental re-run with known cursors emits only waiting (in-process).
            known = {sess["key"]: sess["cursor"], skips[0]["key"]: skips[0]["cursor"]}
            second = run_plugin_in_process(
                "claude.py",
                {
                    "version": "1.1",
                    "client": "claude",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": known,
                },
                args=["--sessions-dir", str(root)],
            )
            self.assertEqual(second, [{"type": "waiting", "count": 1}])

            # Tool-only assistant turns are retained without requiring assistant prose.
            tool_only_root = root / "tool-only-projects"
            tool_only_proj = tool_only_root / "-work-my-app"
            tool_only_proj.mkdir(parents=True)
            tool_only_file = tool_only_proj / "tool-only.jsonl"
            tool_only_file.write_text(
                "\n".join(
                    [
                        json.dumps(
                            {
                                "type": "user",
                                "timestamp": "2026-11-12T10:00:00Z",
                                "cwd": "/work/my-app",
                                "message": {"role": "user", "content": "Run tests"},
                            }
                        ),
                        json.dumps(
                            {
                                "type": "assistant",
                                "timestamp": "2026-11-12T10:00:02Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {"type": "tool_use", "name": "Bash", "input": {"command": "dotnet test"}},
                                    ],
                                },
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(tool_only_file)

            tool_events = run_plugin_in_process(
                "claude.py",
                {
                    "version": "1.1",
                    "client": "claude",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": {},
                },
                args=["--sessions-dir", str(tool_only_root)],
            )
            tool_sessions = [e for e in tool_events if e["type"] == "session"]
            self.assertEqual(len(tool_sessions), 1)
            self.assertEqual([e["role"] for e in tool_sessions[0]["entries"]], ["user", "tool"])

    def test_omp_extracts_meta_action_tools_and_skips_subagent_folder(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            parent_file = root / "session-a.jsonl"
            parent_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "session", "cwd": "/work/my-app", "timestamp": "2026-11-12T11:00:00Z"}),
                        json.dumps({"type": "title_change", "title": "\uf02d Refactor search"}),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:01Z",
                                "message": {
                                    "role": "user",
                                    "content": "<system-reminder>skip</system-reminder>Split raw search into fast and full modes.",
                                },
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:05Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {"type": "thinking", "thinking": "hidden"},
                                        {"type": "toolCall", "name": "read", "arguments": {"path": "src/Search.cs"}},
                                        {
                                            "type": "toolCall",
                                            "name": "edit",
                                            "intent": "Add fast FTS query",
                                            "arguments": {"path": "src/Search.cs"},
                                        },
                                        {"type": "text", "text": "Implemented --fast FTS5 mode."},
                                    ],
                                },
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(parent_file)

            sub_folder = root / "session-a" / "nested"
            sub_folder.mkdir(parents=True)
            sub_file = sub_folder / "child.jsonl"
            sub_file.write_text(parent_file.read_text(encoding="utf-8"), encoding="utf-8")
            make_old(sub_file)

            events = run_plugin(
                "omp.py",
                {
                    "version": "1.1",
                    "client": "omp",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": {},
                },
                args=["--sessions-dir", str(root)],
            )
            self.assertEqual(len(events), 1)
            sess = events[0]
            self.assertEqual(sess["type"], "session")
            self.assertEqual(sess["meta"], {"title": "Refactor search", "cwd": "/work/my-app"})
            self.assertEqual([e["role"] for e in sess["entries"]], ["user", "tool", "assistant"])
            self.assertEqual(sess["entries"][1]["summary"], "edit: Add fast FTS query (src/Search.cs)")

            second = run_plugin_in_process(
                "omp.py",
                {
                    "version": "1.1",
                    "client": "omp",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": {sess["key"]: sess["cursor"]},
                },
                args=["--sessions-dir", str(root)],
            )
            self.assertEqual(second, [])

    def test_omp_filters_placeholder_text_and_summarizes_eval(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            session_file = root / "eval-and-noise.jsonl"
            session_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "session", "cwd": "/work/my-app", "timestamp": "2026-11-12T11:00:00Z"}),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:01Z",
                                "message": {"role": "user", "content": "Check placeholder noise filtering and eval summaries in omp sessions."},
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:02Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {"type": "text", "text": "."},
                                        {
                                            "type": "toolCall",
                                            "name": "eval",
                                            "intent": "Fetch release notes",
                                            "arguments": {"language": "js", "code": "await fetch('https://example.test/releases')"},
                                        },
                                        {"type": "toolCall", "name": "task", "intent": "Delegate work", "arguments": {}},
                                    ],
                                },
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:03Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {"type": "text", "text": "점"},
                                        {"type": "toolCall", "name": "bash", "arguments": {"command": "echo ok"}},
                                    ],
                                },
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:04Z",
                                "message": {"role": "assistant", "content": [{"type": "text", "text": "..."}]},
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:05Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {"type": "text", "text": ".."},
                                        {
                                            "type": "toolCall",
                                            "name": "eval",
                                            "arguments": {"language": "py", "code": "print(1)", "title": "Run local probe"},
                                        },
                                    ],
                                },
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:06Z",
                                "message": {"role": "assistant", "content": [{"type": "text", "text": "好"}]},
                            }
                        ),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:07Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {"type": "text", "text": "Done"},
                                        {
                                            "type": "toolCall",
                                            "name": "eval",
                                            "arguments": {"language": "js", "code": "const out={};\nconsole.log(out)"},
                                        },
                                    ],
                                },
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(session_file)

            events = run_plugin_in_process(
                "omp.py",
                {
                    "version": "1.1",
                    "client": "omp",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": {},
                },
                args=["--sessions-dir", str(root)],
            )
            self.assertEqual(len(events), 1)
            self.assertEqual(
                events[0]["entries"],
                [
                    {
                        "ts": "2026-11-12T11:00:01Z",
                        "role": "user",
                        "text": "Check placeholder noise filtering and eval summaries in omp sessions.",
                    },
                    {"ts": "2026-11-12T11:00:02Z", "role": "tool", "summary": "eval: Fetch release notes"},
                    {"ts": "2026-11-12T11:00:03Z", "role": "tool", "summary": "bash: echo ok"},
                    {"ts": "2026-11-12T11:00:05Z", "role": "tool", "summary": "eval: Run local probe"},
                    {"ts": "2026-11-12T11:00:06Z", "role": "assistant", "text": "好"},
                    {"ts": "2026-11-12T11:00:07Z", "role": "assistant", "text": "Done"},
                    {"ts": "2026-11-12T11:00:07Z", "role": "tool", "summary": "eval: const out={};"},
                ],
            )

    def test_antigravity_uses_summaries_db_for_meta_and_subagent_filtering(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            # Include '#' in the parent directory name to verify SQLite URI percent-encoding.
            base = Path(tmp) / "agy#profile"
            brain = base / "brain"
            brain.mkdir(parents=True)

            db_path = base / "conversation_summaries.db"
            conn = sqlite3.connect(db_path)
            conn.execute(
                """
                CREATE TABLE conversation_summaries (
                    conversation_id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    workspace_uris TEXT NOT NULL,
                    parent_conversation_id TEXT NOT NULL,
                    nesting_depth INTEGER NOT NULL
                )
                """
            )
            conn.execute(
                "INSERT INTO conversation_summaries VALUES (?, ?, ?, ?, ?)",
                ("conv-main", "Tune chunker", '["file:///work/my-app"]', "", 0),
            )
            conn.execute(
                "INSERT INTO conversation_summaries VALUES (?, ?, ?, ?, ?)",
                ("conv-sub", "Subagent task", '["file:///work/my-app"]', "conv-main", 1),
            )
            conn.commit()
            conn.close()

            def write_conv(conv_id: str, filename: str, lines: list[dict]) -> Path:
                logs = brain / conv_id / ".system_generated" / "logs"
                logs.mkdir(parents=True)
                fp = logs / filename
                fp.write_text("\n".join(json.dumps(x) for x in lines) + "\n", encoding="utf-8")
                make_old(fp)
                return fp

            write_conv(
                "conv-main",
                "transcript_full.jsonl",
                [
                    {
                        "type": "USER_INPUT",
                        "created_at": "2026-11-12T12:00:00Z",
                        "content": "<USER_REQUEST> Fold consecutive tools in raw chunks. </USER_REQUEST><ADDITIONAL_METADATA>time</ADDITIONAL_METADATA>",
                    },
                    {
                        "type": "PLANNER_RESPONSE",
                        "created_at": "2026-11-12T12:00:08Z",
                        "thinking": "internal thought",
                        "content": "Updated chunker to collapse consecutive tools.",
                        "tool_calls": [
                            {"name": "read_file", "args": '{"Path": "/work/my-app/Chunker.cs"}'},
                            {
                                "name": "edit_file",
                                "args": json.dumps({"Path": "/work/my-app/Chunker.cs", "toolSummary": '"Fold tool runs"'}),
                            },
                            {"name": "run_command", "args": json.dumps({"CommandLine": "dotnet test"})},
                        ],
                    },
                    {"type": "GENERIC", "created_at": "2026-11-12T12:00:09Z", "content": "raw tool output"},
                ],
            )
            write_conv(
                "conv-sub",
                "transcript.jsonl",
                [
                    {"type": "USER_INPUT", "created_at": "2026-11-12T12:01:00Z", "content": "<USER_REQUEST>Subtask prompt that is long enough</USER_REQUEST>"},
                    {"type": "PLANNER_RESPONSE", "created_at": "2026-11-12T12:01:05Z", "content": "Subtask completed with full details."},
                ],
            )
            write_conv(
                "conv-sysonly",
                "transcript.jsonl",
                [
                    {"type": "SYSTEM_MESSAGE", "source": "SYSTEM", "created_at": "2026-11-12T12:02:00Z", "content": "System prompt"},
                    {"type": "PLANNER_RESPONSE", "created_at": "2026-11-12T12:02:05Z", "content": "Subagent without summaries row"},
                ],
            )

            events = run_plugin(
                "antigravity.py",
                {
                    "version": "1.1",
                    "client": "agy",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": {},
                },
                args=["--sessions-dir", str(brain)],
            )
            sessions = [e for e in events if e["type"] == "session"]
            skips = {e["key"]: e["cursor"] for e in events if e["type"] == "skip"}

            self.assertEqual(len(sessions), 1)
            sess = sessions[0]
            self.assertEqual(sess["id"], "conv-main")
            self.assertEqual(sess["meta"], {"title": "Tune chunker", "cwd": "/work/my-app"})
            self.assertEqual([e["role"] for e in sess["entries"]], ["user", "assistant", "tool", "tool"])
            self.assertEqual(sess["entries"][2]["summary"], "edit_file: Fold tool runs (my-app/Chunker.cs)")
            self.assertEqual(sess["entries"][3]["summary"], "run_command: dotnet test")
            self.assertIn("conv-sub", skips)
            self.assertIn("conv-sysonly", skips)

            # Incremental re-run with known cursors emits nothing (in-process).
            known = {sess["key"]: sess["cursor"], **skips}
            second = run_plugin_in_process(
                "antigravity.py",
                {
                    "version": "1.1",
                    "client": "agy",
                    "machine": "dev-box",
                    "idleMinutes": 5,
                    "force": False,
                    "known": known,
                },
                args=["--sessions-dir", str(brain)],
            )
            self.assertEqual(second, [])

            # Verify Antigravity UNC and Windows drive-letter URI conversions.
            mod = load_plugin_module("antigravity.py")
            self.assertEqual(mod.file_uri_to_path("file://fileserver/share/my-app"), "//fileserver/share/my-app")
            self.assertEqual(mod.file_uri_to_path("file:///C:/work/my-app"), "C:/work/my-app")

    def test_plugins_resolve_default_home_tilde_missing_dir_and_invalid_cli_flags(self) -> None:
        base_payload = {
            "version": "1.1",
            "client": "test",
            "machine": "dev-box",
            "idleMinutes": 5,
            "force": True,
            "known": {},
        }

        with tempfile.TemporaryDirectory() as tmp:
            fake_home = Path(tmp)
            env = isolated_home_env(fake_home)

            # Default paths under isolated HOME: each plugin auto-discovers its standard directory.
            claude_file = fake_home / ".claude" / "projects" / "demo" / "s1.jsonl"
            claude_file.parent.mkdir(parents=True)
            claude_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "user", "timestamp": "2026-11-12T10:00:00Z", "message": {"content": "Check default Claude path discovery with enough characters."}}),
                        json.dumps({"type": "assistant", "timestamp": "2026-11-12T10:00:02Z", "message": {"content": "Discovered via default home directory."}}),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(claude_file)

            omp_file = fake_home / ".omp" / "agent" / "sessions" / "s2.jsonl"
            omp_file.parent.mkdir(parents=True)
            omp_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "session", "cwd": "/work/my-app", "timestamp": "2026-11-12T10:00:00Z"}),
                        json.dumps({"type": "message", "timestamp": "2026-11-12T10:00:01Z", "message": {"role": "user", "content": "Check default omp path discovery with enough characters."}}),
                        json.dumps({"type": "message", "timestamp": "2026-11-12T10:00:02Z", "message": {"role": "assistant", "content": "Discovered via default home directory."}}),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(omp_file)

            agy_file = fake_home / ".gemini" / "antigravity-cli" / "brain" / "conv-default" / ".system_generated" / "logs" / "transcript.jsonl"
            agy_file.parent.mkdir(parents=True)
            agy_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "USER_INPUT", "created_at": "2026-11-12T10:00:00Z", "content": "<USER_REQUEST>Check default Antigravity path discovery with enough characters.</USER_REQUEST>"}),
                        json.dumps({"type": "PLANNER_RESPONSE", "created_at": "2026-11-12T10:00:02Z", "content": "Discovered via default home directory."}),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(agy_file)

            for script, expected_id in [
                ("claude.py", "s1"),
                ("omp.py", "s2"),
                ("antigravity.py", "conv-default"),
            ]:
                with self.subTest(case="default-home", script=script):
                    events = run_plugin_in_process(script, base_payload, env=env)
                    self.assertEqual([e["id"] for e in events if e["type"] == "session"], [expected_id])

            # Explicit --sessions-dir with leading '~/' overrides default directories (distinct paths & ids).
            custom_claude = fake_home / "custom-claude" / "demo" / "s1-custom.jsonl"
            custom_claude.parent.mkdir(parents=True)
            custom_claude.write_text(claude_file.read_text(encoding="utf-8"), encoding="utf-8")
            make_old(custom_claude)

            custom_omp = fake_home / "custom-omp" / "s2-custom.jsonl"
            custom_omp.parent.mkdir(parents=True)
            custom_omp.write_text(omp_file.read_text(encoding="utf-8"), encoding="utf-8")
            make_old(custom_omp)

            custom_agy = fake_home / "custom-agy" / "conv-custom" / ".system_generated" / "logs" / "transcript.jsonl"
            custom_agy.parent.mkdir(parents=True)
            custom_agy.write_text(agy_file.read_text(encoding="utf-8"), encoding="utf-8")
            make_old(custom_agy)

            tilde_cases = [
                ("claude.py", "~/custom-claude", "s1-custom"),
                ("omp.py", "~/custom-omp", "s2-custom"),
                ("antigravity.py", "~/custom-agy", "conv-custom"),
            ]
            for script, tilde_path, expected_id in tilde_cases:
                with self.subTest(case="tilde-override", script=script):
                    events = run_plugin_in_process(script, base_payload, args=[f"--sessions-dir={tilde_path}"], env=env)
                    self.assertEqual([e["id"] for e in events if e["type"] == "session"], [expected_id])

            # Missing target directory (both default and explicit --sessions-dir) exits 0 with no output.
            empty_home = fake_home / "empty-home"
            empty_home.mkdir()
            empty_env = isolated_home_env(empty_home)
            for script in ("claude.py", "omp.py", "antigravity.py"):
                with self.subTest(case="missing-default", script=script):
                    returncode, stdout, _ = run_plugin_in_process_raw(script, base_payload, env=empty_env)
                    self.assertEqual(returncode, 0)
                    self.assertEqual(stdout.strip(), "")

                with self.subTest(case="missing-override", script=script):
                    returncode, stdout, _ = run_plugin_in_process_raw(
                        script,
                        base_payload,
                        args=["--sessions-dir", str(fake_home / "does-not-exist")],
                        env=env,
                    )
                    self.assertEqual(returncode, 0)
                    self.assertEqual(stdout.strip(), "")

                with self.subTest(case="unknown-flag", script=script):
                    returncode, _, stderr = run_plugin_in_process_raw(script, base_payload, args=["--unknown-flag"], env=env)
                    self.assertNotEqual(returncode, 0)
                    self.assertTrue(stderr.strip())

                with self.subTest(case="empty-sessions-dir", script=script):
                    returncode, _, stderr = run_plugin_in_process_raw(script, base_payload, args=["--sessions-dir", "   "], env=env)
                    self.assertNotEqual(returncode, 0)
                    self.assertTrue(stderr.strip())

    def test_command_tools_prefer_raw_command_over_description_and_keep_edit_format(self) -> None:
        base_payload = {
            "version": "1.1",
            "client": "test",
            "machine": "dev-box",
            "idleMinutes": 5,
            "force": True,
            "known": {},
        }
        expected_cmd = "dotnet test tests/Core.Tests --filter Chunker"
        multiline_cmd = "cd /work/my-app &&\n  cargo nextest run --workspace"
        expected_multiline = "cd /work/my-app && cargo nextest run --workspace"

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)

            # 1. Claude Code: Bash has both description and command; Edit has description and file_path.
            claude_dir = root / "claude"
            claude_proj = claude_dir / "my-app"
            claude_proj.mkdir(parents=True)
            claude_file = claude_proj / "cmd-fidelity.jsonl"
            claude_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "user", "cwd": "/work/my-app", "timestamp": "2026-11-12T10:00:00Z", "message": {"content": "Run Chunker tests and update Chunk.cs."}}),
                        json.dumps(
                            {
                                "type": "assistant",
                                "timestamp": "2026-11-12T10:00:05Z",
                                "message": {
                                    "content": [
                                        {
                                            "type": "tool_use",
                                            "name": "Bash",
                                            "input": {
                                                "command": expected_cmd,
                                                "description": "Run Chunker unit tests",
                                            },
                                        },
                                        {
                                            "type": "tool_use",
                                            "name": "Bash",
                                            "input": {
                                                "cmd": multiline_cmd,
                                                "description": "Run Rust workspace tests",
                                            },
                                        },
                                        {
                                            "type": "tool_use",
                                            "name": "Edit",
                                            "input": {
                                                "file_path": "/work/my-app/src/Chunker.cs",
                                                "description": "Tighten overlap window",
                                            },
                                        },
                                        {"type": "text", "text": "Tests passed and overlap window updated."},
                                    ]
                                },
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(claude_file)

            claude_events = run_plugin_in_process("claude.py", base_payload, args=["--sessions-dir", str(claude_dir)])
            claude_tools = [e["summary"] for e in claude_events[0]["entries"] if e["role"] == "tool"]
            self.assertEqual(
                claude_tools,
                [
                    f"Bash: {expected_cmd}",
                    f"Bash: {expected_multiline}",
                    "Edit: Tighten overlap window (src/Chunker.cs)",
                ],
            )

            # 2. omp: bash has both intent and command; edit has intent and path.
            omp_dir = root / "omp"
            omp_dir.mkdir(parents=True)
            omp_file = omp_dir / "cmd-fidelity.jsonl"
            omp_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "session", "cwd": "/work/my-app", "timestamp": "2026-11-12T11:00:00Z"}),
                        json.dumps({"type": "message", "timestamp": "2026-11-12T11:00:01Z", "message": {"role": "user", "content": "Run Chunker tests and update Chunk.cs."}}),
                        json.dumps(
                            {
                                "type": "message",
                                "timestamp": "2026-11-12T11:00:05Z",
                                "message": {
                                    "role": "assistant",
                                    "content": [
                                        {
                                            "type": "toolCall",
                                            "name": "bash",
                                            "intent": "Run Chunker unit tests",
                                            "arguments": {"command": expected_cmd},
                                        },
                                        {
                                            "type": "toolCall",
                                            "name": "shell",
                                            "intent": "Run Rust workspace tests",
                                            "arguments": {"cmd": multiline_cmd},
                                        },
                                        {
                                            "type": "toolCall",
                                            "name": "edit",
                                            "intent": "Tighten overlap window",
                                            "arguments": {"path": "/work/my-app/src/Chunker.cs"},
                                        },
                                        {"type": "text", "text": "Tests passed and overlap window updated."},
                                    ],
                                },
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(omp_file)

            omp_events = run_plugin_in_process("omp.py", base_payload, args=["--sessions-dir", str(omp_dir)])
            omp_tools = [e["summary"] for e in omp_events[0]["entries"] if e["role"] == "tool"]
            self.assertEqual(
                omp_tools,
                [
                    f"bash: {expected_cmd}",
                    f"shell: {expected_multiline}",
                    "edit: Tighten overlap window (src/Chunker.cs)",
                ],
            )

            # 3. Antigravity: run_command has both toolSummary and CommandLine; edit_file has toolSummary and Path.
            agy_dir = root / "agy" / "brain"
            agy_logs = agy_dir / "conv-cmd" / ".system_generated" / "logs"
            agy_logs.mkdir(parents=True)
            agy_file = agy_logs / "transcript_full.jsonl"
            agy_file.write_text(
                "\n".join(
                    [
                        json.dumps({"type": "USER_INPUT", "created_at": "2026-11-12T12:00:00Z", "content": "<USER_REQUEST>Run Chunker tests and update Chunk.cs.</USER_REQUEST>"}),
                        json.dumps(
                            {
                                "type": "PLANNER_RESPONSE",
                                "created_at": "2026-11-12T12:00:05Z",
                                "content": "Tests passed and overlap window updated.",
                                "tool_calls": [
                                    {
                                        "name": "run_command",
                                        "args": json.dumps(
                                            {
                                                "CommandLine": expected_cmd,
                                                "toolSummary": '"Run Chunker unit tests"',
                                            }
                                        ),
                                    },
                                    {
                                        "name": "run_command",
                                        "args": json.dumps(
                                            {
                                                "CommandLine": multiline_cmd,
                                                "toolSummary": "Run Rust workspace tests",
                                            }
                                        ),
                                    },
                                    {
                                        "name": "edit_file",
                                        "args": json.dumps(
                                            {
                                                "Path": "/work/my-app/src/Chunker.cs",
                                                "toolSummary": '"Tighten overlap window"',
                                            }
                                        ),
                                    },
                                ],
                            }
                        ),
                    ]
                )
                + "\n",
                encoding="utf-8",
            )
            make_old(agy_file)

            agy_events = run_plugin_in_process("antigravity.py", base_payload, args=["--sessions-dir", str(agy_dir)])
            agy_tools = [e["summary"] for e in agy_events[0]["entries"] if e["role"] == "tool"]
            self.assertEqual(
                agy_tools,
                [
                    f"run_command: {expected_cmd}",
                    f"run_command: {expected_multiline}",
                    "edit_file: Tighten overlap window (src/Chunker.cs)",
                ],
            )


if __name__ == "__main__":
    unittest.main()
