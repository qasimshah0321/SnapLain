using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Text;

namespace SnapLain.VideoEditor;

/// <summary>A line of speech and when it's said, in the recording's time.</summary>
public sealed record Caption(TimeSpan Start, TimeSpan End, string Text);

/// <summary>
/// Writes down what's said in a recording, with Windows' own speech recognition: offline, nothing leaves the
/// PC. The sound is decoded and handed to the recognizer as 16 kHz mono; each phrase it hears becomes one or more
/// short captions, timed by where in the sound it was heard. Accuracy is that of Windows dictation, so the
/// captions are made as ordinary text on the timeline, to be corrected by hand. Runs on a worker thread.
/// </summary>
public static class Captioner
{
    const int Rate = 16000;
    const int MaxWords = 7; // per caption, so each fits on a line or two
    static readonly TimeSpan MaxLength = TimeSpan.FromSeconds(4);

    /// <summary>The installed recognizer for the user's language (else any), or null if Windows has none.</summary>
    public static RecognizerInfo? FindRecognizer()
    {
        try
        {
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            var culture = CultureInfo.CurrentUICulture;
            return installed.FirstOrDefault(r => r.Culture.Name == culture.Name)
                ?? installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == culture.TwoLetterISOLanguageName)
                ?? installed.FirstOrDefault(r => r.Culture.Name == "en-US")
                ?? installed.FirstOrDefault();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>The captions for <paramref name="video"/>'s sound; empty if nothing was understood.</summary>
    /// <exception cref="InvalidOperationException">No speech recognizer, or no sound in the video.</exception>
    public static List<Caption> Transcribe(string video, IProgress<double>? progress, CancellationToken cancel)
    {
        var recognizer = FindRecognizer() ?? throw new InvalidOperationException(
            "Windows has no speech recognition installed. Add it in Settings › Time & language › Speech.");
        var sound = DecodeSound(video, cancel);
        if (sound.Length < Rate / 2 * 2)
            throw new InvalidOperationException("This video has no sound to make captions from.");

        var phrases = new List<(TimeSpan Start, TimeSpan Length, string[] Words)>();
        using var engine = new SpeechRecognitionEngine(recognizer);
        using var input = new MemoryStream(sound, writable: false);
        engine.SetInputToAudioStream(input, new SpeechAudioFormatInfo(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        engine.LoadGrammar(new DictationGrammar());
        // Pauses this long end a phrase, so captions break where the speaker breaks.
        engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(350);
        engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(500);

        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        TimeSpan total = TimeSpan.FromSeconds(sound.Length / 2.0 / Rate);
        engine.SpeechRecognized += (_, e) => Keep(e.Result, 0);
        // Words it wasn't sure of: kept when the best guess is still fair, as the captions get checked anyway.
        engine.SpeechRecognitionRejected += (_, e) => Keep(e.Result, 0.25f);
        engine.RecognizeCompleted += (_, e) =>
        {
            failure = e.Error;
            done.Set();
        };
        engine.RecognizeAsync(RecognizeMode.Multiple);
        while (!done.Wait(200))
        {
            if (cancel.IsCancellationRequested)
            {
                engine.RecognizeAsyncCancel();
                done.Wait(2000);
                cancel.ThrowIfCancellationRequested();
            }
            try
            {
                progress?.Report(Math.Clamp(engine.AudioPosition.TotalSeconds / Math.Max(0.1, total.TotalSeconds), 0, 0.99));
            }
            catch (InvalidOperationException)
            {
                // Finished meanwhile.
            }
        }
        if (failure is not null)
            throw new InvalidOperationException($"Speech recognition failed: {failure.Message}", failure);
        progress?.Report(1);
        return Split(phrases.OrderBy(p => p.Start));

        void Keep(RecognitionResult? result, float minimum)
        {
            if (result?.Audio is null || result.Words.Count == 0 || result.Confidence < minimum)
                return;
            var words = result.Words.Select(w => w.Text).Where(w => !string.IsNullOrWhiteSpace(w)).ToArray();
            if (words.Length > 0)
                lock (phrases)
                    phrases.Add((result.Audio.AudioPosition, result.Audio.Duration, words));
        }
    }

    /// <summary>Breaks long phrases into captions of a few words, sharing out the phrase's time by length.</summary>
    static List<Caption> Split(IEnumerable<(TimeSpan Start, TimeSpan Length, string[] Words)> phrases)
    {
        var captions = new List<Caption>();
        foreach (var (start, length, words) in phrases)
        {
            int pieces = Math.Max((int)Math.Ceiling(words.Length / (double)MaxWords), (int)Math.Ceiling(length / MaxLength));
            pieces = Math.Clamp(pieces, 1, words.Length);
            double letters = words.Sum(w => w.Length + 1);
            double at = 0;
            for (int i = 0; i < pieces; i++)
            {
                var part = words.Skip(words.Length * i / pieces).Take(words.Length * (i + 1) / pieces - words.Length * i / pieces).ToArray();
                double share = part.Sum(w => w.Length + 1) / letters;
                var from = start + length * at;
                at += share;
                var to = start + length * at;
                captions.Add(new Caption(from, to, Tidy(part, first: i == 0)));
            }
        }
        // A caption stays up a moment after the words, unless the next one is already due.
        for (int i = 0; i < captions.Count; i++)
        {
            var end = captions[i].End + TimeSpan.FromMilliseconds(400);
            if (i + 1 < captions.Count && end > captions[i + 1].Start)
                end = captions[i + 1].Start;
            if (end - captions[i].Start < TextOverlay.MinimumLength)
                end = captions[i].Start + TextOverlay.MinimumLength;
            captions[i] = captions[i] with { End = end };
        }
        return captions;
    }

    static string Tidy(string[] words, bool first)
    {
        var text = string.Join(" ", words).Replace(" ,", ",").Replace(" .", ".").Replace(" ?", "?").Replace(" !", "!");
        return first && text.Length > 0 ? char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..] : text;
    }

    /// <summary>The video's sound as 16 kHz 16-bit mono PCM.</summary>
    static byte[] DecodeSound(string video, CancellationToken cancel)
    {
        using var reader = new VideoReader(video, audio: true, picture: false);
        if (reader.AudioRate == 0)
            throw new InvalidOperationException("This video has no sound to make captions from.");
        int channels = reader.AudioChannels;
        double step = reader.AudioRate / (double)Rate;
        var output = new MemoryStream();
        var writer = new BinaryWriter(output);
        double next = 0;     // position in the source (in frames) of the next output sample
        long read = 0;       // source frames seen so far
        float previous = 0;
        double sum = 0;      // for a simple low-pass: the average of the source frames since the last output
        int count = 0;
        while (reader.Read(out var sample))
        {
            cancel.ThrowIfCancellationRequested();
            if (sample.IsVideo)
                continue;
            unsafe
            {
                short* pcm = (short*)sample.Data;
                int frames = sample.Length / 2 / channels;
                for (int f = 0; f < frames; f++, read++)
                {
                    float mono = 0;
                    for (int c = 0; c < channels; c++)
                        mono += pcm[f * channels + c];
                    mono /= channels;
                    sum += mono;
                    count++;
                    while (next <= read)
                    {
                        float value = count > 0 ? (float)(sum / count) : previous;
                        writer.Write((short)Math.Clamp(value, short.MinValue, short.MaxValue));
                        previous = value;
                        sum = 0;
                        count = 0;
                        next += step;
                    }
                }
            }
        }
        writer.Flush();
        return output.ToArray();
    }

    // ---- subtitles file ----

    /// <summary>
    /// Writes the captions as an .srt subtitles file for an exported video: times moved to where they land in
    /// the export (after the trim and cuts), and split where a cut falls inside one.
    /// </summary>
    public static void WriteSrt(string path, IEnumerable<TextOverlay> captions, IReadOnlyList<VideoPart> parts)
    {
        var entries = new List<(TimeSpan Start, TimeSpan End, string Text)>();
        var output = TimeSpan.Zero;
        foreach (var part in parts)
        {
            var (start, end) = part;
            double speed = Math.Max(1, part.Speed);
            foreach (var caption in captions)
            {
                var from = caption.Start > start ? caption.Start : start;
                var to = caption.End < end ? caption.End : end;
                // Over a sped-up part it's on screen for less time; too short to read, it's left out.
                if ((to - from) / speed >= TimeSpan.FromMilliseconds(100))
                    entries.Add((output + (from - start) / speed, output + (to - start) / speed, caption.Text));
            }
            output += part.OutputLength;
        }
        var srt = new StringBuilder();
        int number = 1;
        foreach (var entry in entries.OrderBy(e => e.Start))
            srt.Append(number++).Append("\r\n")
               .Append(SrtTime(entry.Start)).Append(" --> ").Append(SrtTime(entry.End)).Append("\r\n")
               .Append(entry.Text.Trim().ReplaceLineEndings("\r\n")).Append("\r\n\r\n");
        File.WriteAllText(path, srt.ToString(), new UTF8Encoding(false));
    }

    static string SrtTime(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
}
