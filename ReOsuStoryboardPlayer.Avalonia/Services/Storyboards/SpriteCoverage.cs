using System;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;

internal static class SpriteCoverage
{
    // A changed quad can round to different pixels along a rotated edge.
    // Only tighten sprites surrounded on all four sides by transparent texels.
    internal static SKRect Trim(SKPixmap pixels, SKRect source)
    {
        var stride = pixels.Width;
        if (pixels.AlphaType != SKAlphaType.Premul ||
            pixels.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888) ||
            pixels.RowBytes != stride * 4 || source.Width <= 2 || source.Height <= 2)
            return default;

        var data = pixels.GetPixelSpan<uint>();
        int x0 = (int)source.Left, y0 = (int)source.Top;
        int width = (int)source.Width, height = (int)source.Height;
        int left = width, right = -1, top = height, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            var row = data.Slice((y0 + y) * stride + x0, width);
            var first = row.IndexOfAnyExcept(0u);
            if (first < 0)
                continue;
            if (y == 0 || y == height - 1 || first == 0 || row[^1] != 0)
                return default;
            left = Math.Min(left, first);
            right = Math.Max(right, row.LastIndexOfAnyExcept(0u));
            top = Math.Min(top, y);
            bottom = y;
        }
        if (right < 0)
            return default;

        // Linear sampling needs one transparent texel beyond the visible pixels.
        var trimmed = new SKRect(x0 + left - 1, y0 + top - 1, x0 + right + 2, y0 + bottom + 2);
        return trimmed == source ? default : trimmed;
    }
}
