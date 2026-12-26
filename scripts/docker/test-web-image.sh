#!/usr/bin/env bash
# Checks a netclaw-web image: it serves the page as a non-root user, and it keeps
# its certificate when a new container uses the same volume. Each daemon pins that
# certificate, so a lost one breaks each link.
#
# Usage: scripts/docker/test-web-image.sh <image>
set -euo pipefail

IMAGE="${1:?Usage: test-web-image.sh <image>}"
NAME="netclaw-web-test-$$"
PAGE_PORT="${PAGE_PORT:-15280}"
DAEMON_PORT="${DAEMON_PORT:-15443}"

cleanup() {
    docker rm -f "$NAME" >/dev/null 2>&1 || true
    docker volume rm "$NAME" >/dev/null 2>&1 || true
}
trap cleanup EXIT

fail() {
    echo "ERROR: $1" >&2
    docker logs "$NAME" >&2 || true
    exit 1
}

start() {
    # The default access mode permits only a loopback address, so the test uses the host network.
    docker run -d --name "$NAME" --network host -v "$NAME:/home/netclaw/.netclaw-web" \
        -e "NETCLAW_WEB_Listen=http://127.0.0.1:$PAGE_PORT" \
        -e "NETCLAW_WEB_DaemonListen=https://127.0.0.1:$DAEMON_PORT" \
        "$IMAGE" >/dev/null
    curl -fsS --retry 30 --retry-delay 1 --retry-all-errors "http://127.0.0.1:$PAGE_PORT/" 2>/dev/null \
        | grep -q 'blazor.web.js' || fail "the page did not load"
}

fingerprint() {
    openssl s_client -connect "127.0.0.1:$DAEMON_PORT" </dev/null 2>/dev/null \
        | openssl x509 -noout -fingerprint -sha256
}

start
uid="$(docker top "$NAME" -o pid,uid | awk 'END {print $2}')"
[[ "$uid" == "1654" ]] || fail "the server runs as uid $uid, expected 1654"
before="$(fingerprint)" || fail "the daemon listener gave no certificate"

docker stop "$NAME" >/dev/null
code="$(docker inspect -f '{{.State.ExitCode}}' "$NAME")"
[[ "$code" == "0" ]] || fail "the stop gave exit code $code, expected 0"
docker rm "$NAME" >/dev/null
start
after="$(fingerprint)" || fail "the daemon listener gave no certificate after the restart"
[[ "$before" == "$after" ]] || fail "the certificate changed after the restart"

echo "OK: $IMAGE serves the page as uid 1654 and keeps its certificate."
