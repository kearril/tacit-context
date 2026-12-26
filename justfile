# Development shortcuts. `just` lists them.

# Names a developer keeps out of the repository, such as TACIT_DEV_HOSTS, come from an untracked .env beside this file.
set dotenv-load

# The throwaway instance the web dev server talks to: its own data and port, never the service that holds real context.
dev_home := justfile_directory() / ".dev" / "home"
dev_port := "18990"
web_port := "5199"

[private]
default:
    @just --list

# Start a throwaway TacitContext and the web dev server against it, reachable from the LAN; Ctrl-C stops both.
web-dev:
    #!/usr/bin/env bash
    set -euo pipefail
    cd "{{justfile_directory()}}"
    dotnet build src/TacitContext.Cli -nologo -v q
    tacit=src/TacitContext.Cli/bin/Debug/net11.0/tacit
    export TACIT_HOME="{{dev_home}}"
    if [ ! -f "$TACIT_HOME/config.yaml" ]; then
        mkdir -p "$TACIT_HOME"
        "$tacit" init > /dev/null
        # No clients, so the instance touches no agent's context file; no models either, to be set on the settings page.
        printf '%s\n' 'server:' '  port: {{dev_port}}' 'machine:' '  name: dev' > "$TACIT_HOME/config.yaml"
    fi
    "$tacit" serve > "{{justfile_directory()}}/.dev/serve.log" 2>&1 &
    service=$!
    trap 'kill $service 2> /dev/null || true' EXIT
    ready=false
    for _ in $(seq 60); do
        if curl -fs -o /dev/null "http://127.0.0.1:{{dev_port}}/api/openapi.json"; then
            ready=true
            break
        fi
        if ! kill -0 $service 2> /dev/null; then cat .dev/serve.log >&2; exit 1; fi
        sleep 0.5
    done
    if [ "$ready" != true ]; then
        echo "Timed out waiting for service on 127.0.0.1:{{dev_port}}." >&2
        cat .dev/serve.log >&2
        exit 1
    fi
    echo "Service on 127.0.0.1:{{dev_port}} (data in .dev/home, log in .dev/serve.log)."
    cd web
    TACIT_SERVICE_PORT={{dev_port}} bun run dev --host 0.0.0.0 --port {{web_port}} --strictPort

# Delete the throwaway instance's data, so the next `just web-dev` starts empty.
dev-reset:
    rm -rf "{{justfile_directory()}}/.dev"

# Refresh web/openapi.json from the API, regenerate web/src/api/schema.ts, and typecheck the web client.
api-sync:
    #!/usr/bin/env bash
    set -euo pipefail
    cd "{{justfile_directory()}}"
    TACIT_UPDATE_OPENAPI=1 dotnet test tests/TacitContext.Host.Tests --filter "FullyQualifiedName~OpenApiTests"
    cd web
    bun run generate
    bun run typecheck

# Run Rust format, clippy, and unit tests for the tray companion.
tray-check:
    #!/usr/bin/env bash
    set -euo pipefail
    cd "{{justfile_directory()}}/tray"
    cargo fmt --check
    cargo clippy --all-targets -- -D warnings
    cargo test

# Run the tray companion against the throwaway .dev/home instance (never touches ~/.tacit).
tray-dev:
    #!/usr/bin/env bash
    set -euo pipefail
    cd "{{justfile_directory()}}"
    dotnet build src/TacitContext.Cli -nologo -v q
    cargo build --manifest-path tray/Cargo.toml
    export TACIT_HOME="{{dev_home}}"
    if [ ! -f "$TACIT_HOME/config.yaml" ]; then
        mkdir -p "$TACIT_HOME"
        src/TacitContext.Cli/bin/Debug/net11.0/tacit init > /dev/null
        printf '%s\n' 'server:' '  port: {{dev_port}}' 'machine:' '  name: dev' > "$TACIT_HOME/config.yaml"
    fi
    cp -f tray/target/debug/tacit-tray src/TacitContext.Cli/bin/Debug/net11.0/tacit-tray
    exec src/TacitContext.Cli/bin/Debug/net11.0/tacit-tray --home "$TACIT_HOME"
