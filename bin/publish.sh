#!/bin/bash

set -euo pipefail

PATH_RELATIVE_TO_SELF=$(dirname "$0")/../
OUTPUT=$PATH_RELATIVE_TO_SELF/publish
SERVER_PROJECT=$PATH_RELATIVE_TO_SELF/src/TP3.Server/TP3.Server.csproj
CLIENT_PROJECT=$PATH_RELATIVE_TO_SELF/src/TP3.CLI/TP3.CLI.csproj

"$PATH_RELATIVE_TO_SELF/bin/publish-android.sh"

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
done
