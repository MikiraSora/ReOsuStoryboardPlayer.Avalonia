using System;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class PlaybackStatisticsTests
{
    [Fact]
    public void UsesElapsedFrameIntervalsAndAveragesCpuTimingsSeparately()
    {
        var stats = new PlaybackStatistics();
        Assert.Null(stats.RecordFrame(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero));
        Assert.Null(stats.RecordFrame(TimeSpan.FromMilliseconds(200),
            TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2)));
        var result = stats.RecordFrame(TimeSpan.FromMilliseconds(500),
            TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(6));

        Assert.Equal(new PlaybackStatistics.Averages(4, 250, 2, 4), result);
        var next = stats.RecordFrame(TimeSpan.FromMilliseconds(1500), TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal(new PlaybackStatistics.Averages(1, 1000, 0, 0), next);
    }

    [Fact]
    public void SupportsSubMillisecondFrameTimes()
    {
        var stats = new PlaybackStatistics();
        for (var i = 0; i < 2000; i++)
            Assert.Null(stats.RecordFrame(TimeSpan.FromTicks(i * 2500), TimeSpan.Zero, TimeSpan.Zero));

        var result = stats.RecordFrame(TimeSpan.FromMilliseconds(500), TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal(new PlaybackStatistics.Averages(4000, 0.25, 0, 0), result);
    }
}
