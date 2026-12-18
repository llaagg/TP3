#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

: "${ANDROID_KEYSTORE_PATH:?Set ANDROID_KEYSTORE_PATH to the release keystore}"
: "${ANDROID_KEYSTORE_PASSWORD:?Set ANDROID_KEYSTORE_PASSWORD}"
: "${ANDROID_KEY_ALIAS:?Set ANDROID_KEY_ALIAS}"
: "${ANDROID_KEY_PASSWORD:?Set ANDROID_KEY_PASSWORD}"
: "${ANDROID_VERSION_CODE:?Set ANDROID_VERSION_CODE to a higher version code than the previous release}"

if [[ ! -f "$ANDROID_KEYSTORE_PATH" ]]; then
    echo "Android signing keystore not found: $ANDROID_KEYSTORE_PATH" >&2
    exit 1
fi
ANDROID_KEYSTORE_PATH="$(cd "$(dirname "$ANDROID_KEYSTORE_PATH")" && pwd)/$(basename "$ANDROID_KEYSTORE_PATH")"
if [[ ! "$ANDROID_VERSION_CODE" =~ ^[1-9][0-9]*$ ]] || (( ${#ANDROID_VERSION_CODE} > 10 )) || (( ANDROID_VERSION_CODE > 2100000000 )); then
    echo "ANDROID_VERSION_CODE must be an integer between 1 and 2100000000." >&2
    exit 1
fi

if [[ -z "${ANDROID_HOME:-}" && -z "${ANDROID_SDK_ROOT:-}" && -d "$HOME/.local/share/TP3/android-sdk" ]]; then
    export ANDROID_HOME="$HOME/.local/share/TP3/android-sdk"
fi
if [[ -z "${JAVA_HOME:-}" && -d "$HOME/.local/share/TP3/jdk" ]]; then
    export JAVA_HOME="$HOME/.local/share/TP3/jdk"
fi

# Android's incremental manifest generation may reuse an earlier version code.
dotnet clean "$root/src/TP3.GUI.Maui/TP3.GUI.Maui.csproj" \
    -c Release \
    -f net10.0-android \
    -p:MauiAndroidOnly=true

dotnet publish "$root/src/TP3.GUI.Maui/TP3.GUI.Maui.csproj" \
    "$@" \
    -c Release \
    -f net10.0-android \
    -p:MauiAndroidOnly=true \
    -p:AndroidPackageFormats=apk \
    -p:RunAOTCompilation=false \
    -p:ApplicationVersion="$ANDROID_VERSION_CODE" \
    -p:AndroidKeyStore=true \
    -p:AndroidSigningKeyStore="$ANDROID_KEYSTORE_PATH" \
    -p:AndroidSigningKeyAlias="$ANDROID_KEY_ALIAS" \
    -p:AndroidSigningStorePass=env:ANDROID_KEYSTORE_PASSWORD \
    -p:AndroidSigningKeyPass=env:ANDROID_KEY_PASSWORD \
    -o "$root/publish/android"
