using System;
using System.Collections.Generic;
using System.Linq;
using ReOsuStoryboardPlayer.Core.Base;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;

internal static class SpriteAtlas
{
    // Only promote textures that repeatedly interrupt another draw in Z order.
    // Two objects can share a frame at either endpoint of their lifetimes.
    public static void PackFrequentTextures(StoryboardResource resources, IReadOnlyList<StoryboardObject> objects,
        List<SpriteResource> packed, int side, ref int width, ref int height, int padding = 1)
    {
        const int minimumSwitches = 32;
        var switches = new Dictionary<SpriteResource, int>();
        for (var i = 1; i < objects.Count; i++)
        {
            var a = objects[i - 1];
            var b = objects[i];
            if (a.FrameEndTime < b.FrameStartTime || b.FrameEndTime < a.FrameStartTime ||
                a.ImageFilePath == b.ImageFilePath || a.ImageFilePath == null || b.ImageFilePath == null)
                continue;
            var first = resources.GetSprite(a.ImageFilePath);
            var second = resources.GetSprite(b.ImageFilePath);
            if (first?.Image == null || second?.Image == null || first == second)
                continue;
            Count(first);
            Count(second);
        }

        void Count(SpriteResource sprite)
        {
            if (sprite.AtlasSource.IsEmpty && sprite.Source.Width <= 1024 && sprite.Source.Height <= 1024)
                switches[sprite] = switches.GetValueOrDefault(sprite) + 1;
        }

        var extra = switches.Where(p => p.Value >= minimumSwitches).Select(p => p.Key).ToHashSet();
        if (extra.Count == 0)
            return;

        // Replacing DrawImage with a mesh may round a rotated edge to a different
        // pixel. Check the margin once even if many objects rotate the same image.
        var checkedMargins = new HashSet<SpriteResource>();
        foreach (var obj in objects)
        {
            if (obj.ImageFilePath == null || resources.GetSprite(obj.ImageFilePath) is not { } sprite ||
                !extra.Contains(sprite) || checkedMargins.Contains(sprite))
                continue;
            if (obj.Rotate == 0 && !obj.ContainNonValueCommand && !obj.CommandMap.ContainsKey(Event.Rotate))
                continue;
            checkedMargins.Add(sprite);
            if (!HasTransparentMargin(sprite))
                extra.Remove(sprite);
        }
        if (extra.Count == 0 || extra.Count + packed.Count < 2)
            return;

        // Preserve all animation frames and glyphs. Allow at most 1 MiB of RGBA
        // packing overhead beyond the old page and the promoted texels.
        var budget = width * height + extra.Sum(s => (long)s.Source.Width * (long)s.Source.Height) + 256 * 1024;
        var sprites = packed.Concat(extra).OrderByDescending(s => s.Source.Height).ToArray();
        var locations = new SKRect[sprites.Length];
        var skyline = new int[side];
        int usedWidth = 0, usedHeight = 0;
        for (var i = 0; i < sprites.Length; i++)
        {
            var w = (int)sprites[i].Source.Width + 2 * padding;
            var h = (int)sprites[i].Source.Height + 2 * padding;
            var (x, y) = FindSpace(skyline, w);
            if (y + h > side)
                return;
            skyline.AsSpan(x, w).Fill(y + h);
            usedWidth = Math.Max(usedWidth, x + w);
            usedHeight = Math.Max(usedHeight, y + h);
            locations[i] = SKRect.Create(x + padding, y + padding, w - 2 * padding, h - 2 * padding);
        }
        if (usedWidth * usedHeight > budget)
            return;
        for (var i = 0; i < sprites.Length; i++)
            sprites[i].AtlasSource = locations[i];
        packed.AddRange(extra);
        width = usedWidth;
        height = usedHeight;
    }

    private static bool HasTransparentMargin(SpriteResource sprite)
    {
        var raster = sprite.Image.ToRasterImage(true);
        using var decoded = ReferenceEquals(raster, sprite.Image) ? null : raster;
        using var pixels = raster?.PeekPixels();
        return pixels != null && !SpriteCoverage.Trim(pixels, sprite.Source).IsEmpty;
    }

    private static (int X, int Y) FindSpace(int[] skyline, int width)
    {
        var best = (X: 0, Y: skyline.Length);
        for (var x = 0; x <= skyline.Length - width;)
        {
            var y = skyline[x];
            var next = x + 1;
            for (var i = next; i < x + width; i++)
            {
                if (skyline[i] < y)
                    continue;
                y = skyline[i];
                next = i + 1;
            }
            if (y < best.Y)
                best = (x, y);
            if (y == 0)
                break;
            // Any earlier start would still cover the tallest column.
            x = next;
        }
        return best;
    }
}
