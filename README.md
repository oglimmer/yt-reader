# YT Reader

An app that turns a YouTube video into chapters you can read.

Paste a link. The app gets the transcript, asks Claude to split it into chapters with summaries, and adds a still frame from the video to each chapter.

There are two versions. They have the same main features, but separate code. Each folder has its own readme and build script.

| Folder | What it is | Build |
|--------|------------|-------|
| [`macos/`](macos/README.md) | The macOS app (Swift, SwiftUI) | `cd macos && ./oglimmer.sh build` |
| [`windows/`](windows/README.md) | The Windows app (C#, WPF) | `cd windows`, then `powershell -ExecutionPolicy Bypass -File .\yt-reader.ps1 build` |
