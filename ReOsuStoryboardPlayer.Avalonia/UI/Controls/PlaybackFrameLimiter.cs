using System;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

internal sealed class PlaybackFrameLimiter(int fps)
{
    private readonly long interval = fps > 0 ? TimeSpan.TicksPerSecond / fps : 0;
    private long nextFrame;

    public bool IsDue(TimeSpan now) => now.Ticks >= nextFrame;

    public bool TryBeginFrame(TimeSpan now)
    {
        if (interval == 0)
            return true;
        if (!IsDue(now))
            return false;

        // Keep the cadence across uneven compositor ticks, skipping missed frames after a stall.
        if (nextFrame == 0)
            nextFrame = now.Ticks;
        nextFrame += ((now.Ticks - nextFrame) / interval + 1) * interval;
        return true;
    }
}
