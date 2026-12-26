using System.IO;

namespace YTReader;

/// Speech to text with whisper.cpp, for videos without captions and for video files. `yt-reader.ps1 speech` puts the program and the models in "speech" next to the app.
static class Speech
{
    public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "speech");
    static string Model => Path.Combine(Folder, "model.bin");
    /// Finds the parts with speech. Without it, the model invents text for music and silence.
    static string VoiceDetector => Path.Combine(Folder, "vad.bin");

    public static bool Ready => Shell.Has("whisper-cli") && File.Exists(Model) && File.Exists(VoiceDetector);

    public static void Require()
    {
        if (!Ready) throw new ToolError("This video has no captions. The app can turn speech into text, but that is not set up yet. "
            + "Run this in the YT Reader project folder (downloads about 2.4 GB):\n"
            + "powershell -ExecutionPolicy Bypass -File .\\yt-reader.ps1 speech");
    }

    /// Transcribes a 16 kHz mono WAV file. The language is detected.
    public static async Task<string> ToVtt(string wav)
    {
        var output = Path.ChangeExtension(wav, null);
        // Runs in its own folder with short model names: whisper.cpp crashes when a model path has letters like "ü".
        await Shell.Run("whisper-cli", ["-m", Path.GetFileName(Model), "-f", wav, "-l", "auto", "--vad", "-vm", Path.GetFileName(VoiceDetector),
            "-sns", "-np", "-ovtt", "-of", output], Folder);
        var vtt = output + ".vtt";
        return File.Exists(vtt) ? await File.ReadAllTextAsync(vtt) : throw new ToolError("The speech-to-text program saved no text.");
    }
}
