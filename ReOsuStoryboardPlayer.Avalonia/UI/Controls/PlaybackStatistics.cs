using System;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

internal sealed class PlaybackStatistics
{
    private TimeSpan? start;
    private int frames;
    private TimeSpan updateTime;
    private TimeSpan drawTime;

    internal readonly record struct Averages(double Fps, double FrameMs, double UpdateMs, double DrawMs);

    public Averages? RecordFrame(TimeSpan now, TimeSpan update, TimeSpan draw)
    {
        // The first frame establishes the start of the first complete interval.
        if (start == null)
        {
            start = now;
            return null;
        }

        frames++;
        updateTime += update;
        drawTime += draw;
        var elapsed = now - start.Value;
        if (elapsed < TimeSpan.FromMilliseconds(500))
            return null;

        var averages = new Averages(frames / elapsed.TotalSeconds, elapsed.TotalMilliseconds / frames,
            updateTime.TotalMilliseconds / frames, drawTime.TotalMilliseconds / frames);
        start = now;
        frames = 0;
        updateTime = drawTime = TimeSpan.Zero;
        return averages;
    }
}
