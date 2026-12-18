using System;
using ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Render;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Kernel;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class StoryboardUpdateWorkerTests
{
    private static StoryboardUpdater Scene() => StoryboardUpdater.CreateForPlayback(
    [
        new StoryboardObject { ImageFilePath = "early", FrameStartTime = 0, FrameEndTime = 9 },
        new StoryboardObject { ImageFilePath = "late", FrameStartTime = 10, FrameEndTime = 20 }
    ]);

    [Theory]
    [InlineData(100, 0.5, false)]
    [InlineData(4096, 0, false)]
    [InlineData(4096, 2, true)]
    [InlineData(10000, 2.1, false)]
    public void OnlyOverlapsShortFramesInLargeScenes(int count, double ms, bool expected)
    {
        Assert.Equal(expected, StoryboardUpdateWorker.ShouldStart(count, TimeSpan.FromMilliseconds(ms)));
    }

    [Fact]
    public void UsesSeparateReusableSnapshotsAndHandlesRewind()
    {
        using var worker = new StoryboardUpdateWorker(Scene());
        var displayed = new StoryboardFrame();
        var first = displayed;
        worker.Start(3, false);
        Assert.Equal(0, worker.Finish(ref displayed));
        Assert.NotSame(first, displayed);
        var second = displayed;
        worker.Start(15, true);
        Assert.Equal("early", displayed.Sprites[0].ImageFilePath);
        Assert.True(worker.Finish(ref displayed) >= 0);
        Assert.Same(first, displayed);
        Assert.Equal("late", displayed.Sprites[0].ImageFilePath);
        worker.Start(2, false);
        worker.Finish(ref displayed);
        Assert.Same(second, displayed);
        Assert.Equal("early", displayed.Sprites[0].ImageFilePath);
    }

    [Fact]
    public void DropsOldFramesOnPauseSeekOrStall()
    {
        using var worker = new StoryboardUpdateWorker(Scene());
        var frame = new StoryboardFrame();
        worker.Start(5, false);
        worker.Finish(ref frame);
        Assert.True(worker.CanDisplay(5, true));
        Assert.True(worker.CanDisplay(7, true));
        Assert.False(worker.CanDisplay(5, false));
        Assert.False(worker.CanDisplay(4.99f, true));
        Assert.False(worker.CanDisplay(7.01f, true));
    }

    [Fact]
    public void CanDetachWithOutstandingWorkAndReuseUpdater()
    {
        var scene = Scene();
        var worker = new StoryboardUpdateWorker(scene);
        worker.Start(12, false);
        Assert.Throws<InvalidOperationException>(() => worker.Start(13, false));
        worker.Dispose();
        worker.Dispose();
        Assert.Throws<ObjectDisposedException>(() => worker.Start(13, false));
        var frame = new StoryboardFrame();
        scene.Update(3, frame);
        Assert.Equal("early", frame.Sprites[0].ImageFilePath);
    }

    [Fact]
    public void ForwardsUpdateFailuresToCompositor()
    {
        var obj = new StoryboardObject
        {
            ImageFilePath = "broken", FrameStartTime = 0, FrameEndTime = 20,
            BaseTransformResetAction = _ => throw new FormatException()
        };
        using var worker = new StoryboardUpdateWorker(new StoryboardUpdater([obj]));
        var frame = new StoryboardFrame();
        worker.Start(12, false);
        Assert.Throws<FormatException>(() => worker.Finish(ref frame));
    }
}
