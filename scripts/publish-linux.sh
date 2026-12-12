#!/usr/bin/env bash
#
# Publishes rpm for linux-x64 (a release build, Native AOT) inside an Ubuntu 22.04 LXD container.
#
# Usage:
#   scripts/publish-linux.sh <version> [<output folder>]
#
# Why a container: Native AOT links the app against the C library (glibc) of the machine that
# builds it, and the app then needs that glibc version or a newer one. Linked on Ubuntu 26.04 it
# needs glibc 2.43 and does not start on older systems. Linked on Ubuntu 22.04 it needs glibc 2.35,
# like ffmpeg and the native libraries from NuGet. So one publish serves the snap
# (scripts/package-snap.sh), the Flatpak (scripts/package-flatpak.sh) and the AppImage
# (scripts/package-appimage.sh).
#
# What it builds: the commit that is checked out in this repo (HEAD), not changes that are not
# committed. The container clones it from this checkout. It also reads, from the folder that holds
# this repo:
#   rpm-fonts-pro/                       the private icon fonts (a release build needs them)
#   rpm-desktop/RPM.Desktop/NativeLibs/tools/linux-x64/
#                                        ffmpeg and fpcalc. The build checks them against the hashes
#                                        in scripts/tool-versions.txt, as it does on any machine.
#
# Needs:
#   LXD, set up once (sudo snap install lxd, sudo lxd init --auto), and the user in the lxd group.
#   RPM_APP_KEY, the official API key. When it is not set, it is read from Secrets Manager
#   (RPM/AppKey, Current) with the AWS credentials of the shell, as release-mac.sh does.
#
# The container is called rpm-linux-build and is kept between runs, with the .NET SDK and the build
# tools in it. The SDK version is the one this machine uses (dotnet --version), or DOTNET_SDK_VERSION.
# Everything the build writes is in the output folder (artifacts/linux by default), not in the
# container: the clone, the NuGet cache, temporary files and the publish (publish-<version>).
# Native AOT needs several GB of memory. Close large programs before a run.

set -euo pipefail

REPO_DIR="$(cd "$(dirname "$0")/.." && pwd)"
WORKSPACE="$(dirname "${REPO_DIR}")"
REPO_NAME="$(basename "${REPO_DIR}")"
CONTAINER="rpm-linux-build"
IMAGE="ubuntu:22.04"

VERSION="${1:-}"
OUT="${2:-${REPO_DIR}/artifacts/linux}"

if [ -z "${VERSION}" ]; then
    echo "Usage: scripts/publish-linux.sh <version> [<output folder>]" >&2
    exit 2
