# YT Reader for Windows

A Windows app that turns a YouTube video into chapters you can read.

This is the Windows version of the macOS app in this repository. The features, the prompts and the icon are the same. The app itself is separate code (C# and WPF), because SwiftUI does not exist on Windows.

Paste a link, or drop a video file from your PC on the window. The app gets the transcript, asks Claude to split it into chapters with summaries, and adds a still frame from the video to each chapter.

## Requirements

- Windows 10 or 11 (64-bit)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (to build: the .NET 10 SDK)
- yt-dlp and ffmpeg: `winget install yt-dlp.yt-dlp` installs both
- [Claude Code](https://claude.com/claude-code) (`claude`), logged in

For video files and for YouTube videos without captions: speech-to-text on this PC. It downloads about 2.4 GB to `dist\speech` and is fast with an NVIDIA card. Without one, it runs on the processor and is much slower.

```powershell
powershell -ExecutionPolicy Bypass -File .\yt-reader.ps1 speech
```

The app tells you on the start page when a tool is missing.

## Build and run

In this folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\yt-reader.ps1 build
powershell -ExecutionPolicy Bypass -File .\yt-reader.ps1 open
```

Other commands: `test` (offline tests) and `deps` (checks the tools, installs yt-dlp and ffmpeg). `dist\YTReader.exe` is one file. You can copy it anywhere; take the `speech` folder along if you have it.

## Keyboard

| Keys | Action |
|------|--------|
| Ctrl+N | New video |
| Ctrl+K | Ask a question about the video |
| Ctrl+S | Download the summary as a Markdown file |
| Ctrl+1 / Ctrl+2 | English / German |
| Ctrl+7 / Ctrl+8 / Ctrl+9 | Coarse / medium / fine chapters |
| Ctrl++ / Ctrl+- / Ctrl+0 | Bigger / smaller / normal text (also Ctrl+mouse wheel) |
| Ctrl+, | Reading font |

## Differences from the macOS app

- Videos without captions: the macOS app uses `sr-transcribe`, which only runs on Apple Silicon. This app uses [whisper.cpp](https://github.com/ggml-org/whisper.cpp) with the Whisper large-v3-turbo model.
- Video files from your PC work too (drag and drop, the folder button, or paste the path). The app only reads the file. Clicking a time plays the video from there, in a player above the summary (Space: play or pause, arrow keys: 5 seconds back or forward). It plays what Windows can play; other types open in your default player with one click.
- Some creators upload subtitles with only sound effects. The app then uses YouTube's automatic captions, if they have more speech.
- "Delete" moves a video to the Recycle Bin.
- There is no "Rounded" reading font, because Windows has none.
- When a run fails, the video download stops at once.
- Claude always runs without your own Claude Code setup (`--safe-mode`), not only for questions.

## Data

Everything is in `%LOCALAPPDATA%\YTReader\<video-id>\`. The files have the same form as on macOS, so you can copy a video folder between the two.

## Project layout

| Path | What it is |
|------|------------|
| `src/YTReader/Pipeline.cs` | The yt-dlp → Claude → ffmpeg steps |
| `src/YTReader/Claude.cs` | Calls Claude; the prompt for questions |
| `src/YTReader/LocalVideo.cs`, `PlayerView.*` | Video files from this PC, and the player |
| `src/YTReader/Speech.cs` | Speech-to-text for videos without captions |
| `src/YTReader/Shell.cs` | Finds and runs the command-line tools |
| `src/YTReader/Store.cs` | The state of the window |
| `src/YTReader/*View*`, `AskPanel.cs`, `MainWindow.*` | The user interface |
| `tests/YTReader.Tests/` | Offline tests with stand-ins for the tools |

Without a window, for testing (`| Out-Host` makes PowerShell wait for the output):

```powershell
dist\YTReader.exe --cli <url, video file or video id> [en|de] [coarse|medium|fine] | Out-Host
dist\YTReader.exe --ask <video id> "<question>" | Out-Host
dist\YTReader.exe --snapshot <folder> | Out-Host
```
