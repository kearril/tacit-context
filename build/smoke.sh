#!/usr/bin/env bash
# Checks that a published tacit folder runs: the version, init, the service, the HTTP API and the CLI's own calls to it.
#
#   build/smoke.sh <publish-dir> [<expected-version>]
#
# Uses a throwaway TACIT_HOME and free ports, so it never touches the user's context or a running service. Both models
# are a small local stub (Python): embeddings are a fixed vector and the decision model picks the first candidate when
# present (else "none"), exercising both search and probe end-to-end. It runs init, starts serve in the background, waits
# for it, then exercises the API's reads, a settings save and restart, and the CLI's page, workstream, raw and persona
# commands. The release is trimmed, so this is where a part it lost would show. It stops the service and the stub and
# removes the throwaway folder whatever happened. Without an expected version, any non-empty one passes.
# The web interface must be in the folder and served under /ui; set TACIT_SMOKE_SKIP_WEB=1 to check a folder published
# with TacitSkipWebBuild=true. Exits non-zero on the first failed check, after printing the service's output and log. Needs bash 3.2 or later, curl,
# jq and python3 (or python).
set -euo pipefail

if [ $# -lt 1 ] || [ $# -gt 2 ]; then
    echo "usage: build/smoke.sh <publish-dir> [<expected-version>]" >&2
    exit 2
fi
publish=$(cd "$1" && pwd)
expected=${2:-}

windows=false
if command -v cygpath > /dev/null; then windows=true; fi
# tacit reads TACIT_HOME itself, so on Windows it must be a path Windows reads.
native() { if $windows; then cygpath -w "$1"; else printf '%s\n' "$1"; fi; }

tacit=$publish/tacit
tray=$publish/tacit-tray
if $windows; then
    tacit=$publish/tacit.exe
    tray=$publish/tacit-tray.exe
fi
work=$(mktemp -d "${TMPDIR:-/tmp}/tacit-smoke.XXXXXX")
tacit_home=$work/home
TACIT_HOME=$(native "$tacit_home")
export TACIT_HOME
service=
models=
passed=false

stop() {
    if [ -n "$1" ] && kill -0 "$1" 2> /dev/null; then
        kill "$1" 2> /dev/null || true
        wait "$1" 2> /dev/null || true
    fi
}

finish() {
    stop "$service"
    stop "$models"
    if ! $passed; then
        # To stderr: a check that fails inside a call whose output goes to /dev/null exits from there.
        for file in "$work/serve.out" "$work/serve.err" "$work/models.err" "$tacit_home"/logs/*.log; do
            if [ -f "$file" ]; then
                echo "---- $file"
                cat "$file"
            fi
        done >&2
    fi
    rm -rf "$work"
}
trap finish EXIT

fail() {
    echo "Smoke check failed: $1" >&2
    exit 1
}

# jq on Windows may end lines with CR LF, and so may tacit's own output.
jq_value() { jq -r "$@" | tr -d '\r'; }

version=$("$tacit" --version | tr -d '\r') || fail "tacit --version exited with $?"
[ -n "$version" ] || fail "tacit --version printed nothing"
if [ -n "$expected" ] && [ "$version" != "$expected" ]; then
    fail "tacit --version printed '$version', expected '$expected'"
fi
echo "version: $version"

[ -x "$tray" ] || [ -f "$tray" ] || fail "missing tray companion executable at $tray"
tray_version=$("$tray" --version | tr -d '\r') || fail "tacit-tray --version exited with $?"
[ "$tray_version" = "tacit-tray $version" ] || fail "tacit-tray --version printed '$tray_version', expected 'tacit-tray $version'"
"$tray" --help > /dev/null || fail "tacit-tray --help exited with $?"
if [ "$(uname -s)" = "Darwin" ]; then
    codesign -v "$tray" || fail "codesign verification failed for $tray"
fi
echo "tray: $tray_version"

"$tacit" docs how-to-use | grep -q "How to Use" || fail "tacit docs how-to-use did not print the usage guide"
"$tacit" docs how-to-search | grep -q "tacit page search" || fail "tacit docs how-to-search did not print the search reference"
"$tacit" docs how-to-write | grep -q "tacit ws update" || fail "tacit docs how-to-write did not print the write reference"
"$tacit" init > /dev/null || fail "tacit init exited with $?"
for folder in context/.git raw/.git cache state logs; do
    [ -e "$tacit_home/$folder" ] || fail "tacit init made no $folder"
done

python=python3
command -v python3 > /dev/null || python=python

# Let the OS pick an unused loopback port; curl connect-refused timing varies across platforms (notably Windows).
free_port() {
    "$python" -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1]); s.close()'
}
port=$(free_port | tr -d '\r')
model_port=$(free_port | tr -d '\r')
[ -n "$port" ] && [ -n "$model_port" ] || fail "found no free port"
cat > "$work/models.py" << 'PY'
import json, sys
from http.server import BaseHTTPRequestHandler, HTTPServer

class Models(BaseHTTPRequestHandler):
    # tacit streams its JSON, so the body may come chunked.
    def body(self):
        if self.headers["Content-Length"] is not None:
            return self.rfile.read(int(self.headers["Content-Length"]))
        data = b""
        while True:
            size = int(self.rfile.readline().strip(), 16)
            if size == 0:
                self.rfile.readline()
                return data
            data += self.rfile.read(size)
            self.rfile.readline()

    def do_POST(self):
        body = json.loads(self.body())
        if self.path == "/embeddings":
            answer = {"data": [{"index": i, "embedding": [1.0, 0.0, 0.0]} for i, _ in enumerate(body["input"])]}
        else:
            keys = list(body["questions"]["q"]["criteria"].keys())
            first = next((k for k in keys if k != "none"), None)
            if first is not None:
                probs = {k: (0.9 if k == first else (0.1 if k == "none" else 0.0)) for k in keys}
            else:
                probs = {k: (1.0 if k == "none" else 0.0) for k in keys}
            answer = {"answers": {"q": {"probabilities": probs}}}
        data = json.dumps(answer).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass

HTTPServer(("127.0.0.1", int(sys.argv[1])), Models).serve_forever()
PY
"$python" "$work/models.py" "$model_port" 2> "$work/models.err" &
models=$!

cat > "$work/smoke-capture.py" << 'PY'
import json, sys
req = json.loads(sys.stdin.read())
if req.get("known", {}).get("smoke-k1") == "c1":
    sys.exit(0)
print(json.dumps({
    "type": "session",
    "key": "smoke-k1",
    "id": "smoke-s1",
    "cursor": "c1",
    "meta": {"title": "Smoke transcript", "cwd": "~/work/smoke-app"},
    "entries": [
        {"ts": "2026-12-01T09:00:00Z", "role": "user", "text": "Verify trimmed plugin capture pipeline."},
        {"ts": "2026-12-01T09:00:05Z", "role": "tool", "summary": "Bash: dotnet test"},
        {"ts": "2026-12-01T09:00:10Z", "role": "assistant", "text": "Plugin capture and fast search both work."},
    ],
}))
PY

smoke_context=$(native "$work/SMOKE.md")
smoke_plugin=$(native "$work/smoke-capture.py")

cat > "$tacit_home/config.yaml" << YAML
server:
  port: $port
machine:
  name: smoke-box
clients:
  - name: smoke-client
    contextFile: '$smoke_context'
    capture:
      - '$python'
      - '$smoke_plugin'
models:
  embedding: { url: 'http://127.0.0.1:$model_port/embeddings', model: stub }
  decision: { url: 'http://127.0.0.1:$model_port/decision', model: stub, apiKey: smoke-secret }
YAML

probed=
for _ in $(seq 40); do
    if "$tacit" probe > "$work/probe.out" 2>&1; then probed=yes; break; fi
    sleep 0.25
done
[ -n "$probed" ] || fail "tacit probe did not reach the model stub: $(cat "$work/probe.out")"
"$tacit" probe --json | jq -e '.results | length == 2 and all(.[]; .outcome == "succeeded")' > /dev/null || fail "tacit probe --json did not report two succeeded models"
echo "probe: ok"

"$tacit" serve > "$work/serve.out" 2> "$work/serve.err" &
service=$!
base=http://127.0.0.1:$port
status=
for _ in $(seq 120); do
    kill -0 "$service" 2> /dev/null || fail "tacit serve exited before it answered"
    if status=$(curl -sf --max-time 2 "$base/api/status"); then break; fi
    status=
    sleep 0.25
done
[ -n "$status" ] || fail "tacit serve did not answer within 30 seconds"

reported=$(jq_value '.version' <<< "$status")
[ "$reported" = "$version" ] || fail "/api/status reports version '$reported', the executable '$version'"

# The release is trimmed and reads JSON only through generated contracts, so every kind of request and answer is
# exercised once: a type that went missing fails here rather than for a user.
api() {
    local method=$1 path=$2 body=${3:-} answer code
    if [ -n "$body" ]; then
        answer=$(curl -sS -X "$method" -H 'Content-Type: application/json' --data "$body" -w '\n%{http_code}' "$base/api/$path")
    else
        answer=$(curl -sS -X "$method" -w '\n%{http_code}' "$base/api/$path")
    fi
    code=${answer##*$'\n'}
    answer=${answer%$'\n'*}
    [ "$code" -lt 400 ] || fail "$method /api/$path failed with $code: $answer"
    printf '%s\n' "$answer"
}

api GET openapi.json > /dev/null
today=$(api GET logs | jq_value '.today')
api GET "logs/$today" > /dev/null
settings=$(api GET settings)
case $settings in
    *smoke-secret*) fail "/api/settings shows the API key" ;;
esac
api PUT settings "$(jq -c '{hash: .hash, changes: {topK: 6}}' <<< "$settings")" > /dev/null
api POST restart '{}' > /dev/null
restarted=
for _ in $(seq 40); do
    if [ "$(curl -sf --max-time 2 "$base/api/status" | jq_value '.restartNeeded')" = false ]; then restarted=yes; break; fi
    sleep 0.25
done
[ -n "$restarted" ] || fail "the service did not restart with the saved settings within 10 seconds"
api GET persona > /dev/null
api GET raw > /dev/null
api POST raw/scan '{"dryRun": true}' > /dev/null
for removed in mcp api/session api/backup api/rules api/candidates api/search; do
    code=$(curl -s -o /dev/null -w '%{http_code}' "$base/$removed")
    [ "$code" = 404 ] || fail "/$removed answered $code, not 404"
done
echo "API: ok"

if [ "${TACIT_SMOKE_SKIP_WEB:-}" != 1 ]; then
    [ -f "$publish/web/index.html" ] || fail "$publish/web/index.html is missing: the web interface was not published"
    page=$(curl -sS -w '\n%{http_code}' "$base/ui/")
    [ "${page##*$'\n'}" = 200 ] || fail "/ui/ answered ${page##*$'\n'}, not 200"
    case $page in
        *'<div id="root">'*) ;;
        *) fail "/ui/ did not answer the web interface's index.html" ;;
    esac
    echo "Web: ok"
fi

cli() { "$tacit" "$@" || fail "tacit $* exited with $?"; }
mkdir -p "$tacit_home/context/pages"
cat > "$tacit_home/context/pages/smoke-check.md" << 'MD'
---
title: Smoke check
summary: Verifies every trimmed CLI and API path on a release build.
updated: 2026-12-01
---

The release package answers every kind of request.
MD
cli check > /dev/null
cli check --json | jq -e '.ok == true' > /dev/null || fail "tacit check --json did not report ok"
cli reindex > /dev/null
cli reindex --json | jq -e '.pages >= 1 and (.transcripts | type == "number")' > /dev/null || fail "tacit reindex --json did not return page and transcript counts"
api GET pages/smoke-check > /dev/null
case $(cli page list) in
    *"pages/smoke-check.md"*) ;;
    *) fail "tacit page list did not return the page written on disk" ;;
esac
cli page list --json > /dev/null
case $(cli page search "release package") in
    *"pages/smoke-check.md"*) ;;
    *) fail "tacit page search did not return the page written on disk" ;;
esac
cli page search "release package" --json > /dev/null
cli raw scan --client smoke-client --rescan > /dev/null
short_id=$(cli raw list --cwd smoke-app --json | jq_value '.sessions[0].shortId // empty')
case $short_id in
    ????????* )
        case $short_id in
            *[!0-9a-f]*) fail "tacit raw list --json returned invalid shortId '$short_id'" ;;
        esac
        ;;
    *) fail "tacit raw list --json did not return an 8+ char hex shortId (got '$short_id')" ;;
esac
case $(cli raw list --cwd smoke-app) in
    *"raw:$short_id"*"[smoke-app]"*) ;;
    *) fail "tacit raw list did not return the captured session with short handle raw:$short_id" ;;
esac
case $(cli raw find "plugin capture") in
    *"raw:$short_id#L"*) ;;
    *) fail "tacit raw find did not find the captured session with short handle raw:$short_id" ;;
esac
cli raw locate "raw:$short_id" "plugin capture" --json | jq -e '.totalMatches >= 1 and (.items | length >= 1)' > /dev/null || fail "tacit raw locate with short handle did not return matches"
cli raw find "plugin capture" --json | jq -e '.totalMatches >= 1 and (.items | length >= 1)' > /dev/null || fail "tacit raw find --json did not return matches"
cli raw search "plugin capture" --json > /dev/null
case $(cli raw outline "raw:$short_id") in
    *"raw:$short_id"*"turn"*) ;;
    *) fail "tacit raw outline did not render the turn outline" ;;
esac
case $(cli raw show raw:smoke-box/smoke-client/2026-12/smoke-s1) in
    *'Verify trimmed plugin capture pipeline.'*"[L3: 1 tool"*) ;;
    *) fail "tacit raw show did not render readable dialogue with folded tool" ;;
esac
cli raw show raw:smoke-box/smoke-client/2026-12/smoke-s1 --tools > /dev/null
cli raw clear raw:smoke-box/smoke-client/2026-12/smoke-s1 --yes > /dev/null
case $(cli raw list) in
    *"No transcripts."*) ;;
    *) fail "tacit raw clear did not remove the captured session" ;;
esac
cli ws new smoke --summary "Smoke workstream" --state "Checking [[smoke-check]]" > /dev/null
cli ws update smoke --status done --log "Smoke finished." > /dev/null
case $(cli ws show smoke) in
    *"--- Referenced pages ---"*"pages/smoke-check.md"*) ;;
    *) fail "tacit ws show did not append referenced page summaries" ;;
esac
cli ws show smoke --json | jq -e '.referencedPages | length == 1' > /dev/null || fail "tacit ws show --json did not include referencedPages"
cli ws list > /dev/null
cli ws list --json | jq -e '.workstreams | length == 1' > /dev/null || fail "tacit ws list --json did not return the workstream"
cat >> "$tacit_home/context/persona.md" << 'MD'

## Domain: release
Trigger: When cutting a release
### Defaults
- Run the smoke check before a release.
MD
cli check > /dev/null
case $(cli persona release) in
    *"Run the smoke check before a release."*) ;;
    *) fail "tacit persona release did not return the domain rule" ;;
esac
cli sync > /dev/null
cli sync --json | jq -e '.repos | length == 2' > /dev/null || fail "tacit sync --json did not return repo results"
cli status > /dev/null
cli status --json | jq -e '.version != "" and (.pid | type == "number") and (.pid > 0) and .managed == false' > /dev/null || fail "tacit status --json did not return version, pid and managed"
cli service status --json | jq -e '.ownership == "external" and .managed == false and (.pid | type == "number") and (.pid > 0) and (.trayInstalled | type == "boolean")' > /dev/null || fail "tacit service status --json did not report external ownership"
cli restart > /dev/null
cli restart --json | jq -e '.restarted == true' > /dev/null || fail "tacit restart --json did not report restarted"
echo "CLI: ok"

# Verify loopback POST /api/shutdown exits tacit serve cleanly with exit code 0.
shutdown_code=$(curl -sS -o /dev/null -w "%{http_code}" -X POST -H "Content-Type: application/json" -d '{}' "$base/api/shutdown")
[ "$shutdown_code" = "202" ] || fail "POST /api/shutdown returned HTTP $shutdown_code (expected 202)"
wait "$service" || fail "tacit serve did not exit cleanly after POST /api/shutdown"
service=
echo "Shutdown: ok"

passed=true
echo "Smoke checks passed."
