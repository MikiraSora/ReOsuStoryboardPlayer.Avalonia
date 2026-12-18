using System;
using System.Numerics;
using System.Runtime.InteropServices;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Core.Kernel;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

internal sealed class StoryboardSpriteRenderer : IDisposable
{
    // Large runs amortize draw calls. The public array overloads need smaller
    // batches to keep the cost of copying partial buffers bounded.
    private readonly bool counted;
    private readonly int capacity;
    private sealed class Buffer(int length)
    {
        public readonly SKRect[] Sources = new SKRect[length];
        public readonly SKRotationScaleMatrix[] Transforms = new SKRotationScaleMatrix[length];
        public readonly SKColor[] Colors = new SKColor[length];
    }

    private readonly Buffer batch;
    private readonly Buffer[] tails;
    private readonly SKPaint atlasPaint = new();
    private readonly SKPaint imagePaint = new();
    private bool imageAdditive;
    private bool atlasAdditive;
    private SKColor? lastTint;
    private const int TintsPerBucket = 4;
    private readonly (SKColor Tint, SKColorFilter Filter)[] tints = new (SKColor, SKColorFilter)[256 * TintsPerBucket];
    private readonly SpriteMesh mesh = new();

    public StoryboardSpriteRenderer() : this(true) { }

    internal StoryboardSpriteRenderer(bool useCountedBatches)
    {
        counted = useCountedBatches && SkiaBatch.IsSupported;
        capacity = counted ? 4096 : 1024;
        batch = new Buffer(capacity);
        tails = counted ? null : new Buffer[capacity];
    }

    public void Dispose()
    {
        mesh.Dispose();
        imagePaint.Dispose();
        atlasPaint.Dispose();
        foreach (var entry in tints)
            entry.Filter?.Dispose();
    }

    public int AtlasCalls { get; private set; }
    public int MeshCalls { get; private set; }
    public int ImageCalls { get; private set; }
    public int SpritesDrawn { get; private set; }

    public void DrawFrame(SKCanvas canvas, ReadOnlySpan<StoryboardSprite> objects, StoryboardResource resources,
        StoryboardFilterQuality quality, bool antialias, bool wide, float screenWidth, float screenHeight)
    {
        var storyboardWidth = wide ? 854f : 640f;
        var storyboardHeight = 480f;

        if (screenWidth <= 0 || screenHeight <= 0)
            return;

        //垂直居中且按宽度等比例缩放
        var canvasScale = Math.Min(screenWidth / storyboardWidth, screenHeight / storyboardHeight);
        var widescreenOffsetX = wide ? 107 : 0;
        var canvasOffsetX = (screenWidth / canvasScale - storyboardWidth) / 2;
        var canvasOffsetY = (screenHeight / canvasScale - storyboardHeight) / 2;

        canvas.Save();
        try
        {
            canvas.Scale(canvasScale);
            canvas.Translate(canvasOffsetX + widescreenOffsetX, canvasOffsetY);
            var clipRect = SKRect.Create(-widescreenOffsetX, 0, storyboardWidth, storyboardHeight);
            canvas.ClipRect(clipRect);

            Draw(canvas, objects, resources, quality, antialias, clipRect);
        }
        finally
        {
            canvas.Restore();
        }
    }

