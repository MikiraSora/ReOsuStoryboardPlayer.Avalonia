using System;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;

public class SpriteResource(string name, SKImage image, Action<SpriteResource> disposeAction) : IDisposable
{
    private bool isDisposed;
    public string Name { get; } = name;
    public SKImage Image
    {
        get;
        set
        {
            field = value;
            Source = Bounds(value);
            WhiteAtlasTile = false;
            TrimmedSource = default;
        }
    } = image;

    internal SKRect Source { get; private set; } = Bounds(image);
    private static SKRect Bounds(SKImage image) =>
        image == null ? default : SKRect.Create(image.Width, image.Height);

    internal bool WhiteAtlasTile { get; set; }
    internal SKRect AtlasSource { get; set; }
    internal SKRect CubicAtlasSource { get; set; }
    // Coordinates in the atlas for packed sprites, otherwise in the image.
    // Empty means to draw the original rectangle.
    internal SKRect TrimmedSource { get; set; }

    public void Dispose()
    {
        if (isDisposed)
            return;
        disposeAction?.Invoke(this);
        isDisposed = true;
    }
}
