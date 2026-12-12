using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Maison.Services.Chat;

/// <summary>
/// Local speech-to-text for the chat's microphone button: Whisper (via Whisper.net, CPU) on this PC. The speech model is
/// not in the exe; it downloads once, on first use, to <c>%LOCALAPPDATA%\Maison\whisper</c>. Nothing is sent to a cloud service.
/// </summary>
public static partial class Speech
{
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin";

    /// <summary>The real multilingual base model is about 148 MB; anything under this is a failed or truncated download.</summary>
    internal const long MinModelBytes = 100_000_000;

    // Must match the pinned Whisper.net.Runtime version in Maison.csproj: a new version unpacks into a new folder.
    private const string RuntimeVersion = "1.9.1";

    private static readonly object NativeLock = new();
    private static bool _nativeReady;

    private static readonly SemaphoreSlim DownloadLock = new(1, 1);
    private static readonly SemaphoreSlim TranscribeLock = new(1, 1);

    public static string ModelPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Maison", "whisper", "ggml-base.bin");

    public static bool ModelReady => IsModelFile(ModelPath);

    private static bool IsModelFile(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length >= MinModelBytes; }
        catch { return false; }
    }

    /// <summary>Downloads the model if it isn't there yet. <paramref name="progress"/> gets 0..1.</summary>
    public static async Task EnsureModelAsync(IProgress<double> progress, CancellationToken ct)
    {
        if (ModelReady) return;
        await DownloadLock.WaitAsync(ct);   // a phone and the PC asking at once: the second one waits, then finds it ready
        try
        {
            if (ModelReady) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromHours(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("maison");
            await DownloadAsync(http, ModelUrl, ModelPath, progress, ct);
        }
        finally { DownloadLock.Release(); }
    }

    /// <summary>Downloads <paramref name="url"/> to <c>path.part</c>, checks it is a plausible model, then moves it to <paramref name="path"/>.</summary>
    internal static async Task DownloadAsync(HttpClient http, string url, string path, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        try
        {
            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength;
                long done = 0;
                double lastReported = -1;
                progress.Report(0);
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buf = new byte[1 << 16];
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (total is > 0)
                    {
                        var p = Math.Min(0.99, (double)done / total.Value);
                        if (p - lastReported >= 0.01) { lastReported = p; progress.Report(p); }
                    }
                    ct.ThrowIfCancellationRequested();
                }
                if (total is > 0 && done != total) throw new InvalidDataException($"The speech model download was incomplete ({done:N0} of {total:N0} bytes). Try again.");
            }
            if (new FileInfo(part).Length < MinModelBytes)
                throw new InvalidDataException("The speech model download was incomplete (the file is too small). Try again.");
            File.Move(part, path, overwrite: true);
            progress.Report(1);
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
        }
    }

    /// <summary>Turns 16 kHz mono 16-bit WAV audio into text (language detected automatically). Returns "" when nothing was said.</summary>
    public static Task<string> TranscribeAsync(byte[] wav16kMono, CancellationToken ct) => TranscribeAsync(wav16kMono, ModelPath, ct);

    internal static async Task<string> TranscribeAsync(byte[] wav16kMono, string modelPath, CancellationToken ct)
    {
        if (!IsWav16kMono(wav16kMono)) throw new ArgumentException("The recording is not 16 kHz mono 16-bit WAV audio.", nameof(wav16kMono));
        if (!IsModelFile(modelPath)) throw new FileNotFoundException("The speech model hasn't been downloaded yet.", modelPath);
        await TranscribeLock.WaitAsync(ct);   // one recording at a time: the model uses a few hundred MB while it runs
        try
        {
            PrepareNative();
            // Loaded per recording (well under a second) so the memory is given back afterwards.
            using var factory = WhisperFactory.FromPath(modelPath);
            await using var processor = factory.CreateBuilder().WithLanguage("auto").Build();
            using var stream = new MemoryStream(wav16kMono, writable: false);
            var text = new StringBuilder();
            await foreach (var seg in processor.ProcessAsync(stream, ct))
            {
                var t = seg.Text.Trim();
                // Whisper marks non-speech as [BLANK_AUDIO], (silence), [Music] and the like: not something to type for the user.
                if (t.Length == 0 || NonSpeech().IsMatch(t)) continue;
                if (text.Length > 0) text.Append(' ');
                text.Append(t);
            }
            return text.ToString().Trim();
        }
        finally { TranscribeLock.Release(); }
    }

    /// <summary>
    /// Unpacks the embedded whisper.cpp DLLs (win-x64, CPU) to <c>%LOCALAPPDATA%\Maison\whisper\native-&lt;version&gt;\runtimes\win-x64</c>
    /// and tells Whisper.net to look there. Whisper.net only searches a <c>runtimes</c> folder, which a single-file exe doesn't have.
    /// </summary>
    internal static void PrepareNative()
    {
        lock (NativeLock)
        {
            if (_nativeReady) return;
            var baseDir = Path.Combine(Path.GetDirectoryName(ModelPath)!, "native-" + RuntimeVersion);
            var dllDir = Path.Combine(baseDir, "runtimes", "win-x64");
            Directory.CreateDirectory(dllDir);
            var asm = typeof(Speech).Assembly;
            foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith("whisper/", StringComparison.Ordinal) && n.EndsWith(".dll")))
            {
                var target = Path.Combine(dllDir, res["whisper/".Length..]);
                using var src = asm.GetManifestResourceStream(res)!;
                if (File.Exists(target) && new FileInfo(target).Length == src.Length) continue;
                var tmp = target + "." + Environment.ProcessId + ".tmp";
                try
                {
                    using (var dst = File.Create(tmp)) src.CopyTo(dst);
                    File.Move(tmp, target, overwrite: true);
                }
                catch when (File.Exists(target) && new FileInfo(target).Length == src.Length) { /* another maison has it loaded: same file */ }
                finally { try { File.Delete(tmp); } catch { } }
            }
            // Whisper.net takes the folder of this path as the one that contains "runtimes"; the file name itself isn't used.
            RuntimeOptions.LibraryPath = Path.Combine(baseDir, "whisper.dll");
            _nativeReady = true;
        }
    }

    [GeneratedRegex(@"^[\[(\*♪].*[\])\*♪]$")]
    private static partial Regex NonSpeech();

    /// <summary>True when <paramref name="data"/> is a PCM WAV file with 1 channel, 16 000 Hz and 16 bits per sample.</summary>
    internal static bool IsWav16kMono(byte[] data)
    {
        if (data is null || data.Length < 12) return false;
        if (!Tag(data, 0, "RIFF") || !Tag(data, 8, "WAVE")) return false;
        var pos = 12;
        while (pos + 8 <= data.Length)
        {
            var size = BitConverter.ToUInt32(data, pos + 4);
            if (Tag(data, pos, "fmt "))
            {
                if (size < 16 || pos + 8 + 16 > data.Length) return false;
                var fmt = pos + 8;
                var format = BitConverter.ToUInt16(data, fmt);
                var channels = BitConverter.ToUInt16(data, fmt + 2);
                var rate = BitConverter.ToUInt32(data, fmt + 4);
                var bits = BitConverter.ToUInt16(data, fmt + 14);
                return format == 1 && channels == 1 && rate == 16000 && bits == 16;
            }
            var next = (long)pos + 8 + size + (size & 1);   // chunks are word-aligned
            if (next > data.Length) return false;
            pos = (int)next;
        }
        return false;
    }

    private static bool Tag(byte[] d, int at, string tag)
    {
        for (var i = 0; i < 4; i++) if (d[at + i] != tag[i]) return false;
        return true;
    }
}
