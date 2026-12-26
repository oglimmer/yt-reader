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
  install   Build, then copy the app to $(install_dir); list missing tools
  open      Open the installed app (or the built app if not installed)
  deps      Check the tools the app needs; install missing ones with Homebrew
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

# Only tells the user what is missing. Does not install anything.
warn_missing_tools() {
  local tool missing=()
  for tool in yt-dlp ffmpeg; do
    command -v "$tool" >/dev/null || missing+=("$tool")
  done
  if ((${#missing[@]})); then
    echo
    echo "WARNING: the app needs tools that are missing: ${missing[*]}"
    echo "Run: brew install ${missing[*]}"
  fi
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
  warn_missing_tools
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

cmd_deps() {
  local missing=0 tool
  command -v swift >/dev/null || { echo "missing: swift  -> run: xcode-select --install"; missing=1; }
  for tool in yt-dlp ffmpeg; do
    command -v "$tool" >/dev/null && continue
    if command -v brew >/dev/null; then
      echo "installing: $tool"
      brew install "$tool"
    else
      echo "missing: $tool  -> install Homebrew (https://brew.sh), then: brew install $tool"
      missing=1
    fi
  done
  command -v claude >/dev/null || { echo "missing: claude -> install Claude Code: https://claude.com/claude-code"; missing=1; }
  command -v sr-transcribe >/dev/null || [[ -x "$HOME/.local/bin/sr-transcribe" ]] || echo "optional: sr-transcribe (for videos without subtitles) -> in a sound-recorder clone: uv tool install ./transcribe"
  command -v magick >/dev/null || echo "optional: magick (only to rebuild the icon) -> brew install imagemagick"
  [[ $missing == 0 ]] && echo "All required tools found."
  return "$missing"
}

case "${1:-help}" in
  build) cmd_build ;;
  deps) cmd_deps ;;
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
