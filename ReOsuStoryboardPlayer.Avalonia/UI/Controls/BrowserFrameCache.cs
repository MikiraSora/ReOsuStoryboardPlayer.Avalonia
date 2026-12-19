namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

// Uncapped compositor ticks can outpace the Web Audio clock. Only skip
// evaluation of a fixed timeline. The canvas still redraws on every tick.
internal struct BrowserFrameCache
{
    private float? lastPosition;

    public bool CanReuse(float position, bool playing)
    {
        if (!playing)
        {
            lastPosition = null;
            return false;
        }
        if (lastPosition == position)
            return true;
        lastPosition = position;
        return false;
    }
}
