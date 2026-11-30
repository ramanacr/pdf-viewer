#!/usr/bin/env bash
# Runs the Maestro scenarios against a connected device or emulator and prints one line per flow:
#   PASS <flow>   or   FAIL <flow>: <reason>   (with a screenshot path and the app's crash lines)
# Usage: e2e/run.sh [--install <apk>] [flow-name-filter]
# Each flow names, in its header comments, the document it starts on (# doc: sample|scan|attached|none) and,
# for tools that save a file, what the file must be (# expect-file: <glob in /sdcard/Download>,
# # expect-grep: <regex the file must contain>, # expect-absent: <regex it must not contain>). Files are checked on the host, not on screen.
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../.." && pwd)"
ADB="${ADB:-adb}"; MAESTRO="${MAESTRO:-maestro}"
APP=io.github.ramanacr.pdfviewer
ACTIVITY="$APP/crc64fd395df73aaabfab.MainActivity"
OUT="${E2E_OUT:-$HERE/out}"; mkdir -p "$OUT"
if [ "${1:-}" = "--install" ]; then "$ADB" install -r "$2" >/dev/null || { echo "install failed"; exit 1; }; shift 2; fi
FILTER="${1:-}"

"$ADB" get-state >/dev/null 2>&1 || { echo "no device"; exit 1; }
"$ADB" shell settings put global hide_error_dialogs 1 >/dev/null 2>&1

# Fixtures: the repository's sample, and an image-only scan made here (for OCR). They live outside
# /sdcard/Download, where the tools save and expect-file globs delete, so no glob can remove them.
FIX=/sdcard/Documents/pdfviewer-e2e
"$ADB" shell mkdir -p "$FIX"
python3 "$HERE/make_scan.py" "$OUT/scan.pdf" || exit 1
python3 "$HERE/make_attached.py" "$ROOT/samples/SampleDocument.pdf" "$OUT/attached.pdf" || exit 1
push() { "$ADB" push "$1" "$FIX/$2" >/dev/null && "$ADB" shell am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d "file://$FIX/$2" >/dev/null; }
push "$ROOT/samples/SampleDocument.pdf" SampleDocument.pdf
push "$OUT/scan.pdf" scan.pdf
push "$OUT/attached.pdf" attached.pdf
# Form data to import (flow 20): fills the sample's "name" field.
cat > "$OUT/form.xfdf" <<'XF'
<?xml version="1.0" encoding="UTF-8"?>
<xfdf xmlns="http://ns.adobe.com/xfdf/" xml:space="preserve"><f href="SampleDocument.pdf"/><fields><field name="name"><value>E2E Tester</value></field></fields></xfdf>
XF
"$ADB" push "$OUT/form.xfdf" "$FIX/form.xfdf" >/dev/null
# A throw-away certificate (password "test") for the signing flow; legacy ciphers load everywhere.
if [ ! -s "$OUT/test.pfx" ] && command -v openssl >/dev/null; then
  openssl req -x509 -newkey rsa:2048 -nodes -keyout "$OUT/test.key" -out "$OUT/test.crt" -days 3650 -subj "/CN=E2E Signer" >/dev/null 2>&1 &&
  openssl pkcs12 -export -inkey "$OUT/test.key" -in "$OUT/test.crt" -out "$OUT/test.pfx" -passout pass:test \
    -keypbe PBE-SHA1-3DES -certpbe PBE-SHA1-3DES -macalg sha1 >/dev/null 2>&1
