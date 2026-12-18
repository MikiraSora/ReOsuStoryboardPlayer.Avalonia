using Avalonia.Rendering.Composition;
using Avalonia.Skia;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Render;

/// <summary>Optional platform control of presentation timing, called on the compositor thread.</summary>
public interface IPlaybackFramePacing
{
    /// <summary>Use display synchronization for null, no cap for zero, or an explicit FPS limit.</summary>
    void Apply(Compositor compositor, ISkiaSharpApiLease lease, int? frameRateLimit);
    void Restore();
}
