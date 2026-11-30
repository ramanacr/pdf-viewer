#!/usr/bin/env bash
# Takes the Google Play phone screenshots (fastlane/metadata/android/en-US/images/phoneScreenshots)
# on an emulator whose screen is 1080 x 2160 (hw.lcd.height = 2160, hw.lcd.density = 440 in the
# AVD's config.ini): Play allows at most 2:1. Each flow in this folder leaves the app on the
# screen to capture; the capture is flattened to 24-bit RGB, as Play refuses an alpha channel.
# The document is samples/SampleDocument.pdf, made with the engine's own API.
#
#   MAESTRO=... ADB=... src/PdfViewer.Android/e2e/store/shots.sh [name filter]
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../../.." && pwd)"
ADB="${ADB:-adb}"; MAESTRO="${MAESTRO:-maestro}"; FILTER="${1:-}"
APP=io.github.ramanacr.pdfviewer; ACTIVITY="$APP/crc64fd395df73aaabfab.MainActivity"
DEST="$ROOT/fastlane/metadata/android/en-US/images/phoneScreenshots"; OUT="$HERE/../out/store"
mkdir -p "$OUT"

size=$("$ADB" shell wm size | sed -n 's/Physical size: //p' | tr -d '\r')
[ "$size" = 1080x2160 ] || { echo "the emulator's screen is $size, not 1080x2160 (see the top of this script)"; exit 1; }

# A clean status bar (12:00, full battery and signal, no notifications) and no navigation bar.
"$ADB" shell settings put global sysui_demo_allowed 1
"$ADB" shell settings put global policy_control immersive.navigation=\*
demo() { "$ADB" shell am broadcast -a com.android.systemui.demo -e command "$@" >/dev/null; }
demo enter; demo clock -e hhmm 1200; demo battery -e level 100 -e plugged false
demo network -e wifi show -e level 4 -e mobile show -e datatype none -e level 4; demo notifications -e visible false

# The document, under a name that reads well in the toolbar.
NAME="Sample document.pdf"
"$ADB" push "$ROOT/samples/SampleDocument.pdf" "/sdcard/Download/$NAME" >/dev/null
"$ADB" shell am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d "file:///sdcard/Download/${NAME// /%20}" >/dev/null
sleep 5
ID=$("$ADB" shell content query --uri content://media/external/file --projection _id --where "\"_data LIKE '%/Download/$NAME'\"" | sed -n 's/.*_id=\([0-9]*\).*/\1/p' | head -1 | tr -d '\r')
[ -n "$ID" ] || { echo "the media store did not list $NAME"; exit 1; }

fail=0
for flow in "$HERE"/[0-9]*.yaml; do
  name=$(basename "$flow" .yaml)
  [ -n "$FILTER" ] && [[ "$name" != *"$FILTER"* ]] && continue
  "$ADB" shell pm clear $APP >/dev/null   # a clean start: no kept edits, night pages or layout from an earlier shot
  "$ADB" shell am start -a android.intent.action.VIEW -d "content://media/external/file/$ID" -t application/pdf --grant-read-uri-permission -n "$ACTIVITY" >/dev/null
  # Maestro's device server sometimes dies before the first step (see ../README.md): reset it and try once more.
  ok=0
  for try in 1 2; do
    "$ADB" shell am force-stop dev.mobile.maestro >/dev/null 2>&1; "$ADB" shell am force-stop dev.mobile.maestro.test >/dev/null 2>&1
    "$ADB" forward --remove-all >/dev/null 2>&1
    timeout 30m "$MAESTRO" test --no-ansi "$flow" > "$OUT/$name.log" 2>&1 && { ok=1; break; }
    grep -qE '\.\.\. (COMPLETED|FAILED)' "$OUT/$name.log" && break
  done
  if [ $ok = 1 ]; then
    sleep 3   # let the last frame and its tiles settle
    "$ADB" exec-out screencap -p > "$OUT/$name.raw.png"
    python3 -c "import sys; from PIL import Image; Image.open(sys.argv[1]).convert('RGB').save(sys.argv[2], optimize=True)" "$OUT/$name.raw.png" "$DEST/$name.png"
    echo "SHOT $name"
  else
    echo "FAIL $name (see $OUT/$name.log)"; fail=1
  fi
done
demo exit
"$ADB" shell settings put global policy_control null
exit $fail
