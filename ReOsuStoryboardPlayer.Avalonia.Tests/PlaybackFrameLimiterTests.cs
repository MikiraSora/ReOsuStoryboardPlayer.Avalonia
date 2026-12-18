using System;
using System.Text.Json;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class PlaybackFrameLimiterTests
{
    [Fact]
    public void ExistingSettingsKeepPlatformTiming()
    {
        var settings = JsonSerializer.Deserialize("{}", StoryboardPlayerSetting.JsonTypeInfo);
        Assert.True(settings.SyncToDisplay);
        Assert.Equal(0, settings.PlaybackFrameRateLimit);
        Assert.Null(settings.EffectivePlaybackFrameRateLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    [InlineData(1000)]
    public void SynchronizingTemporarilyOverridesManualPlayback(int limit)
    {
        var settings = new StoryboardPlayerSetting { PlaybackFrameRateLimit = limit };
        Assert.Null(settings.EffectivePlaybackFrameRateLimit);
        settings.SyncToDisplay = false;
        Assert.Equal(limit, settings.EffectivePlaybackFrameRateLimit);
        settings.SyncToDisplay = true;
        Assert.Null(settings.EffectivePlaybackFrameRateLimit);
        Assert.Equal(limit, settings.PlaybackFrameRateLimit);
    }

    [Fact]
    public void ZeroAllowsEveryCompositorTick()
    {
        var limiter = new PlaybackFrameLimiter(0);
        Assert.True(limiter.TryBeginFrame(TimeSpan.Zero));
        Assert.True(limiter.IsDue(TimeSpan.FromTicks(1)));
        Assert.True(limiter.TryBeginFrame(TimeSpan.FromTicks(1)));
    }

    [Theory]
    [InlineData(1, 60)]
    [InlineData(24, 60)]
    [InlineData(30, 60)]
    [InlineData(60, 144)]
    [InlineData(120, 60)]
    public void KeepsTargetCadenceAcrossCompositorTicks(int limit, int refreshRate)
    {
        var limiter = new PlaybackFrameLimiter(limit);
        var count = 0;
        for (var i = 0; i < refreshRate; i++)
        {
            var now = TimeSpan.FromTicks(i * TimeSpan.TicksPerSecond / refreshRate);
            var due = limiter.IsDue(now);
            Assert.Equal(due, limiter.TryBeginFrame(now));
            if (due)
                count++;

            // Repainting the controls must not advance the storyboard again.
            Assert.False(limiter.TryBeginFrame(now));
        }
        Assert.Equal(Math.Min(limit, refreshRate), count);
    }

    [Fact]
    public void SkipsMissedFramesAfterAStall()
    {
        var limiter = new PlaybackFrameLimiter(10);
        Assert.True(limiter.TryBeginFrame(TimeSpan.FromMilliseconds(25)));
        Assert.True(limiter.TryBeginFrame(TimeSpan.FromMilliseconds(560)));
        Assert.False(limiter.TryBeginFrame(TimeSpan.FromMilliseconds(561)));
        Assert.True(limiter.TryBeginFrame(TimeSpan.FromMilliseconds(625)));
    }
}
