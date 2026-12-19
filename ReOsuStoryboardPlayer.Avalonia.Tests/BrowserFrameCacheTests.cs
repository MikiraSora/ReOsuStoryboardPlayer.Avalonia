using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Commands;
using ReOsuStoryboardPlayer.Core.Commands.Group.Trigger;
using ReOsuStoryboardPlayer.Core.Commands.Group.Trigger.TriggerCondition;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class BrowserFrameCacheTests
{
    [Fact]
    public void ReusesOnlyConsecutivePlayingTicksWithAnIdenticalTime()
    {
        var cache = new BrowserFrameCache();
        Assert.False(cache.CanReuse(0, true));
        Assert.True(cache.CanReuse(0, true));
        Assert.False(cache.CanReuse(0.001f, true));
        Assert.False(cache.CanReuse(0, true));
        Assert.False(cache.CanReuse(0, false));
        Assert.False(cache.CanReuse(0, true));
        Assert.True(cache.CanReuse(0, true));
        cache = default;
        Assert.False(cache.CanReuse(0, true));
    }

    [Fact]
    public void TriggerTimelinesAreNeverEligibleForFrameReuse()
    {
        var sprite = new StoryboardObject { FrameStartTime = 0, FrameEndTime = 1000 };
        Assert.True(StoryboardInstance.HasFixedTimeline([sprite]));
        var trigger = new TriggerCommand
        {
            StartTime = 0, EndTime = 1000, Condition = new GameStateTriggerCondition()
        };
        trigger.AddSubCommand(new FadeCommand { StartTime = 0, EndTime = 100, EndValue = 1 });
        trigger.UpdateSubCommand();
        sprite.AddCommand(trigger);
        try
        {
            Assert.False(StoryboardInstance.HasFixedTimeline([new StoryboardObject(), sprite]));
        }
        finally
        {
            TriggerListener.DefaultListener.Remove(sprite);
        }
    }
}
