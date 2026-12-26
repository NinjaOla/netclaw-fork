#!/usr/bin/env bash
# Build a Netclaw release Docker image locally: netclawd, or netclaw-web with IMAGE=web.
#
# This script is the single entrypoint for building the release image.
# Contributors, the PR validation workflow, and the release publish workflow
# all invoke it — no parallel `docker build` code paths.
#
# Usage:
#   scripts/docker/build-image.sh                       # builds :dev
#   scripts/docker/build-image.sh v0.11.1                # builds :v0.11.1
#   IMAGE_REPO=ghcr.io/myuser/netclawd \
#     scripts/docker/build-image.sh v0.11.1              # custom repo
#   NO_BUILD=1 scripts/docker/build-image.sh v0.11.1     # skip dotnet publish,
#                                                        # reuse existing ./publish output
#
#   IMAGE=web scripts/docker/build-image.sh              # builds the web chat server
#
# Environment:
#   IMAGE        netclaw | web (default: netclaw)
#   IMAGE_REPO   Registry + image name (default: ghcr.io/netclaw-dev/netclaw,
#                or ghcr.io/netclaw-dev/netclaw-web with IMAGE=web)
#   NO_BUILD     Set to 1 to skip `dotnet publish` (binaries must already exist)
#   RID          Runtime identifier (default: linux-x64)
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT_DIR"

VERSION="${1:-dev}"
PUBLISH_ONLY=false
if [[ "${2:-}" == "--publish-only" ]]; then
    PUBLISH_ONLY=true
fi
IMAGE="${IMAGE:-netclaw}"
# Each entry is <component>/<binary>, as publish-binaries.sh writes it.
case "$IMAGE" in
    netclaw) DEFAULT_REPO="ghcr.io/netclaw-dev/netclaw"; DOCKERFILE="docker/Dockerfile"
             BINARIES=(cli/netclaw daemon/netclawd) ;;
    web)     DEFAULT_REPO="ghcr.io/netclaw-dev/netclaw-web"; DOCKERFILE="docker/Dockerfile.web"
             BINARIES=(web/netclaw-web) ;;
    *) echo "ERROR: IMAGE must be netclaw or web (got '$IMAGE')" >&2; exit 2 ;;
esac
IMAGE_REPO="${IMAGE_REPO:-$DEFAULT_REPO}"
IMAGE_TAG="${IMAGE_REPO}:${VERSION}"
RID="${RID:-linux-x64}"
NO_BUILD="${NO_BUILD:-0}"

# `dotnet publish /p:Version=…` requires a valid .NET assembly version.
# Accept tags like `v0.11.1`, `0.11.1`, or `0.11.1-alpha.1` — strip a
# leading `v` if present. For development tags like `dev` that don't
# parse, fall back to the repo's VersionPrefix from Directory.Build.props
# so the produced assembly is still tagged correctly.
if [[ "$VERSION" =~ ^v?[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
    ASSEMBLY_VERSION="${VERSION#v}"
else
    ASSEMBLY_VERSION=""
fi

echo "→ Netclaw Docker image build"
echo "  Version:          $VERSION"
echo "  Assembly version: ${ASSEMBLY_VERSION:-<Directory.Build.props default>}"
echo "  Tag:              $IMAGE_TAG"
echo "  RID:              $RID"
echo "  NO_BUILD:         $NO_BUILD"

# Publish via the canonical publish script — the single source of truth for
# `dotnet publish` flags, shared with the release pipeline and the smoke
# harness. Docker-specific logic (NO_BUILD, arch-suffixed copy, the RID guard
# below) stays here; only the publish flags are delegated.
if [[ "$NO_BUILD" != "1" ]]; then
    pub_args=(--rid "$RID" --output-dir ./publish)
    if [[ -n "$ASSEMBLY_VERSION" ]]; then
        pub_args+=(--version "$ASSEMBLY_VERSION")
    fi
    for binary in "${BINARIES[@]}"; do
        bash "${ROOT_DIR}/scripts/build/publish-binaries.sh" --component "${binary%/*}" "${pub_args[@]}"
    done
else
    echo "→ NO_BUILD=1 — skipping dotnet publish"
fi

# Fail loudly if the binaries aren't where the Dockerfile expects them.
for binary in "${BINARIES[@]}"; do
    if [[ ! -x "./publish/$binary" ]]; then
        echo "ERROR: ./publish/$binary is missing or not executable." >&2
        echo "       Run without NO_BUILD=1 or publish the binary first." >&2
        exit 1
    fi
done

# Map RID to Docker TARGETARCH so the Dockerfile's arch-suffixed COPY works.
case "$RID" in
    linux-x64)  DOCKER_ARCH="amd64" ;;
    linux-arm64) DOCKER_ARCH="arm64" ;;
    *) echo "ERROR: unsupported RID '$RID' for Docker build" >&2; exit 1 ;;
esac

# Hard-link copy the single-arch publish output to the arch-suffixed paths
# the Dockerfile expects (publish/<component>-{arch}/).
# Symlinks don't survive Docker Buildx context transfer reliably.
for binary in "${BINARIES[@]}"; do
    component="${binary%/*}"
    rm -rf "publish/${component}-${DOCKER_ARCH}" 2>/dev/null || true
    cp -rl "publish/${component}" "publish/${component}-${DOCKER_ARCH}"
done

if [[ "$PUBLISH_ONLY" == "true" ]]; then
    echo "✓ Publish complete (--publish-only). Skipping Docker build."
    exit 0
fi

echo "→ Building image $IMAGE_TAG..."
docker build \
    -f "$DOCKERFILE" \
    -t "$IMAGE_TAG" \
    --build-arg "TARGETARCH=$DOCKER_ARCH" \
    --build-arg "NETCLAW_VERSION=$VERSION" \
    .

echo "✓ Built $IMAGE_TAG"
