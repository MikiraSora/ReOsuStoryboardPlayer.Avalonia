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
    private readonly SKPaint imagePaint = new() { Color = SKColors.White };
    private bool imageAdditive;
    private bool atlasAdditive;
    private byte imageAlpha = byte.MaxValue;
    private bool antialiasImages;
    private float lastAngle;
    private (float Sin, float Cos) lastRotation = (0, 1);

    private struct Tint
    {
        public SKColor Color;
        public SKPaint Paint;
        public bool Additive;
        public bool Antialias;
    }

    private const int TintsPerBucket = 4;
    private readonly Tint[] tints = new Tint[256 * TintsPerBucket];
    private readonly SpriteMesh mesh;
    private readonly bool batchRotatedTransforms;
    private readonly bool batchMixedTransforms;

    public GRBackend? Backend { get; }

    internal StoryboardSpriteRenderer(bool useCountedBatches = true, GRBackend? backend = null)
        : this(useCountedBatches, backend, OperatingSystem.IsWindows(), OperatingSystem.IsBrowser()) { }

    internal StoryboardSpriteRenderer(bool useCountedBatches, GRBackend? backend, bool isWindows, bool isBrowser = false)
    {
        Backend = backend;
        // WebGL benefits from batching rotated quads, but moving ordinary
        // particles from DrawAtlas to a larger mesh costs more on WASM.
        batchMixedTransforms = backend == GRBackend.Vulkan || (isWindows && backend == GRBackend.OpenGL);
        batchRotatedTransforms = batchMixedTransforms || (isBrowser && backend == GRBackend.OpenGL);
        counted = useCountedBatches && SkiaBatch.IsSupported(backend);
        mesh = new SpriteMesh(batchMixedTransforms && counted ? 2048 : 256);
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
            entry.Paint?.Dispose();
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

            var start = !antialias && quality is (StoryboardFilterQuality.None or StoryboardFilterQuality.Low) &&
                resources.Atlas?.Image != null ? DrawBackground(canvas, objects, resources, clipRect) : 0;
            Draw(canvas, objects[start..], resources, quality, antialias, clipRect);
            if (start != 0)
                SpritesDrawn++;
        }
        finally
        {
            canvas.Restore();
        }
    }

    // Only inspect the first few layers. Do not scan thousands of particles per frame.
    // A fully opaque white tile with SrcOver can replace all earlier draws inside the clip.
    private static int DrawBackground(SKCanvas canvas, ReadOnlySpan<StoryboardSprite> objects,
        StoryboardResource resources, SKRect clip)
    {
        for (var i = Math.Min(objects.Length, 16) - 1; i >= 0; i--)
        {
            ref readonly var obj = ref objects[i];
            if (obj.Color.W != byte.MaxValue || obj.IsAdditive || obj.Rotate != 0 ||
                obj.Scale.X * StoryboardResource.MaxWhiteTileSide < clip.Width ||
                obj.Scale.Y * StoryboardResource.MaxWhiteTileSide < clip.Height ||
                !obj.OriginOffset.X.IsZero || !obj.OriginOffset.Y.IsZero || obj.ImageFilePath == null)
                continue;

            var sprite = resources.GetSprite(obj.ImageFilePath);
            if (sprite is not { WhiteAtlasTile: true, Image: not null } || !canvas.IsClipRect)
                continue;

            var w = sprite.AtlasSource.Width * obj.Scale.X * 0.5f;
            var h = sprite.AtlasSource.Height * obj.Scale.Y * 0.5f;
            // Skia expands the local clip bounds for conservative rejection.
            var bounds = canvas.LocalClipBounds;
            if (!(float.IsFinite(w) && float.IsFinite(h) &&
                obj.Position.X - w < bounds.Left && obj.Position.X + w > bounds.Right &&
                obj.Position.Y - h < bounds.Top && obj.Position.Y + h > bounds.Bottom))
                continue;

            canvas.DrawColor(new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z));
            return i + 1;
        }
        return 0;
    }

    public void Draw(SKCanvas canvas, ReadOnlySpan<StoryboardSprite> objects, StoryboardResource resources,
        StoryboardFilterQuality quality, bool antialias, SKRect clip)
    {
        AtlasCalls = MeshCalls = ImageCalls = SpritesDrawn = 0;
        var sampling = quality.ToSamplingOptions();
        if (antialiasImages != antialias)
        {
            antialiasImages = antialias;
            imagePaint.IsAntialias = antialias;
        }
        var atlas = !antialias && quality is (StoryboardFilterQuality.None or StoryboardFilterQuality.Low)
            ? resources.Atlas?.Image : null;
        var batchImages = batchMixedTransforms && !antialias && quality == StoryboardFilterQuality.Low;
        mesh.BeginFrame(resources, sampling);
        string lastPath = null, previousPath = null;
        SpriteResource sprite = null, previousSprite = null;
        SKImage texture = null;
        SKImage current = null;
        SKImage meshTexture = null;
        SKImage batchImage = null;
        SKRect source = default;
        var trimmed = false;
        var centerLeft = 0f;
        var centerTop = 0f;
        var additive = false;
        var count = 0;
        var sources = batch.Sources;
        var transforms = batch.Transforms;
        var colors = batch.Colors;

        for (var i = 0; i < objects.Length; i++)
        {
            ref readonly var obj = ref objects[i];
            // Cull uniformly collapsed sprites before looking up their texture.
            if (obj.Color.W == 0 || obj.Scale.X == 0)
                continue;

            if (!ReferenceEquals(lastPath, obj.ImageFilePath))
            {
                // Alternating glyphs can reuse the other recent lookup within this frame.
                var path = obj.ImageFilePath;
                var next = ReferenceEquals(path, previousPath) ? previousSprite :
                    path == null ? null : resources.GetSprite(path);
                (previousPath, previousSprite) = (lastPath, sprite);
                (lastPath, sprite) = (path, next);
                texture = sprite?.Image;
                if (texture != null)
                {
                    var packed = atlas != null && !sprite.AtlasSource.IsEmpty;
                    var original = packed ? sprite.AtlasSource : sprite.Source;
                    trimmed = batchImages && !sprite.TrimmedSource.IsEmpty && (atlas != null || sprite.AtlasSource.IsEmpty);
                    source = trimmed ? sprite.TrimmedSource : original;
                    current = packed ? atlas : texture;
                    // Trimming changes the quad, never the storyboard's pivot.
                    centerLeft = source.Left - original.MidX;
                    centerTop = source.Top - original.MidY;
                }
            }
            if (texture == null)
                continue;

            // Most particles are centred and unrotated. Feed the current atlas
            // batch directly, without converting half-precision anchor offsets.
            var scale = obj.Scale.X;
            if (current == batchImage && additive == obj.IsAdditive && mesh.Count == 0 &&
                scale == obj.Scale.Y && scale > 0 && obj.Rotate == 0 &&
                !obj.IsHorizonFlip && !obj.IsVerticalFlip &&
                obj.OriginOffset.X.IsZero && obj.OriginOffset.Y.IsZero)
            {
                var left = obj.Position.X + centerLeft * scale;
                var top = obj.Position.Y + centerTop * scale;
                if (left >= clip.Right || top >= clip.Bottom ||
                    left + source.Width * scale <= clip.Left || top + source.Height * scale <= clip.Top)
                    continue;

                sources[count] = source;
                transforms[count] = new SKRotationScaleMatrix(scale, 0, left, top);
                colors[count] = new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z, obj.Color.W);
                if (++count == capacity)
                {
                    Flush(canvas, batchImage, sampling, additive, count);
                    count = 0;
                }
                continue;
            }

            // Uniform particles already passed both scale checks above.
            if (obj.Scale.Y == 0)
                continue;
            var sx = obj.IsHorizonFlip ? -obj.Scale.X : obj.Scale.X;
            var sy = obj.IsVerticalFlip ? -obj.Scale.Y : obj.Scale.Y;
            var ox = obj.OriginOffset.X.IsZero ? centerLeft : centerLeft + sprite.Source.Width * (sx < 0 ? obj.OriginOffset.X : -obj.OriginOffset.X);
            var oy = obj.OriginOffset.Y.IsZero ? centerTop : centerTop + sprite.Source.Height * (sy < 0 ? -obj.OriginOffset.Y : obj.OriginOffset.Y);
            var (rotationSin, rotationCos) = antialias || obj.Rotate == 0 ? (0f, 1f) : Rotation(obj.Rotate);
            if (!antialias && (obj.Rotate != 0 || (sx != sy && current != atlas)) &&
                !clip.Contains(obj.Position.X, obj.Position.Y) &&
                IsOutside(clip, obj.Position.X, obj.Position.Y, rotationSin, rotationCos,
                    ox * sx, oy * sy, -0.5f * source.Width * sx, -0.5f * source.Height * sy))
                continue;
            var color = new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z, obj.Color.W);

            // RSXform cannot express a reflection or different X/Y scales. DrawAtlas
            // also ignores antialiasing at the edges of individual quads.
            var sameTexture = mesh.Count > 0 && current == batchImage;
            bool useMesh;
            if (current == atlas)
            {
                useMesh = sx != sy
                    ? obj.Rotate == 0 || batchRotatedTransforms
                    : sameTexture && (batchMixedTransforms
                        ? additive == obj.IsAdditive
                        : obj.Rotate == 0 && texture == meshTexture);
            }
            else
            {
                // Larger textures cannot share the atlas, but adjacent quads can
                // still share a shader. Leave isolated images on DrawImage.
                useMesh = batchImages && sx != sy && ((sameTexture && additive == obj.IsAdditive) ||
                    (i + 1 < objects.Length && CanBatchTogether(obj, objects[i + 1])));
            }
            if (mesh.Count > 0 && (!useMesh || !sameTexture || additive != obj.IsAdditive))
                FlushMesh(canvas, batchImage, additive);

            if (useMesh || sx != sy || antialias)
            {
                if (count != 0)
                {
                    Flush(canvas, batchImage, sampling, additive, count);
                    count = 0;
                }
                if (useMesh)
                {
                    if (obj.Rotate == 0)
                    {
                        var left = obj.Position.X + ox * sx;
                        var top = obj.Position.Y + oy * sy;
                        var right = left + source.Width * sx;
                        var bottom = top + source.Height * sy;
                        if (Math.Min(left, right) >= clip.Right || Math.Max(left, right) <= clip.Left ||
                            Math.Min(top, bottom) >= clip.Bottom || Math.Max(top, bottom) <= clip.Top)
                            continue;
                        mesh.Add(source, color, left, top, right, bottom);
                    }
                    else
                    {
                        mesh.AddRotated(source, color, obj.Position.X, obj.Position.Y, rotationSin, rotationCos,
                            ox * sx, oy * sy, (ox + source.Width) * sx, (oy + source.Height) * sy);
                    }

                    batchImage = current;
                    meshTexture = texture;
                    additive = obj.IsAdditive;
                    if (mesh.Count == mesh.Capacity)
                        FlushMesh(canvas, batchImage, additive);
                    continue;
                }
                ImageCalls++;
                SpritesDrawn++;
                DrawImage(canvas, texture, obj, sampling, color, ox, oy, sx, sy, trimmed ? source : default);
                continue;
            }

            // Only combine adjacent sprites. Sorting by texture would change alpha compositing.
            if (current != batchImage || additive != obj.IsAdditive)
            {
                if (count != 0)
                {
                    Flush(canvas, batchImage, sampling, additive, count);
                    count = 0;
                }
                batchImage = current;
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
                sin = sx * rotationSin;
                cos = sx * rotationCos;
                x += cos * ox - sin * oy;
                y += sin * ox + cos * oy;
            }

            sources[count] = source;
            transforms[count] = new SKRotationScaleMatrix(cos, sin, x, y);
            colors[count] = color;
            if (++count == capacity)
            {
                Flush(canvas, batchImage, sampling, additive, count);
                count = 0;
            }
        }

        if (count != 0)
            Flush(canvas, batchImage, sampling, additive, count);
        if (mesh.Count > 0)
            FlushMesh(canvas, batchImage, additive);
    }

    // Particles can share the same angle while moving and fading independently.
    private (float Sin, float Cos) Rotation(float radians)
    {
        if (radians != lastAngle)
        {
            lastRotation = MathF.SinCos(radians);
            lastAngle = radians;
        }
        return lastRotation;
    }

    private static bool CanBatchTogether(in StoryboardSprite obj, in StoryboardSprite next) =>
        obj.IsAdditive == next.IsAdditive && obj.ImageFilePath == next.ImageFilePath &&
        next.Color.W != 0 && next.Scale.X != 0 && next.Scale.Y != 0 &&
        (next.IsHorizonFlip ? -next.Scale.X : next.Scale.X) != (next.IsVerticalFlip ? -next.Scale.Y : next.Scale.Y);

    // A rotated sprite can be separated from the clip on a screen axis or on
    // one of its own axes. Test the latter too for long, narrow sprites.
    private static bool IsOutside(SKRect clip, float x, float y, float sin, float cos,
        float left, float top, float negativeHalfWidth, float negativeHalfHeight)
    {
        var width = MathF.Abs(negativeHalfWidth);
        var height = MathF.Abs(negativeHalfHeight);
        var offsetX = left - negativeHalfWidth;
        var offsetY = top - negativeHalfHeight;
        var dx = (x - clip.MidX) + (cos * offsetX - sin * offsetY);
        var dy = (y - clip.MidY) + (sin * offsetX + cos * offsetY);
        var c = MathF.Abs(cos);
        var s = MathF.Abs(sin);
        var clipX = clip.Width * 0.5f;
        var clipY = clip.Height * 0.5f;
        // Keep boundary cases for Skia, including near-axis rotations.
        var guard = 1 + (width + height + MathF.Abs(offsetX) + MathF.Abs(offsetY)) * 0.0005f;
        return MathF.Abs(dx) > clipX + width * c + height * s + guard ||
               MathF.Abs(dy) > clipY + width * s + height * c + guard ||
               MathF.Abs(dx * cos + dy * sin) > width + clipX * c + clipY * s + guard ||
               MathF.Abs(dy * cos - dx * sin) > height + clipX * s + clipY * c + guard;
    }

    private void FlushMesh(SKCanvas canvas, SKImage image, bool additive)
    {
        SpritesDrawn += mesh.Count;
        MeshCalls++;
        mesh.Draw(canvas, image, additive, counted);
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

    // Keep four recent paints per bucket. The native paint owns its filter
    // and can replace it without allocating another paint when evicted.
    private SKPaint ImagePaint(SKColor color, bool additive)
    {
        if (((uint)color & 0x00ffffffu) == 0x00ffffffu)
        {
            if (imageAlpha != color.Alpha)
            {
                imagePaint.Color = color;
                imageAlpha = color.Alpha;
            }
            if (imageAdditive != additive)
            {
                imagePaint.BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
                imageAdditive = additive;
            }
            return imagePaint;
        }

        var hash = (int)(unchecked((uint)color * 0x9e3779b9u) >> 24);
        var bucket = tints.AsSpan(hash * TintsPerBucket, TintsPerBucket);
        var index = 0;
        while (index < bucket.Length && bucket[index].Color != color)
            index++;

        if (index == bucket.Length)
        {
            ref var tail = ref bucket[--index];
            tail.Paint ??= new SKPaint { Color = SKColors.White };
            if (counted)
                SkiaBatch.SetModulation(tail.Paint, color);
            else
            {
                using var filter = SKColorFilter.CreateBlendMode(color, SKBlendMode.Modulate);
                tail.Paint.ColorFilter = filter;
            }
            tail.Color = color;
        }
        if (index != 0)
        {
            var match = bucket[index];
            for (; index > 0; index--)
                bucket[index] = bucket[index - 1];
            bucket[0] = match;
        }
        ref var tint = ref bucket[0];
        if (tint.Additive != additive)
        {
            tint.Paint.BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            tint.Additive = additive;
        }
        if (tint.Antialias != antialiasImages)
        {
            tint.Paint.IsAntialias = antialiasImages;
            tint.Antialias = antialiasImages;
        }
        return tint.Paint;
    }

    private void DrawImage(SKCanvas canvas, SKImage image, in StoryboardSprite obj, SKSamplingOptions sampling,
        SKColor color, float ox, float oy, float sx, float sy, SKRect subset)
    {
        var paint = ImagePaint(color, obj.IsAdditive);
        canvas.Save();
        try
        {
            canvas.Translate(obj.Position.X, obj.Position.Y);
            if (obj.Rotate != 0)
                canvas.RotateRadians(obj.Rotate);
            canvas.Scale(sx, sy);
            if (subset.IsEmpty)
                canvas.DrawImage(image, ox, oy, sampling, paint);
            else
                canvas.DrawImage(image, subset, SKRect.Create(ox, oy, subset.Width, subset.Height), sampling, paint);
        }
        finally
        {
            canvas.Restore();
        }
    }
}
