using System;
using System.Collections.Generic;
using ReOsuStoryboardPlayer.Avalonia.Desktop;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class VulkanProbeTests
{
    [Theory]
    [InlineData(1, 0, 4, 0)]
    [InlineData(1, 1, 4, 1)]
    [InlineData(1, 2, 4, 2)]
    [InlineData(1, 3, 4, 3)]
    [InlineData(1, 4, 4, 4)]
    [InlineData(1, 4, 2, 2)]
    [InlineData(1, 5, 4, 4)]
    [InlineData(2, 0, 4, 4)]
    public void RespectsLoaderAndApplicationLimits(int major, int minor, int ceiling, int expected)
    {
        var api = (uint)(major << 22 | minor << 12 | 323);
        Assert.Equal(expected, VulkanProbe.ChooseMinor(api, ceiling));
    }

    [Fact]
    public void UsesTheTestedVersionOnAnOlderLoader()
    {
        var attempts = 0;
        var result = VulkanProbe.SelectVersion(ceiling =>
        {
            attempts++;
            return VulkanProbe.Success(VulkanProbe.ChooseMinor(1u << 22 | 2u << 12, ceiling));
        });
        Assert.Equal(new Version(1, 2, 0), result);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void RetriesBelowTheRejectedVersionAndStopsAtFirstSuccess()
    {
        var attempts = new List<int>();
        var result = VulkanProbe.SelectVersion(ceiling =>
        {
            attempts.Add(ceiling);
            return ceiling == 4 ? VulkanProbe.SetupFailed(3) : VulkanProbe.Success(ceiling);
        });
        Assert.Equal(new[] { 4, 2 }, attempts);
        Assert.Equal(new Version(1, 2, 0), result);
    }

    [Fact]
    public void StopsAfterTheLowestSupportedVersion()
    {
        var attempts = new List<int>();
        Assert.Null(VulkanProbe.SelectVersion(ceiling =>
        {
            attempts.Add(ceiling);
            return VulkanProbe.SetupFailed(ceiling);
        }));
        Assert.Equal(new[] { 4, 3, 2, 1 }, attempts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(VulkanProbe.Failed)]
    [InlineData(unchecked((int)0xC0000005))]
    public void NeverRetriesCrashesOrAcceptsAnUnconfirmedVersion(int exitCode)
    {
        var attempts = 0;
        Assert.Null(VulkanProbe.SelectVersion(_ =>
        {
            attempts++;
            return exitCode;
        }));
        Assert.Equal(1, attempts);
    }
}