fi
if ! [[ "${VERSION}" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "FATAL: the version must look like 1.2.3, not '${VERSION}'." >&2
    exit 2
fi
if ! lxc info >/dev/null 2>&1; then
    echo "FATAL: lxc does not answer. Set up LXD and add the user to the lxd group (see the top of this script)." >&2
    exit 1
fi
if [ ! -d "${WORKSPACE}/rpm-fonts-pro" ]; then
    echo "FATAL: ${WORKSPACE}/rpm-fonts-pro is not there. A release build needs the icon fonts from it." >&2
    exit 1
fi
TOOLS_DIR="${REPO_DIR}/RPM.Desktop/NativeLibs/tools/linux-x64"
if [ ! -x "${TOOLS_DIR}/ffmpeg" ] || [ ! -x "${TOOLS_DIR}/fpcalc" ]; then
    echo "FATAL: ffmpeg and fpcalc are not in ${TOOLS_DIR}. Run scripts/fetch-tools.sh linux-x64 first." >&2
    exit 1
fi

COMMIT="$(git -C "${REPO_DIR}" rev-parse HEAD)"
if [ -n "$(git -C "${REPO_DIR}" status --porcelain --untracked-files=no)" ]; then
    echo "NOTE: this checkout has changes that are not committed. They are not in the build." >&2
fi
SDK_VERSION="${DOTNET_SDK_VERSION:-$(dotnet --version)}"

if [ -z "${RPM_APP_KEY:-}" ]; then
    RPM_APP_KEY="$(aws secretsmanager get-secret-value --region eu-west-1 --secret-id RPM/AppKey \
        --query SecretString --output text \
        | python3 -I -c 'import json, sys; print(json.load(sys.stdin)["Current"])')" \
        || { echo "FATAL: RPM_APP_KEY is not set and RPM/AppKey could not be read from Secrets Manager." >&2; exit 1; }
fi

mkdir -p "${OUT}"
OUT="$(cd "${OUT}" && pwd)"

# The container. shift=true maps the user IDs of the two folders one to one, so a file that the
# build writes in the output folder belongs to the user who runs this script.
if ! lxc info "${CONTAINER}" >/dev/null 2>&1; then
    echo "[1/4] Making the container ${CONTAINER} (${IMAGE})..."
    lxc launch "${IMAGE}" "${CONTAINER}"
    lxc exec "${CONTAINER}" -- cloud-init status --wait >/dev/null || true
    lxc config device add "${CONTAINER}" src disk source="${WORKSPACE}" path=/src readonly=true shift=true
    lxc config device add "${CONTAINER}" out disk source="${OUT}" path=/out shift=true
else
    echo "[1/4] Starting the container ${CONTAINER}..."
    # The output folder can be another one on each run. It is set while the container is stopped.
    lxc stop "${CONTAINER}" 2>/dev/null || true
    lxc config device set "${CONTAINER}" out source="${OUT}"
    lxc start "${CONTAINER}"
fi

echo "[2/4] Build tools and .NET SDK ${SDK_VERSION} in the container..."
lxc exec "${CONTAINER}" --env SDK_VERSION="${SDK_VERSION}" -- bash -euo pipefail -c '
    if ! dpkg -s clang zlib1g-dev binutils git curl ca-certificates libicu70 python3 >/dev/null 2>&1; then
        export DEBIAN_FRONTEND=noninteractive
        apt-get update -q
        apt-get install -y -q clang zlib1g-dev binutils git curl ca-certificates libicu70 python3
    fi
    if [ "$(/opt/dotnet/dotnet --version 2>/dev/null)" != "${SDK_VERSION}" ]; then
        curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
        bash /tmp/dotnet-install.sh --version "${SDK_VERSION}" --install-dir /opt/dotnet --no-path
    fi'

echo "[3/4] Publishing ${VERSION} from ${COMMIT:0:12}..."
# The build runs as the user who runs this script. The key goes in on standard input, so it is not
# on a command line that other programs can read.
printf '%s\n' "${RPM_APP_KEY}" | lxc exec "${CONTAINER}" \
    --user "$(id -u)" --group "$(id -g)" --cwd /out \
    --env HOME=/out/home \
    --env REPO_NAME="${REPO_NAME}" --env COMMIT="${COMMIT}" --env VERSION="${VERSION}" \
    -- bash -euo pipefail -c '
    read -r RPM_APP_KEY
    export RPM_APP_KEY
    export PATH="/opt/dotnet:${PATH}" DOTNET_ROOT=/opt/dotnet
    export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
    export NUGET_PACKAGES=/out/nuget TMPDIR=/out/tmp
    mkdir -p /out/home /out/tmp

    if [ ! -d /out/src/.git ]; then
        git clone --quiet --no-checkout "/src/${REPO_NAME}" /out/src
    fi
    cd /out/src
    git fetch --quiet "/src/${REPO_NAME}" "${COMMIT}"
    git checkout --quiet --force --detach "${COMMIT}"

    mkdir -p RPM.Desktop/NativeLibs/tools/linux-x64
    cp -p "/src/${REPO_NAME}/RPM.Desktop/NativeLibs/tools/linux-x64/ffmpeg" \
          "/src/${REPO_NAME}/RPM.Desktop/NativeLibs/tools/linux-x64/fpcalc" \
          RPM.Desktop/NativeLibs/tools/linux-x64/

    rm -rf "/out/publish-${VERSION}"
    dotnet publish RPM.Desktop/RPM.Desktop.csproj \
        -c Release -f net10.0-desktop -r linux-x64 --self-contained \
        -p:RpmUpdates=true \
        -p:RpmFontsPro=/src/rpm-fonts-pro/ \
        -p:Version="${VERSION}" \
        -p:ApplicationDisplayVersion="${VERSION}" \
        -o "/out/publish-${VERSION}" 2>&1 | tail -15
    dotnet build-server shutdown >/dev/null 2>&1 || true'

PUBLISH="${OUT}/publish-${VERSION}"
if [ ! -x "${PUBLISH}/rpm" ]; then
    echo "FATAL: ${PUBLISH}/rpm was not produced. Look for an ILC or linker error above." >&2
    exit 1
fi

echo "[4/4] Checking the glibc version the app needs..."
NEWEST="$(objdump -T "${PUBLISH}/rpm" | grep -o 'GLIBC_[0-9.]*' | sort -uV | tail -1)"
echo "      ${PUBLISH}/rpm needs ${NEWEST}."
if [ "$(printf '%s\n' "${NEWEST}" GLIBC_2.35 | sort -V | tail -1)" != GLIBC_2.35 ]; then
    echo "FATAL: the app needs a glibc newer than 2.35, so it does not start on Ubuntu 22.04." >&2
    exit 1
fi

lxc stop "${CONTAINER}"
echo
echo "Done: ${PUBLISH}"
