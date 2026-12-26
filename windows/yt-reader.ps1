# Build, test and open YT Reader for Windows.
param([ValidateSet('build', 'test', 'deps', 'speech', 'open', 'help')][string]$Command = 'help')
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'dist\YTReader.exe'

function Test-Tool([string]$Name) { [bool](Get-Command $Name -ErrorAction SilentlyContinue) }

# Speech-to-text for videos without captions: whisper.cpp and a Whisper model, next to the app.
function Install-Speech {
    $target = Join-Path $PSScriptRoot 'dist\speech'
    $release = 'https://github.com/ggml-org/whisper.cpp/releases/download/b5907'
    $engine = if (Test-Tool 'nvidia-smi') {
        @{ Url = "$release/whisper-bin-win-cuda-12.4.0-x64.zip"; Hash = '34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039' }
    } else {   # no NVIDIA card: runs on the processor, much slower
        @{ Url = "$release/whisper-bin-x64.zip"; Hash = 'ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b' }
    }
    $files = @(
        @{ Name = 'engine.zip'; Url = $engine.Url; Hash = $engine.Hash },
        @{ Name = 'model.bin'; Url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo.bin'
           Hash = '1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69' },
        @{ Name = 'vad.bin'; Url = 'https://huggingface.co/ggml-org/whisper-vad/resolve/main/ggml-silero-v6.2.0.bin'
           Hash = '2aa269b785eeb53a82983a20501ddf7c1d9c48e33ab63a41391ac6c9f7fb6987' }
    )
    New-Item -ItemType Directory -Force $target | Out-Null
    Write-Host "Downloading speech-to-text to $target (about 2.4 GB with an NVIDIA card, else 1.6 GB)"
    $running = foreach ($f in $files) {
        $f.Path = Join-Path $target $f.Name
        if ((Test-Path $f.Path) -and (Get-FileHash $f.Path).Hash -eq $f.Hash) { continue }
        Start-Process curl.exe -NoNewWindow -PassThru -ArgumentList '-sSfL', '--retry', '3', '-o', "`"$($f.Path).part`"", $f.Url
    }
    $running | Wait-Process
    foreach ($f in $files) {
        if (Test-Path "$($f.Path).part") {
            if ((Get-FileHash "$($f.Path).part").Hash -ne $f.Hash) { throw "$($f.Name): the download is not complete or was changed. Run the command again." }
            Move-Item -Force "$($f.Path).part" $f.Path
        }
        elseif (-not (Test-Path $f.Path)) { throw "$($f.Name): the download failed." }
    }
    $unpacked = Join-Path $target 'unpacked'
    Expand-Archive (Join-Path $target 'engine.zip') $unpacked -Force
    $cli = Get-ChildItem $unpacked -Recurse -Filter whisper-cli.exe | Select-Object -First 1
    if (-not $cli) { throw 'whisper-cli.exe is not in the download.' }
    Move-Item -Force $cli.FullName $target
    Move-Item -Force (Join-Path $cli.DirectoryName '*.dll') $target
    Remove-Item -Recurse -Force $unpacked, (Join-Path $target 'engine.zip')
    Write-Host 'Speech-to-text is ready.'
}

switch ($Command) {
    'build' {
        $new = "$PSScriptRoot\src\YTReader\obj\publish"
        dotnet publish "$PSScriptRoot\src\YTReader" -c Release -p:PublishSingleFile=true -o $new --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
        $old = "$PSScriptRoot\dist\YTReader.old.exe"
        if (Test-Path $old) { Remove-Item $old -ErrorAction SilentlyContinue }
        try { Copy-Item "$new\YTReader.exe" $exe -Force }
        catch {
            # The app is open. Windows does not replace a running program, but it can rename it.
            if (Test-Path $old) { throw 'Two older versions of the app are still open. Close them and build again.' }
            Move-Item $exe $old
            Copy-Item "$new\YTReader.exe" $exe
            Write-Host 'The app is open. Close it and start it again to get the new version.'
        }
        Write-Host "Built: $exe"
    }
    'test' {
        dotnet run --project "$PSScriptRoot\tests\YTReader.Tests" -c Release
        exit $LASTEXITCODE
    }
    'deps' {
        # The yt-dlp package also installs ffmpeg and Deno (yt-dlp needs a JavaScript runtime for YouTube).
        if (-not (Test-Tool 'yt-dlp')) { winget install --id yt-dlp.yt-dlp -e }
        elseif (-not (Test-Tool 'ffmpeg')) { winget install --id yt-dlp.FFmpeg -e }
        else { Write-Host 'yt-dlp and ffmpeg: found' }
        if (Test-Tool 'claude') { Write-Host 'claude: found' }
        else { Write-Host 'claude: missing. Install Claude Code (https://claude.com/claude-code) and log in.' }
    }
    'speech' { Install-Speech }
    'open' {
        if (-not (Test-Path $exe)) { Write-Host 'Not built yet. Run: .\yt-reader.ps1 build'; exit 1 }
        Start-Process $exe
    }
    'help' {
        Write-Host @'
Usage: .\yt-reader.ps1 <command>

  build   Build dist\YTReader.exe
  test    Run the tests (offline)
  deps    Check the tools the app needs; install yt-dlp and ffmpeg with winget
  speech  Download speech-to-text for videos without captions (about 2.4 GB)
  open    Open the built app
'@
    }
}
