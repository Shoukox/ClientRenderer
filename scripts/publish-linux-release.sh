#!/usr/bin/env bash
# Builds the Linux Velopack releases of the GUI and the CLI, as the linux job of .github/workflows/release.yml does with
# publish-gui-release.ps1 and publish-cli-release.ps1, without PowerShell.
#
#   scripts/publish-linux-release.sh 2.0.10          # GUI -> release-assets/, CLI -> release-assets-cli/
#   scripts/publish-linux-release.sh 2.0.10 gui      # only the GUI
#   scripts/publish-linux-release.sh 2.0.10 cli      # only the CLI
#
# Needs the .NET 9 SDK, vpk (same version as the Velopack package) and mksquashfs (squashfs-tools) for the AppImage.
# Keep the packIds, channels, executables and asset names in step with the .ps1 scripts: installed copies find their
# updates by them.
set -euo pipefail

readonly VPK_VERSION="1.2.161"
readonly RUNTIME="linux-x64"

usage() {
    echo "Usage: $0 <version> [all|gui|cli]" >&2
    exit 2
}

fail() {
    echo "error: $*" >&2
    exit 1
}

[[ $# -ge 1 && $# -le 2 ]] || usage
version="${1// /}"
version="${version#v}"
version="${version#V}"
target="${2:-all}"
[[ "$target" =~ ^(all|gui|cli)$ ]] || usage
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]] ||
    fail "invalid version '$version'. Use MAJOR.MINOR.PATCH, for example 2.0.10."

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
release_date="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

# vpk installed with `dotnet tool install --global` lands in ~/.dotnet/tools, which is often not on PATH.
if ! command -v vpk >/dev/null && [[ -x "$HOME/.dotnet/tools/vpk" ]]; then
    PATH="$HOME/.dotnet/tools:$PATH"
fi
command -v dotnet >/dev/null || fail "dotnet is not installed."
command -v vpk >/dev/null ||
    fail "the Velopack CLI is not installed: dotnet tool install --global vpk --version $VPK_VERSION"
command -v mksquashfs >/dev/null ||
    fail "mksquashfs is needed for the AppImage: install squashfs-tools (apt/pacman/dnf install squashfs-tools)."

installed_vpk="$(vpk --version 2>/dev/null | grep -oE '[0-9]+\.[0-9]+\.[0-9]+' | head -n1 || true)"
if [[ -n "$installed_vpk" && "$installed_vpk" != "$VPK_VERSION" ]]; then
    echo "warning: vpk $installed_vpk differs from the Velopack package ($VPK_VERSION)." \
        "Fix: dotnet tool update --global vpk --version $VPK_VERSION" >&2
fi

# publish_and_pack <project> <self-contained> <output dir> <vpk pack args...>
publish_and_pack() {
    local project="$1" self_contained="$2" output_directory="$3"
    shift 3
    local publish_directory="$repository_root/$project/bin/Release/net9.0/$RUNTIME/publish"

    # The output folder is emptied: GUI and CLI write to different ones so they never delete each other's assets.
    rm -rf "$publish_directory" "$output_directory"
    mkdir -p "$publish_directory" "$output_directory"

    echo "Publishing $project $version for $RUNTIME..."
    dotnet publish "$repository_root/$project/$project.csproj" \
        --configuration Release \
        --runtime "$RUNTIME" \
        --self-contained "$self_contained" \
        --output "$publish_directory" \
        --nologo \
        -p:Version="$version" \
        -p:InformationalVersion="$version" \
        -p:ReleaseDate="$release_date" \
        -p:DebugType=None \
        -p:DebugSymbols=false

    [[ -x "$publish_directory/$project" ]] ||
        fail "the published executable was not found at '$publish_directory/$project'."

    echo "Packing the Velopack release of $project..."
    vpk pack \
        --packVersion "$version" \
        --packDir "$publish_directory" \
        --mainExe "$project" \
        --outputDir "$output_directory" \
        --runtime "$RUNTIME" \
        "$@"

    compgen -G "$output_directory/*" >/dev/null || fail "Velopack produced no assets in '$output_directory'."
}

# write_checksums <output dir> <file name>: the same "<sha256> *<name>" lines as the .ps1 scripts.
write_checksums() {
    local output_directory="$1" checksum_file="$2"
    (
        cd "$output_directory"
        find . -maxdepth 1 -type f ! -name "$checksum_file" -printf '%f\n' | LC_ALL=C sort |
            while IFS= read -r name; do
                printf '%s *%s\n' "$(sha256sum -- "$name" | cut -d' ' -f1)" "$name"
            done >"$checksum_file"
    )
}

list_assets() {
    echo "Release assets created in $1"
    find "$1" -maxdepth 1 -type f -printf ' - %f\n' | LC_ALL=C sort
}

if [[ "$target" != cli ]]; then
    gui_output="$repository_root/release-assets"
    # Framework-dependent, like the Windows GUI: the AppImage needs the .NET 9 runtime on the machine.
    publish_and_pack ClientRenderer.GUI false "$gui_output" \
        --packId SosuBot.ClientRenderer \
        --channel linux
    write_checksums "$gui_output" SHA256SUMS-linux.txt
    list_assets "$gui_output"
fi

if [[ "$target" != gui ]]; then
    cli_output="$repository_root/release-assets-cli"
    # Self-contained: a render server needs no .NET runtime. Its own packId and channel keep it off the GUI feed.
    publish_and_pack ClientRenderer.CLI true "$cli_output" \
        --packId SosuBot.ClientRenderer.CLI \
        --packTitle "ClientRenderer CLI" \
        --channel linux-cli

    # The GUI assets go into the same GitHub Release, so no CLI asset may share a name with them.
    clashing="$(find "$cli_output" -maxdepth 1 -type f -printf '%f\n' |
        grep -E '^(SosuBot\.ClientRenderer[-.]|releases\.(win|linux)\.json$|assets\.(win|linux)\.json$|RELEASES(-linux)?$)' |
        grep -vE '^SosuBot\.ClientRenderer[-.]CLI' || true)"
    [[ -z "$clashing" ]] || fail "these CLI assets would overwrite GUI assets: $(echo "$clashing" | paste -sd, -)"

    write_checksums "$cli_output" SHA256SUMS-linux-cli.txt
    list_assets "$cli_output"
fi
