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

source_apk="$root/publish/android/com.companyname.tp3.gui.maui-Signed.apk"
arm32_apk="$root/publish/android/com.companyname.tp3.gui.maui-arm32-Signed.apk"

if [[ -f "$source_apk" ]]; then
    work="$(mktemp -d "${TMPDIR:-/tmp}/tp3-arm32.XXXXXX")"
    trap 'rm -rf -- "$work"' EXIT
    python3 - "$source_apk" "$work/arm32-uncompressed.apk" <<'PY'
import sys
import zipfile

source, output = sys.argv[1:3]
with zipfile.ZipFile(source, "r") as zin, zipfile.ZipFile(output, "w") as zout:
    for info in zin.infolist():
        if info.filename.startswith(("lib/arm64-v8a/", "lib/x86/", "lib/x86_64/")):
            continue
        data = zin.read(info.filename)
        copy = zipfile.ZipInfo(info.filename, info.date_time)
        copy.compress_type = (
            zipfile.ZIP_STORED
            if info.filename in ("AndroidManifest.xml", "resources.arsc")
            else zipfile.ZIP_DEFLATED
        )
        copy.external_attr = info.external_attr
        copy.comment = info.comment
        copy.extra = info.extra
        zout.writestr(copy, data)
PY

    build_tools="$(find "$ANDROID_HOME/build-tools" -type f -name zipalign -printf '%h\n' | sort -V | tail -n 1)"
    apksigner="$(find "$ANDROID_HOME/build-tools" -type f -name apksigner -printf '%p\n' | sort -V | tail -n 1)"
    if [[ -z "$build_tools" || -z "$apksigner" ]]; then
        echo "Android build tools not found under $ANDROID_HOME." >&2
        exit 1
    fi

    JAVA_HOME="$JAVA_HOME" "$build_tools/zipalign" -p -f 4 \
        "$work/arm32-uncompressed.apk" "$work/arm32-aligned.apk"
    JAVA_HOME="$JAVA_HOME" "$apksigner" sign \
        --ks "$ANDROID_KEYSTORE_PATH" \
        --ks-key-alias "$ANDROID_KEY_ALIAS" \
        --ks-pass "env:ANDROID_KEYSTORE_PASSWORD" \
        --key-pass "env:ANDROID_KEY_PASSWORD" \
        "$work/arm32-aligned.apk"
    cp "$work/arm32-aligned.apk" "$arm32_apk"
fi
