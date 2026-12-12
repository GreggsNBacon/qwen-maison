using Maison.Models;
using Maison.Services.AirLlm;

namespace Maison.Tests;

public sealed class BigModelAdviceTests
{
    private static GpuInfo Gpu(double totalGb) => new("Test GPU", 0, totalGb, 0, null, null, null, null, null);

    [Theory]
    [InlineData(4.0, true)]
    [InlineData(6.0, true)]
    [InlineData(7.996, false)]   // an "8 GB" card as nvidia-smi reports it
    [InlineData(12.0, false)]
    [InlineData(0.0, false)]     // unreadable
    public void Recommends_big_models_only_under_8_GB(double totalGb, bool expected) =>
        Assert.Equal(expected, AirLlm.Recommended(Gpu(totalGb)));

    [Fact]
    public void No_NVIDIA_GPU_is_not_recommended() => Assert.False(AirLlm.Recommended(null));
}
