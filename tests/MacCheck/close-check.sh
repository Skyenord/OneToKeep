#!/bin/bash
# Checks that choices made right before OneToKeep is closed are saved. It opens the real window, so it runs on GitHub's Macs and not in the tests.
# It builds a copy of the app in which the page makes the choices by itself, and in which saving takes three seconds.
# Usage, from the main folder and after PackageMac: bash tests/MacCheck/close-check.sh <OneToKeep.app> <empty folder to work in>
set -u
app="$1"; mkdir -p "$2"; work="$(cd "$2" && pwd)"
page=src/OneToKeep.App/wwwroot/app.js
[ "$(uname -m)" = arm64 ] && kind=osx-arm64 || kind=osx-x64

mkdir -p "$work/files/one" "$work/files/two"
for n in 1 2 3 4; do echo "sample $n" | tee "$work/files/one/$n.txt" >"$work/files/two/$n.txt"; done

cp "$page" "$work/page.js"
trap 'cp "$work/page.js" "$page"' EXIT
sed -i '' "s|const r = await post('/api/decide'|await new Promise(r => setTimeout(r, 3000)); const r = await post('/api/decide'|" "$page"
grep -q "setTimeout(r, 3000)); const r" "$page" || { echo "The page has changed, so this check has to change too."; exit 1; }
cat >>"$page" <<END
;(async () => {
  const wait = ms => new Promise(r => setTimeout(r, ms));
  if (!(await get('/api/data')).id) {
    await post('/api/scan/start', { locations: ['$work/files'] });
    while (!(await get('/api/data')).id) await wait(200);
    return location.reload();
  }
  while (!D || !D.files) await wait(100);
  await wait(1000);
  const seen = new Set();
  D.files.forEach((f, i) => { if (seen.has(f[G_])) decide({ [i]: 'r' }); seen.add(f[G_]); });
})();
END
dotnet publish src/OneToKeep.App -c Release -r "$kind" -p:PublishSingleFile=true -o "$work/program" -v q -clp:NoSummary || exit 1
cp -R "$app" "$work/OneToKeep.app" && cp "$work/program/OneToKeep" "$work/OneToKeep.app/Contents/MacOS/OneToKeep" || exit 1

marks() { grep -o '"r"' "$1/decisions.json" 2>/dev/null | wc -l | tr -d ' '; }
bad=0
# The first choice is saved by itself. The other three wait for it, so they are not on the disk yet when the app is closed.
try() { # name, marks to wait for, how to close
  local data="$work/data-$1" pid seconds=0
  "$work/OneToKeep.app/Contents/MacOS/OneToKeep" --data "$data" >"$work/$1.txt" 2>&1 &
  pid=$!
  for _ in $(seq 300); do [ "$(marks "$data")" -ge "$2" ] && break; sleep 0.2; done
  local before; before="$(marks "$data")"
  sleep 0.3
  "$3" "$pid" || { echo "$1: closing did not work"; bad=1; }
  while kill -0 "$pid" 2>/dev/null && [ "$seconds" -lt 15 ]; do sleep 1; seconds=$((seconds + 1)); done
  if kill -0 "$pid" 2>/dev/null; then echo "$1: still open after 15 seconds"; osascript -e "tell application \"System Events\" to count windows of (first process whose unix id is $pid)"; sample "$pid" 1 -mayDie 2>/dev/null | grep -A 45 "Call graph"; kill -9 "$pid"; bad=1; fi
  echo "$1: $before of 4 choices saved before closing, $(marks "$data") after, closed in about $seconds s"
  [ "$(marks "$data")" -eq 4 ] || bad=1
  cat "$work/$1.txt"
}
quit() { osascript -l JavaScript -e "ObjC.import('AppKit'); \$.NSRunningApplication.runningApplicationWithProcessIdentifier($1).terminate" | grep -q true; }
button() { osascript -e "tell application \"System Events\" to tell (first process whose unix id is $1) to click (first button of window 1 whose subrole is \"AXCloseButton\")"; }
try quit 1 quit
try button 1 button
try quit-later 4 quit
try button-later 4 button
exit "$bad"