fi
[ -s "$OUT/test.pfx" ] && "$ADB" push "$OUT/test.pfx" "$FIX/test.pfx" >/dev/null
# A picture and a text file for the Create flows (PDF from pictures / a text file, Combine).
python3 -c "
from PIL import Image, ImageDraw
im = Image.new('RGB', (600, 400), (240, 240, 255)); d = ImageDraw.Draw(im)
d.rectangle((40, 40, 560, 360), outline=(200, 0, 50), width=8); d.text((80, 180), 'E2E picture', fill=(0, 0, 0))
im.save('$OUT/e2e-picture.png')" || exit 1
printf 'E2E text file\nSecond line of the text.\n' > "$OUT/e2e-note.txt"
push "$OUT/e2e-picture.png" e2e-picture.png
"$ADB" push "$OUT/e2e-note.txt" "$FIX/e2e-note.txt" >/dev/null
sleep 3
media_id() { "$ADB" shell content query --uri content://media/external/file --projection _id --where "\"_data LIKE '%/pdfviewer-e2e/$1'\"" | sed -n 's/.*_id=\([0-9]*\).*/\1/p' | head -1 | tr -d '\r'; }
ID_sample=$(media_id SampleDocument.pdf); ID_scan=$(media_id scan.pdf); ID_attached=$(media_id attached.pdf)
[ -n "$ID_sample" ] && [ -n "$ID_scan" ] || { echo "fixtures not in the media store"; exit 1; }

# The camera app (flow 41) asks for its own permissions on first use: grant them, best effort.
for perm in CAMERA RECORD_AUDIO ACCESS_FINE_LOCATION ACCESS_COARSE_LOCATION READ_EXTERNAL_STORAGE WRITE_EXTERNAL_STORAGE; do
  "$ADB" shell pm grant com.android.camera2 android.permission.$perm >/dev/null 2>&1
done

# A flow that runs past FLOW_TIMEOUT is stopped: a hung Maestro must not stall the whole run.
# (The slowest flows wait up to 15 minutes for one step on the software-rendered emulator.)
FLOW_TIMEOUT="${FLOW_TIMEOUT:-45m}"
run_flow() { timeout --kill-after=30s "$FLOW_TIMEOUT" "$MAESTRO" test --no-ansi "$1" > "$2" 2>&1; }

pass=0; fail=0; bugs=0
for flow in "$HERE"/flows/*.yaml; do
  name=$(basename "$flow" .yaml)
  [ -n "$FILTER" ] && [[ "$name" != *"$FILTER"* ]] && continue
  doc=$(sed -n 's/^# doc: *//p' "$flow"); glob=$(sed -n 's/^# expect-file: *//p' "$flow"); grepre=$(sed -n 's/^# expect-grep: *//p' "$flow"); absent=$(sed -n 's/^# expect-absent: *//p' "$flow")
  tasks=$(sed -n 's/^# expect-tasks: *//p' "$flow"); known=$(sed -n 's/^# known-bug: *//p' "$flow")
  # The device shell reads the glob: names have spaces and parentheses ("… (protected).pdf").
  glob=$(printf '%s' "$glob" | sed 's/[() ]/\\&/g')
  # A clean start on the flow's document; files a flow is to make must not be there before it.
  "$ADB" shell am force-stop $APP; "$ADB" logcat -c
  [ -n "$glob" ] && "$ADB" shell "rm -f /sdcard/Download/$glob" 2>/dev/null
  case "$doc" in
    sample) "$ADB" shell am start -a android.intent.action.VIEW -d "content://media/external/file/$ID_sample" -t application/pdf --grant-read-uri-permission -n "$ACTIVITY" >/dev/null ;;
    scan)   "$ADB" shell am start -a android.intent.action.VIEW -d "content://media/external/file/$ID_scan" -t application/pdf --grant-read-uri-permission -n "$ACTIVITY" >/dev/null ;;
    attached) "$ADB" shell am start -a android.intent.action.VIEW -d "content://media/external/file/$ID_attached" -t application/pdf --grant-read-uri-permission -n "$ACTIVITY" >/dev/null ;;
    *)      "$ADB" shell am start -n "$ACTIVITY" >/dev/null ;;
  esac
  reason=""
  ok=1; run_flow "$flow" "$OUT/$name.log" || ok=0
  # On the emulator Maestro now and then quits, or hangs, before its first step (no "COMPLETED" or
  # "FAILED" line): that is Maestro, not the app. Its device server is restarted and the flow runs again.
  # Right after a hang its server can still be dead ("Device server died during 'deviceInfo'"), so it gets two more tries.
  for retry in 1 2; do
    [ $ok = 1 ] && break
    grep -qE '\.\.\. (COMPLETED|FAILED)' "$OUT/$name.log" && break
    echo "  note: Maestro quit before $name's first step; running it again"
    "$ADB" shell am force-stop dev.mobile.maestro >/dev/null 2>&1; "$ADB" shell am force-stop dev.mobile.maestro.test >/dev/null 2>&1
    "$ADB" forward --remove-all >/dev/null 2>&1; sleep 15
    ok=1; run_flow "$flow" "$OUT/$name.log" || ok=0
  done
  if [ $ok = 0 ]; then
    reason=$(grep -m1 -iE 'failed|not found|error|assertion' "$OUT/$name.log" | cut -c1-160)
    [ -z "$reason" ] && reason="maestro failed (see $OUT/$name.log)"
  fi
  if [ -z "$reason" ] && [ -n "$glob" ]; then
    # Tools that only toast their result may still be writing when the flow ends: wait for the file.
    for _ in $(seq 30); do
      file=$("$ADB" shell "ls /sdcard/Download/$glob 2>/dev/null" | head -1 | tr -d '\r')
      [ -n "$file" ] && break; sleep 2
    done; sleep 1
    if [ -z "$file" ]; then reason="no file /sdcard/Download/$glob"
    else
      "$ADB" pull "$file" "$OUT/$name.out" >/dev/null 2>&1
      [ -s "$OUT/$name.out" ] || reason="empty file $file"
      [ -z "$reason" ] && [ -n "$grepre" ] && ! grep -aqE "$grepre" "$OUT/$name.out" && reason="file lacks /$grepre/"
      [ -z "$reason" ] && [ -n "$absent" ] && grep -aqE "$absent" "$OUT/$name.out" && reason="file has /$absent/"
    fi
  fi
  if [ -z "$reason" ] && [ -n "$tasks" ]; then
    found=$("$ADB" shell dumpsys activity activities | grep -cE "^ +\* TaskRecord\{.* A=$APP ")
    [ "$found" = "$tasks" ] || reason="expected $tasks tasks of $APP, found $found"
  fi
  crash=$("$ADB" logcat -d | grep -E 'FATAL EXCEPTION|E AndroidRuntime|F monodroid' | head -3)
  [ -z "$reason" ] && [ -n "$crash" ] && reason="crash: $(echo "$crash" | head -1 | cut -c1-140)"
  if [ -z "$reason" ]; then echo "PASS $name"; pass=$((pass+1)); [ -n "$known" ] && echo "  note: $name passes now; remove its # known-bug header"
  elif [ -n "$known" ]; then echo "BUG  $name (known: $known): $reason"; bugs=$((bugs+1))
  else
    "$ADB" exec-out screencap -p > "$OUT/$name.png" 2>/dev/null
    echo "FAIL $name: $reason  [screen: $OUT/$name.png, log: $OUT/$name.log]"; fail=$((fail+1))
  fi
done
echo "$pass passed, $fail failed, $bugs known bugs"
[ "$fail" -eq 0 ]
