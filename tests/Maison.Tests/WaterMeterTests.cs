using System.IO;
using Maison.Services.Chat;

namespace Maison.Tests;

public sealed class WaterMeterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maison-tests", Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "water.json");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private WaterMeter Meter(int replies)
    {
        var m = new WaterMeter(File_);
        for (var i = 0; i < replies; i++) m.AddReply();
        return m;
    }

    [Fact]
    public void AddReply_crosses_a_glass_every_125_replies()
    {
        var m = new WaterMeter(File_);
        for (var i = 1; i <= 249; i++)
        {
            var crossed = m.AddReply();
            Assert.Equal(i == 125, crossed);
        }
        Assert.True(m.AddReply());
    }

    [Fact]
    public void TotalText_formats_mL_then_litres()
    {
        Assert.Equal("💧 6 mL of data-centre water not used", Meter(3).TotalText());
        Assert.Equal("💧 1.4 L of data-centre water not used", Meter(700).TotalText());
    }

    [Fact]
    public void Persists_across_instances()
    {
        Meter(10);
        Assert.Equal(10, new WaterMeter(File_).Replies);
    }

    [Fact]
    public void Missing_or_corrupt_file_starts_at_zero()
    {
        Assert.Equal(0, new WaterMeter(File_).Replies);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, "{not json");
        Assert.Equal(0, new WaterMeter(File_).Replies);
    }
}
