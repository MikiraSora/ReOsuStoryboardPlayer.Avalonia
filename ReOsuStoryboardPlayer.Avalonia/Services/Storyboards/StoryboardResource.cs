using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using ReOsuStoryboardPlayer.Core.Base;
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

    // A common background is a tiny white texture stretched to fill the viewport.
    // Inspect only small tiles while the packed pixels are still on the CPU.
    internal const int MaxWhiteTileSide = 16;

    private static bool IsWhiteTile(SKPixmap pixels, SKRect rect)
    {
        for (var y = (int)rect.Top; y < rect.Bottom; y++)
        for (var x = (int)rect.Left; x < rect.Right; x++)
            if (pixels.GetPixelColor(x, y) != SKColors.White)
                return false;
        return true;
    }

    // Keep animation frames together, then fill the page with small sprites (e.g. glyphs).
    // One page, at most 16 MiB. Retain originals for mipmaps, cubic filtering and DrawImage.
    internal void PackFrames(HashSet<SpriteResource> frames, Action<SpriteResource> dispose,
        IReadOnlyList<StoryboardObject> objects = null)
    {
        const int side = 2048;
        const int maxSpriteSize = 256;
        var candidates = cacheDrawSpriteInstanceMap.Values
            .Where(s => s?.Image != null && s.Image.Width <= maxSpriteSize && s.Image.Height <= maxSpriteSize)
            .Distinct()
            .OrderByDescending(frames.Contains)
            .ThenByDescending(s => s.Image.Height);
        var x = 0;
        var y = 0;
        var height = 0;
        var packed = new List<SpriteResource>();
        foreach (var sprite in candidates)
        {
            var w = sprite.Image.Width;
            var h = sprite.Image.Height;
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
        var width = y == 0 ? x : side;
        if (objects != null)
            SpriteAtlas.PackFrequentTextures(this, objects, packed, side, ref width, ref height);
        using var surface = packed.Count < 2 ? null : SKSurface.Create(new SKImageInfo(width, height));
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
        using var pixels = surface.PeekPixels();
        foreach (var sprite in packed)
        {
            var rect = sprite.AtlasSource;
            sprite.WhiteAtlasTile = pixels != null && rect.Width <= MaxWhiteTileSide &&
                rect.Height <= MaxWhiteTileSide && IsWhiteTile(pixels, rect);
            if (pixels != null && !OperatingSystem.IsBrowser())
                sprite.TrimmedSource = SpriteCoverage.Trim(pixels, rect);
        }
        Atlas = new SpriteResource("Sprite atlas", surface.Snapshot(), dispose);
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
