using System;
using System.Diagnostics;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class PlaybackStatisticsTests
{
    [Fact]
    public void UsesElapsedFrameIntervalsAndAveragesCpuTimingsSeparately()
    {
        var stats = new PlaybackStatistics();
        Assert.Null(stats.RecordFrame(TimeSpan.Zero, 99, 99));
        Assert.Null(stats.RecordFrame(TimeSpan.FromMilliseconds(200), 10, 20));
        var result = stats.RecordFrame(TimeSpan.FromMilliseconds(500), 30, 60);

        Assert.NotNull(result);
        Assert.Equal(4, result.Value.Fps);
        Assert.Equal(250, result.Value.FrameMs);
        Assert.Equal(20_000d / Stopwatch.Frequency, result.Value.UpdateMs, 12);
        Assert.Equal(40_000d / Stopwatch.Frequency, result.Value.DrawMs, 12);
        var next = stats.RecordFrame(TimeSpan.FromMilliseconds(1500), 0, 0);
        Assert.Equal(new PlaybackStatistics.Averages(1, 1000, 0, 0), next);
    }

    [Fact]
    public void SupportsSubMillisecondFrameTimes()
    {
        var stats = new PlaybackStatistics();
        for (var i = 0; i < 2000; i++)
            Assert.Null(stats.RecordFrame(TimeSpan.FromTicks(i * 2500), 0, 0));

        var result = stats.RecordFrame(TimeSpan.FromMilliseconds(500), 0, 0);
        Assert.Equal(new PlaybackStatistics.Averages(4000, 0.25, 0, 0), result);
    }
}
