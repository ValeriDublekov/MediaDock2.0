#!/usr/bin/env bash
set -Eeuo pipefail

APP_ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
SERVER_ROOT="$APP_ROOT/server"
NODE_IMAGE="${NODE_IMAGE:-node:22-alpine}"
DOTNET_SDK_IMAGE="${DOTNET_SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}"
DOCKER_SOCKET="${DOCKER_SOCKET:-/var/run/docker.sock}"

if [[ "$(uname -s)" != "Linux" ]]; then
    printf 'This test gate is intended for the Ubuntu deployment host.\n' >&2
    exit 1
fi

for command_name in docker git; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        printf 'Required command not found: %s\n' "$command_name" >&2
        exit 1
    fi
done

CHECKOUT_COMMIT="$(git -C "$APP_ROOT" rev-parse --verify HEAD)"
APP_COMMIT="${DEPLOY_COMMIT:-$CHECKOUT_COMMIT}"
if ! APP_COMMIT="$(git -C "$APP_ROOT" rev-parse --verify "${APP_COMMIT}^{commit}" 2>/dev/null)"; then
    printf 'Invalid deployment commit identifier.\n' >&2
    exit 1
fi
if [[ "$APP_COMMIT" != "$CHECKOUT_COMMIT" ]]; then
    printf 'DEPLOY_COMMIT does not match the checked-out commit.\n' >&2
    exit 1
fi
if [[ -n "$(git -C "$APP_ROOT" status --porcelain --untracked-files=all -- .)" ]]; then
    printf 'The next checkout contains uncommitted changes.\n' >&2
    exit 1
fi
APP_TAG="${APP_COMMIT:0:12}"

if [[ ! -f "$APP_ROOT/web/package-lock.json" || ! -f "$APP_ROOT/compose.yaml" ]]; then
    printf 'The checkout does not contain the expected MediaDock 2.0 files.\n' >&2
    exit 1
fi

if [[ ! "$APP_TAG" =~ ^[[:alnum:]_.-]+$ ]]; then
    printf 'Invalid deployment commit identifier.\n' >&2
    exit 1
fi

docker info >/dev/null
if [[ ! -S "$DOCKER_SOCKET" ]]; then
    printf 'Docker socket not found: %s\n' "$DOCKER_SOCKET" >&2
    exit 1
fi

TEMP_DIR="$(mktemp -d)"
trap 'rm -rf -- "$TEMP_DIR"' EXIT
CACHE_DIR="${XDG_CACHE_HOME:-$HOME/.cache}/mediadock-next-gate"
mkdir -p "$CACHE_DIR/npm" "$CACHE_DIR/nuget" "$TEMP_DIR/test-tmp"

HOST_UID="$(id -u)"
HOST_GID="$(id -g)"
DOCKER_SOCKET_GID="$(stat -c '%g' "$DOCKER_SOCKET")"

run_logged() {
    local name="$1"
    local description="$2"
    shift
    shift
    local exit_code
    local started_at=$SECONDS

    printf '%s [%s] started: %s\n' "$(date --iso-8601=seconds)" "$name" "$description"
    if "$@" 2>&1; then
        printf '%s [%s] passed in %s seconds\n' "$(date --iso-8601=seconds)" "$name" "$((SECONDS - started_at))"
    else
        exit_code="$?"
        printf '%s [%s] failed after %s seconds\n' "$(date --iso-8601=seconds)" "$name" "$((SECONDS - started_at))" >&2
        return "$exit_code"
    fi
}

run_gate_checks() {
    local web_pid dotnet_pid web_status=0 dotnet_status=0

    run_web_checks &
    web_pid=$!
    run_dotnet_checks &
    dotnet_pid=$!

    wait "$web_pid" || web_status=$?
    wait "$dotnet_pid" || dotnet_status=$?
    if (( web_status != 0 )); then
        return "$web_status"
    fi
    return "$dotnet_status"
}

printf 'Validating commit %s\n' "$APP_COMMIT"

web_command=(docker run --rm \
    --user "$HOST_UID:$HOST_GID" \
    --env HOME=/tmp/npm-home \
    --env NO_COLOR=1 \
    --env npm_config_cache=/tmp/npm-cache \
    --mount "type=bind,source=$CACHE_DIR/npm,target=/tmp/npm-cache" \
    --mount "type=bind,source=$APP_ROOT/web,target=/workspace" \
    --workdir /workspace \
    "$NODE_IMAGE" npm)

run_web_checks() {
    run_logged web-install 'installing web dependencies' "${web_command[@]}" ci --no-audit --no-fund
    run_logged web-lint 'web lint' "${web_command[@]}" run lint
    run_logged web-test 'web tests' "${web_command[@]}" run test
    run_logged web-build 'web production build' "${web_command[@]}" run build
}

run_dotnet_checks() {
    run_logged dotnet-unit '.NET unit tests' docker run --rm \
    --user "$HOST_UID:$HOST_GID" \
    --env HOME=/tmp/dotnet-home \
    --env DOTNET_CLI_HOME=/tmp/dotnet-home \
    --env NUGET_PACKAGES=/tmp/nuget-packages \
    --mount "type=bind,source=$SERVER_ROOT,target=/workspace/server" \
    --mount "type=bind,source=$CACHE_DIR/nuget,target=/tmp/nuget-packages" \
    --mount "type=bind,source=$TEMP_DIR/test-tmp,target=/workspace/.test-tmp" \
    --workdir /workspace/server \
    "$DOTNET_SDK_IMAGE" \
    dotnet test tests/MediaDock.UnitTests/MediaDock.UnitTests.csproj --configuration Release

    run_logged dotnet-integration '.NET integration tests with PostgreSQL' docker run --rm \
    --network host \
    --user "$HOST_UID:$HOST_GID" \
    --group-add "$DOCKER_SOCKET_GID" \
    --env HOME=/tmp/dotnet-home \
    --env DOTNET_CLI_HOME=/tmp/dotnet-home \
    --env NUGET_PACKAGES=/tmp/nuget-packages \
    --env DOCKER_HOST=unix:///var/run/docker.sock \
    --env TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1 \
    --env TESTCONTAINERS_RYUK_DISABLED=true \
    --mount "type=bind,source=$SERVER_ROOT,target=/workspace/server" \
    --mount "type=bind,source=$CACHE_DIR/nuget,target=/tmp/nuget-packages" \
    --mount "type=bind,source=$TEMP_DIR/test-tmp,target=/workspace/.test-tmp" \
    --mount "type=bind,source=$DOCKER_SOCKET,target=/var/run/docker.sock" \
    --workdir /workspace/server \
    "$DOTNET_SDK_IMAGE" \
    dotnet test tests/MediaDock.IntegrationTests/MediaDock.IntegrationTests.csproj --configuration Release
}

run_gate_checks

pushd "$APP_ROOT" >/dev/null
run_logged compose-build 'API image build' env \
    POSTGRES_PASSWORD=validation-only \
    API_IMAGE="mediadock-next-api:validation-$APP_TAG" \
    docker compose \
        --project-directory "$APP_ROOT" \
        --env-file /dev/null \
        --project-name mediadock-next-validation \
        --file "$APP_ROOT/compose.yaml" \
        build api
    popd >/dev/null