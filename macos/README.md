# YT Reader for macOS

A macOS app that turns a YouTube video into chapters you can read.

Paste a link, or drop a video file from your Mac on the window. The app gets the transcript, asks Claude to split it into chapters with summaries, and adds a still frame from the video to each chapter.

There is also a Windows version, see [windows/README.md](../windows/README.md).

## Features

- Output in English or German.
- Three chapter sizes: coarse, medium, fine. The chapter count also scales with the video length.
- Uses the creator's own chapters as hints, when the video has them.
- Ask questions about a video (⌘K). Claude answers from the transcript, summaries and video info. The times in an answer link to that moment in the video.
- Video files from your Mac: drop them, choose them with the folder button, or paste the path. The app only reads the file. A click on a time plays the video from there, in a player above the summary (Space: play or pause, arrow keys: 5 seconds back or forward). It plays what macOS can play; other types open in your default player with one click.
- Save a summary as a Markdown file (⌘S).
- Reading font settings.
- All results are kept on disk, so you can open them again later.

## Requirements

- macOS 14 or newer
- Swift 5.10 toolchain (full Xcode; the Command Line Tools alone cannot build SwiftUI `@State` with the macOS 27 SDK)
- [yt-dlp](https://github.com/yt-dlp/yt-dlp): `brew install yt-dlp`
- [ffmpeg](https://ffmpeg.org): `brew install ffmpeg`
- [Claude Code](https://claude.com/claude-code) (`claude` CLI), logged in
- Optional, for video files and for videos without subtitles: `sr-transcribe` from the [sound-recorder](https://github.com/oglimmer/sound-recorder) repo. In a clone of that repo: `uv tool install ./transcribe`. It turns speech into text on this Mac (Qwen3-ASR, about 2.5 GB model, downloaded once).

No Swift packages are needed. The app only uses Apple frameworks (SwiftUI, AppKit, Foundation).

Only to rebuild the icon (`scripts/make-icon.sh`): [ImageMagick](https://imagemagick.org) (`brew install imagemagick`) and full Xcode (for `xcrun actool`). The compiled icon is already in git, so a normal build does not need them.

The app looks for these tools in `/opt/homebrew/bin`, `/usr/local/bin`, `~/.local/bin`, `~/.claude/local` and `~/.bun/bin`.

## Build and run

Run these in the `macos/` folder:

```sh
./oglimmer.sh deps      # checks the tools; installs yt-dlp and ffmpeg with Homebrew if missing
./oglimmer.sh build     # builds "build/YT Reader.app"
./oglimmer.sh install   # builds, then copies the app to /Applications (or ~/Applications)
./oglimmer.sh open      # opens the installed app
```

For a quick dev run without the app bundle: `swift run`.

## How it works

1. `yt-dlp` reads the video info and downloads the subtitles.
   Some creators upload subtitles with only sound effects. The app then uses the automatic captions, if they have more speech.
   If the video has no subtitles, `yt-dlp` downloads the audio and `sr-transcribe` makes the transcript.
2. The transcript goes to `claude -p` with a JSON schema. Claude returns chapters and summaries.
3. `yt-dlp` downloads the video. `ffmpeg` takes one frame per chapter.

For a video file, `sr-transcribe` makes the transcript and nothing is downloaded.

Claude always runs without tools and without your own Claude Code setup (`--safe-mode`), because the transcript is text from strangers.

Questions also go to `claude -p`, with all saved text about the video and your earlier questions. The pictures are not sent. The answers are saved in `questions.json`.

Data is stored in `~/Library/Application Support/YTReader/<video-id>/`. "Move to Trash" moves that folder to the Trash. The Windows app uses the same files.

For testing, `YTREADER_DATA=<folder>` uses another data folder.

## Project layout

| Path | What it is |
|------|------------|
| `Sources/YTReader/` | The SwiftUI app |
| `Sources/YTReader/Pipeline.swift` | The yt-dlp → Claude → ffmpeg steps |
| `Sources/YTReader/LocalVideo.swift`, `Player.swift` | Video files from this Mac, and the player |
| `Sources/YTReader/Claude.swift` | Calls Claude |
| `Sources/YTReader/Shell.swift` | Finds, runs and stops the command-line tools |
| `Sources/YTReader/Ask.swift` | The question panel and its Claude prompt |
| `scripts/build-app.sh` | Builds and ad-hoc signs the `.app` bundle |
| `scripts/make-icon.sh` | Compiles the app icon from `assets/` |
| `oglimmer.sh` | Build / install / open helper |