    public void Draw(SKCanvas canvas, ReadOnlySpan<StoryboardSprite> objects, StoryboardResource resources,
        StoryboardFilterQuality quality, bool antialias, SKRect clip)
    {
        AtlasCalls = MeshCalls = ImageCalls = SpritesDrawn = 0;
        var sampling = quality.ToSamplingOptions();
        imagePaint.IsAntialias = antialias;
        var atlas = !antialias && quality is (StoryboardFilterQuality.None or StoryboardFilterQuality.Low)
            ? resources.Atlas?.Image : null;
        string lastPath = null;
        SKImage texture = null;
        SKImage current = null;
        SKImage meshTexture = null;
        SKImage image = null;
        SKRect source = default;
        var halfWidth = 0f;
        var halfHeight = 0f;
        var additive = false;
        var count = 0;

        foreach (ref readonly var obj in objects)
        {
            if (obj.Color.W == 0 || obj.Scale.X == 0 || obj.Scale.Y == 0)
                continue;

            if (!ReferenceEquals(lastPath, obj.ImageFilePath))
            {
                lastPath = obj.ImageFilePath;
                var sprite = lastPath == null ? null : resources.GetSprite(lastPath);
                texture = sprite?.Image;
                if (texture != null)
                {
                    var packed = atlas != null && !sprite.AtlasSource.IsEmpty;
                    source = packed ? sprite.AtlasSource : sprite.Source;
                    current = packed ? atlas : texture;
                    halfWidth = -0.5f * source.Width;
                    halfHeight = -0.5f * source.Height;
                }
            }
            if (texture == null)
                continue;

            // Most particles are centred and unrotated. Feed the current atlas
            // batch directly, without converting half-precision anchor offsets.
            var scale = obj.Scale.X;
            if (current == image && additive == obj.IsAdditive && mesh.Count == 0 &&
                scale > 0 && scale == obj.Scale.Y && obj.Rotate == 0 &&
                !obj.IsHorizonFlip && !obj.IsVerticalFlip &&
                obj.OriginOffset.X.IsZero && obj.OriginOffset.Y.IsZero)
            {
                var left = obj.Position.X + halfWidth * scale;
                var top = obj.Position.Y + halfHeight * scale;
                if (left >= clip.Right || top >= clip.Bottom ||
                    left + source.Width * scale <= clip.Left || top + source.Height * scale <= clip.Top)
                    continue;

                batch.Sources[count] = source;
                batch.Transforms[count] = new SKRotationScaleMatrix(scale, 0, left, top);
                batch.Colors[count] = new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z, obj.Color.W);
                if (++count == capacity)
                {
                    Flush(canvas, image, sampling, additive, count);
                    count = 0;
                }
                continue;
            }

            var sx = obj.IsHorizonFlip ? -obj.Scale.X : obj.Scale.X;
            var sy = obj.IsVerticalFlip ? -obj.Scale.Y : obj.Scale.Y;
            var ox = obj.OriginOffset.X.IsZero ? halfWidth : source.Width * ((sx < 0 ? obj.OriginOffset.X : -obj.OriginOffset.X) - 0.5f);
            var oy = obj.OriginOffset.Y.IsZero ? halfHeight : source.Height * ((sy < 0 ? -obj.OriginOffset.Y : obj.OriginOffset.Y) - 0.5f);
            if (!antialias && (obj.Rotate != 0 || (sx != sy && current != atlas)) &&
                !clip.Contains(obj.Position.X, obj.Position.Y))
            {
                // Every rotated corner is within the sum of its unrotated axis extents.
                var dx = MathF.Max(MathF.Abs(ox), MathF.Abs(ox + source.Width)) * MathF.Abs(sx);
                var dy = MathF.Max(MathF.Abs(oy), MathF.Abs(oy + source.Height)) * MathF.Abs(sy);
                var radius = dx + dy;
                if (obj.Position.X + radius < clip.Left || obj.Position.Y + radius < clip.Top ||
                    obj.Position.X - radius > clip.Right || obj.Position.Y - radius > clip.Bottom)
                    continue;
            }
            var color = new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z, obj.Color.W);

            // RSXform cannot express a reflection or different X/Y scales. DrawAtlas
            // also ignores antialiasing at the edges of individual quads.
            // Keep a run of the same sprite together even when some instances are square.
            var useMesh = obj.Rotate == 0 && current == atlas &&
                (sx != sy || (mesh.Count > 0 && texture == meshTexture));
            if (mesh.Count > 0 && (!useMesh || additive != obj.IsAdditive))
                FlushMesh(canvas, atlas, sampling, additive);

            if (useMesh || sx != sy || antialias)
            {
                if (count != 0)
                {
                    Flush(canvas, image, sampling, additive, count);
                    count = 0;
                }
                if (useMesh)
                {
                    var left = obj.Position.X + ox * sx;
                    var top = obj.Position.Y + oy * sy;
                    var right = left + source.Width * sx;
                    var bottom = top + source.Height * sy;
                    if (Math.Min(left, right) >= clip.Right || Math.Max(left, right) <= clip.Left ||
                        Math.Min(top, bottom) >= clip.Bottom || Math.Max(top, bottom) <= clip.Top)
                        continue;

                    meshTexture = texture;
                    additive = obj.IsAdditive;
                    mesh.Add(source, color, left, top, right, bottom);
                    if (mesh.Count == SpriteMesh.Capacity)
                        FlushMesh(canvas, atlas, sampling, additive);
                    continue;
                }
                ImageCalls++;
                SpritesDrawn++;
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

            var x = obj.Position.X;
            var y = obj.Position.Y;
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
            if (++count == capacity)
            {
                Flush(canvas, image, sampling, additive, count);
                count = 0;
            }
        }

