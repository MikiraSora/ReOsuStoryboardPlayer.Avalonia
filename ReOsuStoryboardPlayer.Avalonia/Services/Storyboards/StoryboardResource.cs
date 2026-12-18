using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;

public class StoryboardResource : IDisposable
{
    private IDictionary<string, SpriteResource> cacheDrawSpriteInstanceMap;

    internal SpriteResource Atlas { get; private set; }

    internal IEnumerable<SpriteResource> Textures
    {
        get
        {
            if (Atlas != null)
                yield return Atlas;
            foreach (var sprite in cacheDrawSpriteInstanceMap.Values)
                if (sprite.AtlasSource.IsEmpty)
                    yield return sprite;
        }
    }

    // Pack small frames on the loading thread. Bound extra memory to one 4 MiB page.
    // Original images stay available for mipmaps, cubic sampling and non-uniform transforms.
    internal void PackFrames(HashSet<SpriteResource> frames, Action<SpriteResource> dispose)
    {
        if (frames.Count < 2)
            return;

        const int side = 1024;
        var x = 0;
        var y = 0;
        var height = 0;
        var packed = new List<SpriteResource>();
        foreach (var sprite in frames.OrderByDescending(s => s.Image.Height))
        {
            var w = sprite.Image.Width;
            var h = sprite.Image.Height;
            if (w > side / 4 || h > side / 4)
                continue;
            if (x + w + 2 > side)
            {
                x = 0;
                y = height;
            }
            if (y + h + 2 > side)
                continue;
            sprite.AtlasSource = SKRect.Create(x + 1, y + 1, w, h);
            packed.Add(sprite);
            x += w + 2;
            height = Math.Max(height, y + h + 2);
        }
        if (packed.Count == 0)
            return;

        using var surface = SKSurface.Create(new SKImageInfo(side, height));
        if (surface == null)
        {
            foreach (var sprite in packed)
                sprite.AtlasSource = default;
            return;
        }
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        var canvas = surface.Canvas;
        foreach (var sprite in packed)
        {
            // Extrude the outer texels by one pixel so linear filtering never samples a neighbour.
            var rect = sprite.AtlasSource;
            using var shader = sprite.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            paint.Shader = shader;
            canvas.ResetMatrix();
            canvas.Translate(rect.Left, rect.Top);
            canvas.DrawRect(-1, -1, rect.Width + 2, rect.Height + 2, paint);
        }
        Atlas = new SpriteResource("Animation atlas", surface.Snapshot(), dispose);
    }

    public void Dispose()
    {
        Atlas?.Dispose();
        Atlas = null;
        foreach (var pair in cacheDrawSpriteInstanceMap)
            pair.Value?.Dispose();
        cacheDrawSpriteInstanceMap = new Dictionary<string, SpriteResource>();
    }

    public SpriteResource GetSprite(string key)
    {
        return cacheDrawSpriteInstanceMap.TryGetValue(key, out var group) ? group : null;
    }

    public void PinSpriteInstanceGroups(IDictionary<string, SpriteResource> map)
    {
        cacheDrawSpriteInstanceMap = map.ToFrozenDictionary();
    }
}
