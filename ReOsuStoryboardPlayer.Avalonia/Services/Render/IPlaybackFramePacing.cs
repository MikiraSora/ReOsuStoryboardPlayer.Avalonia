using Avalonia.Rendering.Composition;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Render;

/// <summary>Optional platform control of presentation timing, called on the compositor thread.</summary>
public interface IPlaybackFramePacing
{
    void Apply(Compositor compositor, int frameRateLimit);
    void Restore();
}
