#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
sdk="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/.local/share/TP3/android-sdk}}"
jdk="${JAVA_HOME:-$HOME/.local/share/TP3/jdk}"
avd="${ANDROID_TV_AVD:-TP3_TV_API_36}"
adb="$sdk/platform-tools/adb"
emulator="$sdk/emulator/emulator"

if [[ ! -x "$adb" || ! -x "$emulator" ]]; then
    echo "Android SDK tools not found in $sdk." >&2
    exit 1
fi

find_emulator() {
    local serial state name
    while read -r serial state _; do
        [[ "$serial" == emulator-* && "$state" == device ]] || continue
        name="$("$adb" -s "$serial" emu avd name 2>/dev/null | tr -d '\r' | head -n 1)"
        if [[ "$name" == "$avd" ]]; then
            echo "$serial"
            return 0
        fi
    done < <("$adb" devices)
    return 1
}

serial="$(find_emulator || true)"
if [[ -z "$serial" ]]; then
    if ! "$emulator" -list-avds | grep -Fxq "$avd"; then
        echo "Android TV emulator '$avd' not found. Create it with an Android TV system image." >&2
        exit 1
    fi

    log_file="$(mktemp "${TMPDIR:-/tmp}/tp3-android-tv.XXXXXX")"
    trap 'rm -f -- "$log_file"' EXIT
    setsid -f "$emulator" -avd "$avd" </dev/null >"$log_file" 2>&1
    echo "Starting Android TV emulator $avd..."
    deadline=$((SECONDS + 180))
    while [[ -z "$serial" && $SECONDS -lt $deadline ]]; do
        serial="$(find_emulator || true)"
        [[ -n "$serial" ]] || sleep 2
    done
    if [[ -z "$serial" ]]; then
        echo "Android TV emulator did not start within 180 seconds." >&2
        tail -n 40 "$log_file" >&2
        exit 1
    fi
fi

echo "Waiting for $avd ($serial) to boot..."
deadline=$((SECONDS + 180))
until [[ "$("$adb" -s "$serial" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" == 1 ]]; do
    if (( SECONDS >= deadline )); then
        echo "Android TV emulator did not finish booting within 180 seconds." >&2
        exit 1
    fi
    sleep 2
done

dotnet build "$root/src/TP3.GUI.Maui/TP3.GUI.Maui.csproj" \
    -t:Run -f net10.0-android -p:MauiAndroidOnly=true \
    -p:EmbedAssembliesIntoApk=true -p:AndroidSdkDirectory="$sdk" \
    -p:JavaSdkDirectory="$jdk" -p:Device="$serial"
