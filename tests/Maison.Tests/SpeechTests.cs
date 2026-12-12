using System.IO;
using System.Net;
using System.Net.Http;
using Maison.Services.Chat;

namespace Maison.Tests;

public sealed class SpeechTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maison-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>A minimal canonical PCM WAV (RIFF header + fmt + data), filled with silence.</summary>
    private static byte[] Wav(int rate, int channels, int bits, double seconds)
    {
        var dataLen = (int)(rate * channels * (bits / 8) * seconds);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + dataLen);
        w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * channels * bits / 8);
        w.Write((short)(channels * bits / 8));
        w.Write((short)bits);
        w.Write("data"u8.ToArray());
        w.Write(dataLen);
        w.Write(new byte[dataLen]);
        return ms.ToArray();
    }

    [Fact]
    public void IsWav16kMono_true_for_one_second_16k_mono_16bit()
    {
        Assert.True(Speech.IsWav16kMono(Wav(16000, 1, 16, 1)));
    }

    [Fact]
    public void IsWav16kMono_false_for_44k_stereo()
    {
        Assert.False(Speech.IsWav16kMono(Wav(44100, 2, 16, 1)));
    }

    [Fact]
    public void IsWav16kMono_false_for_16k_stereo_and_8bit()
    {
        Assert.False(Speech.IsWav16kMono(Wav(16000, 2, 16, 1)));
        Assert.False(Speech.IsWav16kMono(Wav(16000, 1, 8, 1)));
    }

    [Fact]
    public void IsWav16kMono_false_for_random_bytes_empty_and_truncated()
    {
        var junk = new byte[4096];
        new Random(7).NextBytes(junk);
        Assert.False(Speech.IsWav16kMono(junk));
        Assert.False(Speech.IsWav16kMono([]));
        Assert.False(Speech.IsWav16kMono(Wav(16000, 1, 16, 1)[..20]));
    }

    [Fact]
    public void IsWav16kMono_finds_fmt_after_an_extra_chunk()
    {
        // Some encoders put a LIST chunk before fmt.
        var plain = Wav(16000, 1, 16, 0.1);
        var list = new byte[] { (byte)'L', (byte)'I', (byte)'S', (byte)'T', 4, 0, 0, 0, 1, 2, 3, 4 };
        var data = plain[..12].Concat(list).Concat(plain[12..]).ToArray();
        Assert.True(Speech.IsWav16kMono(data));
    }

    [Fact]
    public void ModelPath_is_in_the_local_app_data_whisper_folder()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Maison", "whisper", "ggml-base.bin");
        Assert.Equal(expected, Speech.ModelPath);
    }

    // ------------------------------------------------------------------ download (fake server, no network)

    private sealed class FakeServer(long length, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new StreamContent(new ZeroStream(length));
            content.Headers.ContentLength = length;
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }

    private sealed class ZeroStream(long length) : Stream
    {
        private long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _pos);
            Array.Clear(buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Progress(Action<double> on) : IProgress<double>
    {
        public void Report(double value) => on(value);
    }

    [Fact]
    public async Task Download_rejects_a_file_under_100_MB_and_leaves_nothing_behind()
    {
        var path = Path.Combine(_dir, "ggml-base.bin");
        using var http = new HttpClient(new FakeServer(5_000_000));
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            Speech.DownloadAsync(http, "http://test/ggml-base.bin", path, new Progress(_ => { }), CancellationToken.None));
        Assert.Contains("incomplete", ex.Message);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Download_moves_a_complete_file_into_place_and_reports_progress_up_to_1()
    {
        var path = Path.Combine(_dir, "ggml-base.bin");
        var seen = new List<double>();
        using var http = new HttpClient(new FakeServer(101_000_000));
        await Speech.DownloadAsync(http, "http://test/ggml-base.bin", path, new Progress(seen.Add), CancellationToken.None);
        Assert.True(File.Exists(path));
        Assert.Equal(101_000_000, new FileInfo(path).Length);
        Assert.False(File.Exists(path + ".part"));
        Assert.NotEmpty(seen);
        Assert.Equal(1.0, seen[^1]);
        Assert.All(seen, p => Assert.InRange(p, 0, 1));
    }

    [Fact]
    public async Task Download_http_error_throws_and_leaves_nothing_behind()
    {
        var path = Path.Combine(_dir, "ggml-base.bin");
        using var http = new HttpClient(new FakeServer(10, HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Speech.DownloadAsync(http, "http://test/ggml-base.bin", path, new Progress(_ => { }), CancellationToken.None));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Download_cancelled_removes_the_part_file()
    {
        var path = Path.Combine(_dir, "ggml-base.bin");
        using var cts = new CancellationTokenSource();
        using var http = new HttpClient(new FakeServer(101_000_000));
        var progress = new Progress(_ => cts.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Speech.DownloadAsync(http, "http://test/ggml-base.bin", path, progress, cts.Token));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Transcribe_rejects_audio_that_is_not_16k_mono_wav()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Speech.TranscribeAsync(Wav(44100, 2, 16, 1), CancellationToken.None));
    }

    // ------------------------------------------------------------------ needs the downloaded model

    [Fact]
    [Trait("Category", "Slow")]
    public async Task Transcribe_silence_returns_empty_or_whitespace()
    {
        // MAISON_WHISPER_MODEL lets a run use a model kept outside the real app folder.
        var model = Environment.GetEnvironmentVariable("MAISON_WHISPER_MODEL") is { Length: > 0 } p ? p : Speech.ModelPath;
        if (!File.Exists(model)) return;   // model not downloaded on this PC: skip
        var text = await Speech.TranscribeAsync(Wav(16000, 1, 16, 2), model, CancellationToken.None);
        Assert.True(string.IsNullOrWhiteSpace(text), "got: " + text);
    }
}
