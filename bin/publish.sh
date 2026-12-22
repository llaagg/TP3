#!/bin/bash

set -euo pipefail

PATH_RELATIVE_TO_SELF=$(dirname "$0")/../
OUTPUT=$PATH_RELATIVE_TO_SELF/publish
SERVER_PROJECT=$PATH_RELATIVE_TO_SELF/src/TP3.Server/TP3.Server.csproj
CLIENT_PROJECT=$PATH_RELATIVE_TO_SELF/src/TP3.CLI/TP3.CLI.csproj
MOBILE=false

for arg in "$@"; do
    case "$arg" in
        --mobile)
            MOBILE=true
            ;;
        -h|--help)
            echo "Usage: $0 [--mobile]"
            echo "  --mobile  Also publish the signed Android APK"
            exit 0
            ;;
        *)
            echo "Unknown option: $arg" >&2
            exit 2
            ;;
    esac
done

if [[ "$MOBILE" == true ]]; then
    "$PATH_RELATIVE_TO_SELF/bin/publish-android.sh"
fi

# list of architectures
ARCHS=("linux-x64" "win-x64" "linux-arm")

# publish for each architecture in ARCHS
for ARCH in "${ARCHS[@]}"; do
    dotnet publish "$SERVER_PROJECT" \
        -c Release -r "$ARCH" \
        -p:PublishSingleFile=true \
        -p:DebugSymbols=false \
        -p:PublishTrimmed=true \
        --self-contained true \
        -o "$OUTPUT/server-$ARCH"

    dotnet publish "$CLIENT_PROJECT" \
        -c Release -r "$ARCH" \
        -p:PublishSingleFile=true \
        -p:DebugSymbols=false \
        -p:PublishTrimmed=true \
        --self-contained true \
        -o "$OUTPUT/cli-$ARCH"

    cli_executable="$OUTPUT/cli-$ARCH/tp3"
    [[ $ARCH == win-* ]] && cli_executable+=.exe
    if [[ ! -f "$cli_executable" ]]; then
        echo "Published CLI not found: $cli_executable" >&2
        exit 1
    fi
    echo "Published CLI: $cli_executable"
done
