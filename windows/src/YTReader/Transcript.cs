using System.Globalization;
using System.Text.RegularExpressions;

namespace YTReader;

static partial class Transcript
{
    [GeneratedRegex("<[^>]*>")] private static partial Regex Tag();
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")] private static partial Regex Sound();

    /// Counts the words of a transcript, without timestamps and sound descriptions like "[Door opens]".
    /// Languages without spaces have few "words", so there every 3 letters count as one.
    public static int SpokenWords(string transcript)
    {
        var text = Sound().Replace(transcript, " ");
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetter));
        return Math.Max(words, text.Count(c => c >= '\u0E00' && char.IsLetter(c)) / 3);
    }

    /// Returns (start seconds, line). Removes the repeated lines of YouTube auto-captions.
    public static List<(double Start, string Text)> ParseVtt(string raw)
    {
        var result = new List<(double, string)>();
        var recent = new Queue<string>();
        foreach (var block in raw.Replace("\r\n", "\n").Split("\n\n"))
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            int ti = Array.FindIndex(lines, l => l.Contains("-->"));
            if (ti < 0) continue;
            double start = Seconds(lines[ti].Split("-->")[0]);
            foreach (var line in lines.Skip(ti + 1))
            {
                var clean = Cleanup(line);
                if (clean.Length == 0 || recent.Contains(clean)) continue;
                result.Add((start, clean));
                recent.Enqueue(clean);
                if (recent.Count > 3) recent.Dequeue();
            }
        }
        return result;
    }

    /// Joins lines into about 20-second paragraphs: "[m:ss] text ...".
    public static string Compact(IEnumerable<(double Start, string Text)> lines)
    {
        var output = new List<string>();
        double bucketStart = -1000;
        var current = new List<string>();
        void Flush()
        {
            if (current.Count > 0) output.Add($"[{Time.Format((int)bucketStart)}] {string.Join(' ', current)}");
        }
        foreach (var (t, line) in lines)
        {
            if (t - bucketStart >= 20)
            {
                Flush();
                bucketStart = t;
                current.Clear();
            }
            current.Add(line);
        }
        Flush();
        return string.Join("\n", output);
    }

    static double Seconds(string s) => s.Trim().Split(':').Aggregate(0.0, (sum, part) =>
        sum * 60 + (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0));

    static string Cleanup(string line) => Tag().Replace(line, "")
        .Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">")
        .Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&nbsp;", " ").Trim();
}
