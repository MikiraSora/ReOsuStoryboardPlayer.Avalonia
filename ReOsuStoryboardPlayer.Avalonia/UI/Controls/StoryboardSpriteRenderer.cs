using System;
using System.Collections.Generic;
using System.Numerics;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Core.Base;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

internal sealed class StoryboardSpriteRenderer : IDisposable
{
    // DrawAtlas takes whole arrays. Use smaller, reusable buffers for the tail of a run.
    private const int Capacity = 1024;
    private sealed class Buffer(int length)
    {
        public readonly SKRect[] Sources = new SKRect[length];
        public readonly SKRotationScaleMatrix[] Transforms = new SKRotationScaleMatrix[length];
        public readonly SKColor[] Colors = new SKColor[length];
    }

    private readonly Buffer batch = new(Capacity);
    private readonly Buffer[] tails = new Buffer[BitOperations.Log2(Capacity)];
    private readonly SKPaint atlasPaint = new();
    private readonly SKPaint imagePaint = new();
    private SKColor? lastTint;

    public void Dispose()
    {
        imagePaint.Dispose();
        atlasPaint.Dispose();
    }

    public void Draw(SKCanvas canvas, List<StoryboardObject> objects, StoryboardResource resources,
        StoryboardFilterQuality quality, bool antialias, SKRect clip)
    {
        var sampling = quality.ToSamplingOptions();
        imagePaint.IsAntialias = antialias;
        var atlas = !antialias && quality is (StoryboardFilterQuality.None or StoryboardFilterQuality.Low)
            ? resources.Atlas?.Image : null;
        string lastPath = null;
        SKImage texture = null;
        SKImage current = null;
        SKImage image = null;
        SKRect source = default;
        var additive = false;
        var count = 0;

        foreach (var obj in objects)
        {
            if (obj.Color.W == 0 || obj.Scale.X == 0 || obj.Scale.Y == 0)
                continue;

            if (lastPath != obj.ImageFilePath)
            {
                lastPath = obj.ImageFilePath;
                var sprite = lastPath == null ? null : resources.GetSprite(lastPath);
                texture = sprite?.Image;
                if (texture != null)
                {
                    var packed = atlas != null && !sprite.AtlasSource.IsEmpty;
                    source = packed ? sprite.AtlasSource : SKRect.Create(texture.Width, texture.Height);
                    current = packed ? atlas : texture;
                }
            }
            if (texture == null)
                continue;

            var sx = obj.IsHorizonFlip ? -obj.Scale.X : obj.Scale.X;
            var sy = obj.IsVerticalFlip ? -obj.Scale.Y : obj.Scale.Y;
            var ox = source.Width * ((sx < 0 ? obj.OriginOffset.X : -obj.OriginOffset.X) - 0.5f);
            var oy = source.Height * ((sy < 0 ? -obj.OriginOffset.Y : obj.OriginOffset.Y) - 0.5f);
            var color = new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z, obj.Color.W);

            // RSXform cannot express a reflection or different X/Y scales. DrawAtlas
            // also ignores antialiasing at the edges of individual quads.
            if (sx != sy || antialias)
            {
                if (count != 0)
                {
                    Flush(canvas, image, sampling, additive, count);
                    count = 0;
                }
                DrawImage(canvas, texture, obj, sampling, color, ox, oy, sx, sy);
                continue;
            }

            // Only combine adjacent sprites. Sorting by texture would change alpha compositing.
            if (current != image || additive != obj.IsAdditive)
            {
                if (count != 0)
                {
                    Flush(canvas, image, sampling, additive, count);
                    count = 0;
                }
                image = current;
                additive = obj.IsAdditive;
            }

            var x = obj.Postion.X;
            var y = obj.Postion.Y;
            var cos = sx;
            var sin = 0f;
            if (obj.Rotate == 0)
            {
                x += ox * sx;
                y += oy * sy;
                if (sx > 0 && (x >= clip.Right || y >= clip.Bottom ||
                    x + source.Width * sx <= clip.Left || y + source.Height * sy <= clip.Top))
                    continue;
            }
            else
            {
                var (s, c) = MathF.SinCos(obj.Rotate);
                sin = sx * s;
                cos = sx * c;
                x += cos * ox - sin * oy;
                y += sin * ox + cos * oy;
            }

            batch.Sources[count] = source;
            batch.Transforms[count] = new SKRotationScaleMatrix(cos, sin, x, y);
            batch.Colors[count] = color;
            if (++count == Capacity)
            {
                Flush(canvas, image, sampling, additive, count);
                count = 0;
            }
        }

        if (count != 0)
            Flush(canvas, image, sampling, additive, count);
    }

    private void Flush(SKCanvas canvas, SKImage image, SKSamplingOptions sampling, bool additive, int count)
    {
        // Modulate tints each texture sample. The paint controls blending onto the destination.
        atlasPaint.BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
        var offset = 0;
        while (offset < count)
        {
            var buffer = batch;
            if (count < Capacity)
            {
                var index = BitOperations.Log2((uint)(count - offset));
                buffer = tails[index] ??= new Buffer(1 << index);
                var length = buffer.Sources.Length;
                Array.Copy(batch.Sources, offset, buffer.Sources, 0, length);
                Array.Copy(batch.Transforms, offset, buffer.Transforms, 0, length);
                Array.Copy(batch.Colors, offset, buffer.Colors, 0, length);
            }
            canvas.DrawAtlas(image, buffer.Sources, buffer.Transforms, buffer.Colors,
                SKBlendMode.Modulate, sampling, atlasPaint);
            offset += buffer.Sources.Length;
        }
    }

    private void DrawImage(SKCanvas canvas, SKImage image, StoryboardObject obj, SKSamplingOptions sampling,
        SKColor color, float ox, float oy, float sx, float sy)
    {
        imagePaint.BlendMode = obj.IsAdditive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
        if (lastTint != color)
        {
            var white = color.Red == 255 && color.Green == 255 && color.Blue == 255;
            imagePaint.Color = white ? color : SKColors.White;
            using var filter = white ? null : SKColorFilter.CreateBlendMode(color, SKBlendMode.Modulate);
            imagePaint.ColorFilter = filter;
            lastTint = color;
        }
        canvas.Save();
        try
        {
            canvas.Translate(obj.Postion.X, obj.Postion.Y);
            canvas.RotateRadians(obj.Rotate);
            canvas.Scale(sx, sy);
            canvas.DrawImage(image, ox, oy, sampling, imagePaint);
        }
        finally
        {
            canvas.Restore();
        }
    }
}
