using System;
using System.Diagnostics;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

internal sealed class PlaybackStatistics
{
    private TimeSpan? start;
    private int frames;
    private long totalUpdateTicks;
    private long totalDrawTicks;

    internal readonly record struct Averages(double Fps, double FrameMs, double UpdateMs, double DrawMs);

    public Averages? RecordFrame(TimeSpan now, long updateTicks, long drawTicks)
    {
        // The first frame establishes the start of the first complete interval.
        if (start == null)
        {
            start = now;
            return null;
        }

        frames++;
        totalUpdateTicks += updateTicks;
        totalDrawTicks += drawTicks;
        var elapsed = now - start.Value;
        if (elapsed < TimeSpan.FromMilliseconds(500))
            return null;

        // Convert raw Stopwatch ticks only when publishing the sample.
        var scale = 1000d / Stopwatch.Frequency / frames;
        var averages = new Averages(frames / elapsed.TotalSeconds, elapsed.TotalMilliseconds / frames,
            totalUpdateTicks * scale, totalDrawTicks * scale);
        start = now;
        frames = 0;
        totalUpdateTicks = totalDrawTicks = 0;
        return averages;
    }
}
