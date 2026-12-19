using System;
using ReOsuStoryboardPlayer.Core.Kernel;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Render;

/// <summary>Optional per-visual update pipeline for uncapped playback on the compositor thread.</summary>
public interface IStoryboardUpdatePipeline
{
    /// <summary>Supply the snapshot to draw and return the update duration in Stopwatch ticks when measured.</summary>
    long Update(StoryboardUpdater updater, ref StoryboardFrame frame, float position, TimeSpan now,
        bool playing, bool measure);

    /// <summary>Finish pending work before changing playback state or releasing the storyboard.</summary>
    void Reset();
}
