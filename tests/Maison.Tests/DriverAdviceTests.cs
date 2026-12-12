using System.IO;
using Maison.Services;

namespace Maison.Tests;

public sealed class DriverAdviceTests
{
    [Fact]
    public void Old_driver_crash_in_the_Ollama_log_gives_advice() =>
        Assert.Contains("driver", HealthAdvice.DriverWarning(
            "llama_model_load: ok\nCUDA error: the provided PTX was compiled with an unsupported toolchain.\n"));

    [Fact]
    public void A_normal_log_gives_none() => Assert.Null(HealthAdvice.DriverWarning("llama server listening\n"));

    [Fact]
    public void Reads_the_end_of_a_log_Ollama_still_has_open()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            writer.Write(System.Text.Encoding.UTF8.GetBytes(new string('x', 400_000) + "END"));
            writer.Flush();
            var tail = HealthAdvice.ReadTail(path);
            Assert.EndsWith("END", tail);
            Assert.True(tail.Length <= 256 * 1024);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_missing_log_reads_as_empty() => Assert.Equal("", HealthAdvice.ReadTail(@"Z:\nope\server.log"));
}
