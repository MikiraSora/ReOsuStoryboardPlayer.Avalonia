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

    private Lazy<SpriteResource> standardAtlas;
    internal SpriteResource Atlas => standardAtlas?.Value;
    internal SpriteResource CubicAtlas { get; private set; }
    internal SpriteResource UploadAtlas => CubicAtlas ?? Atlas;

    internal IEnumerable<SpriteResource> Textures
    {
        get
        {
            if (UploadAtlas is { } atlas)
                yield return atlas;
            // Keep the original upload policy even for sprites promoted to
            // the cubic atlas. It also determines how Skia generates mipmaps.
            foreach (var sprite in cacheDrawSpriteInstanceMap.Values)
                if (sprite.AtlasSource.IsEmpty)
                    yield return sprite;
        }
    }

    // Small white tiles are common for both backgrounds and particles.
    // Check them during packing, when the pixels are still on the CPU.
    internal const int MaxWhiteTileSide = 32;

    private static bool IsWhiteTile(SKPixmap pixels, SKRect rect)
    {
        for (var y = (int)rect.Top; y < rect.Bottom; y++)
        for (var x = (int)rect.Left; x < rect.Right; x++)
            if (pixels.GetPixelColor(x, y) != SKColors.White)
                return false;
        return true;
    }

    // Keep animation frames together, then fill the page with small sprites (e.g. glyphs).
    // Each layout fits one page of at most 16 MiB. Retain originals for mipmaps and DrawImage.
    internal void PackFrames(HashSet<SpriteResource> frames, Action<SpriteResource> dispose,
        IReadOnlyList<StoryboardObject> objects = null, bool cubic = false)
    {
        const int maxSpriteSize = 256;
        var candidates = cacheDrawSpriteInstanceMap.Values
            .Where(s => s?.Image != null && s.Image.Width <= maxSpriteSize && s.Image.Height <= maxSpriteSize)
            .Distinct()
            .OrderByDescending(frames.Contains)
            .ThenByDescending(s => s.Image.Height)
            .ToArray();

        if (cubic)
        {
            var wide = Layout(candidates, objects, 2);
            CubicAtlas = BuildAtlas(wide, 2, dispose);
            foreach (var sprite in wide.Sprites)
            {
                sprite.CubicAtlasSource = sprite.AtlasSource;
                sprite.AtlasSource = default;
            }
        }

        // Nearest-neighbour sampling is sensitive to the exact texel positions.
        // Defer the original layout's pixels until a switch to None or Low.
        // High and Medium can share the uploaded page.
        var standard = Layout(candidates, cubic ? null : objects, 1);
        if (standard.Sprites.Count != 0)
            standardAtlas = CubicAtlas == null
                ? new Lazy<SpriteResource>(BuildAtlas(standard, 1, dispose))
                : new Lazy<SpriteResource>(() => BuildAtlas(standard, 1, dispose));
    }

    private readonly record struct Page(List<SpriteResource> Sprites, int Width, int Height);

    private Page Layout(SpriteResource[] candidates, IReadOnlyList<StoryboardObject> objects, int padding)
    {
        const int side = 2048;
        var x = 0;
        var y = 0;
        var height = 0;
        var packed = new List<SpriteResource>();
        foreach (var sprite in candidates)
        {
            var w = sprite.Image.Width;
            var h = sprite.Image.Height;
            if (x + w + 2 * padding > side)
            {
                x = 0;
                y = height;
            }
            if (y + h + 2 * padding > side)
                continue;
            sprite.AtlasSource = SKRect.Create(x + padding, y + padding, w, h);
            packed.Add(sprite);
            x += w + 2 * padding;
            height = Math.Max(height, y + h + 2 * padding);
        }
        var width = y == 0 ? x : side;
        if (objects != null)
            SpriteAtlas.PackFrequentTextures(this, objects, packed, side, ref width, ref height, padding);
        if (packed.Count == 1)
        {
            packed[0].AtlasSource = default;
            packed.Clear();
        }
        return new Page(packed, width, height);
    }

    private static SpriteResource BuildAtlas(Page page, int padding, Action<SpriteResource> dispose)
    {
        var packed = page.Sprites;
        if (packed.Count == 0)
            return null;
        using var surface = SKSurface.Create(new SKImageInfo(page.Width, page.Height));
        if (surface == null)
        {
            foreach (var sprite in packed)
                sprite.AtlasSource = default;
            return null;
        }
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        var canvas = surface.Canvas;
        foreach (var sprite in packed)
        {
            // Replicate clamp-to-edge over the full filter footprint, including
            // the corners. Mitchell reads a 4x4 neighbourhood at every sample.
            var rect = sprite.AtlasSource;
            using var shader = sprite.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            paint.Shader = shader;
            canvas.ResetMatrix();
            canvas.Translate(rect.Left, rect.Top);
            canvas.DrawRect(-padding, -padding, rect.Width + 2 * padding, rect.Height + 2 * padding, paint);
        }
        using var pixels = surface.PeekPixels();
        foreach (var sprite in packed)
        {
            var rect = sprite.AtlasSource;
            sprite.WhiteAtlasTile = pixels != null && rect.Width <= MaxWhiteTileSide &&
                rect.Height <= MaxWhiteTileSide && IsWhiteTile(pixels, rect);
            if (padding == 1 && pixels != null && !OperatingSystem.IsBrowser())
                sprite.TrimmedSource = SpriteCoverage.Trim(pixels, rect);
        }
        return new SpriteResource("Sprite atlas", surface.Snapshot(), dispose);
    }

    public void Dispose()
    {
        CubicAtlas?.Dispose();
        CubicAtlas = null;
        if (standardAtlas is { IsValueCreated: true })
            standardAtlas.Value?.Dispose();
        standardAtlas = null;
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
