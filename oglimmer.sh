#!/usr/bin/env bash
# Build, install and open YT Reader.
set -euo pipefail
cd "$(dirname "$0")"

APP_NAME="YT Reader.app"
BUILT="build/$APP_NAME"
LSREGISTER=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister

# /Applications if we can write there, else ~/Applications.
install_dir() {
  if [[ -w /Applications ]]; then echo /Applications; else echo "$HOME/Applications"; fi
}

usage() {
  cat <<EOF
Usage: ./oglimmer.sh <command>

Commands:
  build     Build "$BUILT" (release, with icon)
  install   Build, then copy the app to $(install_dir)
  open      Open the installed app (or the built app if not installed)
  help      Show this help
EOF
}

quit_app() {
  if pgrep -x YTReader >/dev/null; then
    osascript -e 'quit app "YT Reader"' >/dev/null 2>&1 || pkill -x YTReader || true
    sleep 1
  fi
}

cmd_build() {
  ./scripts/build-app.sh
}

cmd_install() {
  cmd_build
  local dir
  dir=$(install_dir)
  mkdir -p "$dir"
  quit_app
  rm -rf "${dir:?}/$APP_NAME"
  cp -R "$BUILT" "$dir/"
  "$LSREGISTER" -f "$dir/$APP_NAME"
  echo "Installed: $dir/$APP_NAME"
}

cmd_open() {
  local installed
  installed="$(install_dir)/$APP_NAME"
  if [[ -d "$installed" ]]; then
    open "$installed"
  elif [[ -d "$BUILT" ]]; then
    open "$BUILT"
  else
    echo "No app found. Run: ./oglimmer.sh build" >&2
    exit 1
  fi
}

case "${1:-help}" in
  build) cmd_build ;;
  install) cmd_install ;;
  open) cmd_open ;;
  help | -h | --help) usage ;;
  *)
    echo "Unknown command: $1" >&2
    echo >&2
    usage >&2
    exit 1
    ;;
esac