        if (count != 0)
            Flush(canvas, image, sampling, additive, count);
        if (mesh.Count > 0)
            FlushMesh(canvas, atlas, sampling, additive);
    }

    private void FlushMesh(SKCanvas canvas, SKImage atlas, SKSamplingOptions sampling, bool additive)
    {
        SpritesDrawn += mesh.Count;
        MeshCalls++;
        mesh.Draw(canvas, atlas, sampling, additive, counted);
    }

    private void Flush(SKCanvas canvas, SKImage image, SKSamplingOptions sampling, bool additive, int count)
    {
        // Modulate tints each texture sample. The paint controls blending onto the destination.
        if (atlasAdditive != additive)
        {
            atlasPaint.BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            atlasAdditive = additive;
        }
        SpritesDrawn += count;
        var plain = count >= 16 &&
            !MemoryMarshal.Cast<SKColor, uint>(batch.Colors.AsSpan(0, count)).ContainsAnyExcept(uint.MaxValue);
        AtlasCalls++;
        if (counted)
        {
            SkiaBatch.DrawAtlas(canvas, image, batch.Transforms, batch.Sources, plain ? null : batch.Colors,
                count, sampling, atlasPaint);
            return;
        }
        var buffer = batch;
        if (count < capacity)
        {
            // At most 1/4 unused. Degenerate quads give a single ordered call per tail.
            var step = Math.Max(1, (int)BitOperations.RoundUpToPowerOf2((uint)count) / 8);
            var length = (count + step - 1) & -step;
            buffer = length == capacity ? batch : tails[length] ??= new Buffer(length);
            if (buffer != batch)
            {
                Array.Copy(batch.Sources, buffer.Sources, count);
                Array.Copy(batch.Transforms, buffer.Transforms, count);
                Array.Copy(batch.Colors, buffer.Colors, count);
            }
            Array.Clear(buffer.Transforms, count, length - count);
        }
        if (plain)
            canvas.DrawAtlas(image, buffer.Sources, buffer.Transforms, sampling, atlasPaint);
        else
            canvas.DrawAtlas(image, buffer.Sources, buffer.Transforms, buffer.Colors,
                SKBlendMode.Modulate, sampling, atlasPaint);
    }

    // Similar tints often alternate within a frame. Keep a short, most-recent-first
    // list per hash so a collision doesn't recreate both native filters on every draw.
    private SKColorFilter GetTint(SKColor color)
    {
        var hash = (int)(unchecked((uint)color * 0x9e3779b9u) >> 24);
        var bucket = tints.AsSpan(hash * TintsPerBucket, TintsPerBucket);
        var index = 0;
        while (index < bucket.Length && bucket[index].Tint != color)
            index++;

        SKColorFilter filter;
        if (index == bucket.Length)
        {
            filter = SKColorFilter.CreateBlendMode(color, SKBlendMode.Modulate);
            bucket[--index].Filter?.Dispose();
        }
        else
        {
            filter = bucket[index].Filter;
            if (index == 0)
                return filter;
        }
        for (; index > 0; index--)
            bucket[index] = bucket[index - 1];
        bucket[0] = (color, filter);
        return filter;
    }

    private void DrawImage(SKCanvas canvas, SKImage image, in StoryboardSprite obj, SKSamplingOptions sampling,
        SKColor color, float ox, float oy, float sx, float sy)
    {
        if (imageAdditive != obj.IsAdditive)
        {
            imagePaint.BlendMode = obj.IsAdditive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            imageAdditive = obj.IsAdditive;
        }
        if (lastTint != color)
        {
            var white = color.Red == 255 && color.Green == 255 && color.Blue == 255;
            var wasWhite = lastTint is { Red: 255, Green: 255, Blue: 255 };
            if (white || wasWhite || lastTint == null)
                imagePaint.Color = white ? color : SKColors.White;
            if (!white || !wasWhite)
                imagePaint.ColorFilter = white ? null : GetTint(color);
            lastTint = color;
        }
        canvas.Save();
        try
        {
            canvas.Translate(obj.Position.X, obj.Position.Y);
            if (obj.Rotate != 0)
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
