#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if [[ -z "${ANDROID_HOME:-}" && -z "${ANDROID_SDK_ROOT:-}" && -d "$HOME/.local/share/TP3/android-sdk" ]]; then
    export ANDROID_HOME="$HOME/.local/share/TP3/android-sdk"
fi
if [[ -z "${JAVA_HOME:-}" && -d "$HOME/.local/share/TP3/jdk" ]]; then
    export JAVA_HOME="$HOME/.local/share/TP3/jdk"
fi

dotnet publish "$root/src/TP3.GUI.Maui/TP3.GUI.Maui.csproj" \
    -c Release \
    -f net10.0-android \
    -p:MauiAndroidOnly=true \
    -p:AndroidPackageFormats=apk \
    -p:RunAOTCompilation=false \
    -o "$root/publish/android" \
    "$@"
