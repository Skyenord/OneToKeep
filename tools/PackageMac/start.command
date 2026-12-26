#!/bin/bash
# Prepares OneToKeep on this Mac, checks it on made-up files, and opens it.
# It changes nothing outside this folder, apart from test files in the temporary folder, which it removes again.
cd "$(dirname "$0")" || exit 1
here="$PWD"
log="$here/Check result.txt"
start="$here/Start details.txt"

echo
echo "OneToKeep for Mac"
echo "-----------------"
if [ "$(sysctl -n hw.optional.arm64 2>/dev/null)" = "1" ]; then kind="osx-arm64"; else kind="osx-x64"; fi
system="$(sw_vers -productVersion)"
echo "macOS $system, $kind" | tee "$start"
if [ "${system%%.*}" -lt 14 ]; then
  echo "This Mac has macOS $system. OneToKeep needs macOS 14 or newer."
  exit 1
fi
if [ ! -d "parts/$kind" ]; then echo "The folder \"parts\" is missing. Please unpack the kit again."; exit 1; fi

echo
echo "1. Preparing the app"
# The app has no paid Apple certificate. This removes the "came from the internet" mark, for this folder only.
xattr -dr com.apple.quarantine "$here" 2>>"$start"
rm -rf "$here/OneToKeep.app"
cp -R "parts/$kind/OneToKeep.app" "$here/OneToKeep.app" || exit 1
codesign --force --deep --sign - "$here/OneToKeep.app" >>"$start" 2>&1 || {
  # The app already has a simple signature. A half-made new one is worse, so take a fresh copy.
  echo "   (codesign did not work. That is usually fine.)" | tee -a "$start"
  rm -rf "$here/OneToKeep.app"
  cp -R "parts/$kind/OneToKeep.app" "$here/OneToKeep.app" || exit 1
}

echo
echo "2. Checking the file safety on made-up files. This takes a few minutes."
"parts/$kind/check/OneToKeep.Tests" "$log"
checks=$?

echo
echo "3. Starting the app without a window"
data="$(mktemp -d)"
"$here/OneToKeep.app/Contents/MacOS/OneToKeep" --serve --data "$data" >"$data/address" 2>>"$start" &
app=$!
for _ in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15; do [ -s "$data/address" ] && break; sleep 1; done
address="$(head -1 "$data/address")"
if [ -n "$address" ] && curl -sL -c "$data/c" -b "$data/c" "$address" | grep -q "<title>OneToKeep"; then echo "   Works."; page=0; else echo "   Did not work."; page=1; fi
echo "page check: $page" >>"$start"
kill "$app" 2>/dev/null; wait "$app" 2>/dev/null
rm -rf "$data"

echo
if [ "$checks" -ne 0 ] || [ "$page" -ne 0 ]; then
  echo "Something did not go as expected, so please don't use the app on real files yet."
  echo "Send these two files from this folder: \"Check result.txt\" and \"Start details.txt\"."
  exit 1
fi
echo "Everything went well. Opening the app now."
open "$here/OneToKeep.app" 2>>"$start"
sleep 6
if pgrep -x OneToKeep >/dev/null; then
  echo "Now follow the short list in \"Read me first.txt\". Use the folder \"Sample files\" first."
else
  echo "The window did not stay open. Trying once more to find out why..."
  "$here/OneToKeep.app/Contents/MacOS/OneToKeep" >>"$start" 2>&1
  echo "Please send \"Start details.txt\" from this folder."
fi
