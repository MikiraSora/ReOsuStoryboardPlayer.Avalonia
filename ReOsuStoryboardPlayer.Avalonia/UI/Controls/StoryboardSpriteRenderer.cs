using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Core.Kernel;
using ReOsuStoryboardPlayer.Core.PrimitiveValue;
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

        public void CopyTo(Buffer target, int offset, int count)
        {
            Array.Copy(Sources, 0, target.Sources, offset, count);
            Array.Copy(Transforms, 0, target.Transforms, offset, count);
            Array.Copy(Colors, 0, target.Colors, offset, count);
        }
    }

    private readonly Buffer atlasBuffer;
    private readonly Buffer[] tails;
    private const int MaxAdditiveTextures = 32;
    private const int AdditiveCapacity = 128;
    private struct AdditiveRun
    {
        public SKImage Image;
        public Buffer Sprites;
        public int Count;
    }
    private AdditiveRun[] additiveRuns;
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
        atlasBuffer = new Buffer(capacity);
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

            var start = !antialias && (batchMixedTransforms ||
                quality is StoryboardFilterQuality.None or StoryboardFilterQuality.Low) &&
                resources.UploadAtlas?.Image != null ? DrawBackground(canvas, objects, resources, clipRect) : 0;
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

            var w = sprite.Source.Width * obj.Scale.X * 0.5f;
            var h = sprite.Source.Height * obj.Scale.Y * 0.5f;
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
        var batchImages = batchMixedTransforms && !antialias && quality == StoryboardFilterQuality.Low;
        var deviceQuads = batchMixedTransforms && !antialias &&
            quality is StoryboardFilterQuality.Medium or StoryboardFilterQuality.High;
        var matrix = deviceQuads ? canvas.TotalMatrix : default;
        deviceQuads = deviceQuads && matrix.SkewX == 0 && matrix.SkewY == 0 &&
            matrix.Persp0 == 0 && matrix.Persp1 == 0 && matrix.Persp2 == 1;
        // Mitchell needs a two-texel border, even after a live filter change.
        // Trilinear filtering can share level zero only under magnification.
        // Bound the minimum stretch through any rotation and stay clear of LOD 1.
        var magnifiedOnly = deviceQuads && quality == StoryboardFilterQuality.Medium && Backend == GRBackend.Vulkan;
        var glMipmaps = deviceQuads && quality == StoryboardFilterQuality.Medium && Backend == GRBackend.OpenGL;
        var minScale = magnifiedOnly ? 1.0625f / Math.Min(Math.Abs(matrix.ScaleX), Math.Abs(matrix.ScaleY)) : 0;
        // After a switch from High the wider page is already uploaded. Reuse
        // its level zero for magnification, still using Medium's sampler.
        var useCubicAtlas = deviceQuads && (quality == StoryboardFilterQuality.High ||
            (magnifiedOnly && resources.CubicAtlas != null));
        var atlas = useCubicAtlas ? resources.CubicAtlas?.Image :
            !antialias && (magnifiedOnly || quality is StoryboardFilterQuality.None or StoryboardFilterQuality.Low)
                ? resources.Atlas?.Image : null;
        var batchStandalone = batchImages || deviceQuads;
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
        var particleOrigin = 0u;
        var particleLeft = 0f;
        var particleTop = 0f;
        var additive = false;
        var count = 0;
        var pending = 0;
        var sources = atlasBuffer.Sources;
        var transforms = atlasBuffer.Transforms;
        var colors = atlasBuffer.Colors;

        for (var i = 0; i < objects.Length; i++)
        {
            ref readonly var obj = ref objects[i];
            if (SkipBeforeLookup(obj))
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
                    // ANGLE can select different mip levels for a lazily uploaded
                    // image in a mesh. A white tile is identical at every level.
                    if (glMipmaps)
                        batchStandalone = sprite.WhiteAtlasTile || texture.IsTextureBacked;
                    var region = useCubicAtlas ? sprite.CubicAtlasSource : sprite.AtlasSource;
                    var packed = atlas != null && !region.IsEmpty;
                    // A texture choice lasts until the next lookup. Only use the
                    // atlas if the next sprite will force a fresh choice of LOD.
                    if (packed && magnifiedOnly)
                        packed = Math.Min(Math.Abs(obj.Scale.X), Math.Abs(obj.Scale.Y)) >= minScale &&
                            (i + 1 == objects.Length || (!SkipBeforeLookup(objects[i + 1]) &&
                                obj.ImageFilePath != objects[i + 1].ImageFilePath));
                    var original = packed ? region : sprite.Source;
                    trimmed = batchImages && !sprite.TrimmedSource.IsEmpty && (atlas != null || sprite.AtlasSource.IsEmpty);
                    source = trimmed ? sprite.TrimmedSource : original;
                    current = packed ? atlas : texture;
                    // Trimming changes the quad, never the storyboard's pivot.
                    centerLeft = source.Left - original.MidX;
                    centerTop = source.Top - original.MidY;
                    particleOrigin = 0;
                    particleLeft = centerLeft;
                    particleTop = centerTop;
                }
            }
            if (texture == null)
                continue;

            // Uniform particles often share the same pivot for the entire run.
            var scale = obj.Scale.X;
            if (current == batchImage && additive == obj.IsAdditive && mesh.Count == 0 &&
                scale == obj.Scale.Y && scale > 0 && obj.Rotate == 0 &&
                !obj.IsHorizonFlip && !obj.IsVerticalFlip)
            {
                // HalfVector.Equals tolerates a one-ULP difference. Compare the
                // two half values exactly before reusing a texture-space offset.
                var origin = Unsafe.BitCast<HalfVector, uint>(obj.OriginOffset);
                if (origin != particleOrigin)
                {
                    particleOrigin = origin;
                    particleLeft = centerLeft - sprite.Source.Width * obj.OriginOffset.X;
                    particleTop = centerTop + sprite.Source.Height * obj.OriginOffset.Y;
                }
                var left = obj.Position.X + particleLeft * scale;
                var top = obj.Position.Y + particleTop * scale;
                if (left >= clip.Right || top >= clip.Bottom ||
                    left + source.Width * scale <= clip.Left || top + source.Height * scale <= clip.Top)
                    continue;

                sources[count] = source;
                transforms[count] = new SKRotationScaleMatrix(scale, 0, left, top);
                colors[count] = new SKColor(obj.Color.X, obj.Color.Y, obj.Color.Z, obj.Color.W);
                if (++count == capacity)
                {
                    Flush(canvas, batchImage, sampling, additive, atlasBuffer, count);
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
            var (rotationSin, rotationCos) = antialias || obj.Rotate == 0 ? (0f, 1f)
                : deviceQuads && sx != sy ? ImageRotation(obj.Rotate) : Rotation(obj.Rotate);
            if (!antialias && (obj.Rotate != 0 || (sx != sy && (current != atlas || deviceQuads))) &&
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
                    : !deviceQuads && sameTexture && (batchMixedTransforms
                        ? additive == obj.IsAdditive
                        : obj.Rotate == 0 && texture == meshTexture);
            }
            else
            {
                // Larger textures cannot share the atlas, but adjacent quads can
                // still share a shader. Leave isolated images on DrawImage.
                useMesh = batchStandalone && sx != sy && ((sameTexture && additive == obj.IsAdditive) ||
                    (i + 1 < objects.Length && CanBatchTogether(obj, objects[i + 1])));
            }
            if (mesh.Count > 0 && (!useMesh || !sameTexture || additive != obj.IsAdditive))
                FlushMesh(canvas, batchImage, additive, deviceQuads);

            if (useMesh || sx != sy || antialias)
            {
                if (count != 0 || pending != 0)
                {
                    FinishAtlas(canvas, batchImage, sampling, additive, count, false, ref pending);
                    count = 0;
                }
                if (useMesh)
                {
                    if (deviceQuads)
                    {
                        mesh.AddDeviceQuad(matrix, source, color, obj.Position.X, obj.Position.Y,
                            rotationSin, rotationCos, ox, oy, sx, sy);
                    }
                    else if (obj.Rotate == 0)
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
                        FlushMesh(canvas, batchImage, additive, deviceQuads);
                    continue;
                }
                ImageCalls++;
                SpritesDrawn++;
                DrawImage(canvas, texture, obj, sampling, color, ox, oy, sx, sy, trimmed ? source : default);
                continue;
            }

            if (current != batchImage || additive != obj.IsAdditive)
            {
                if (count != 0 || pending != 0)
                {
                    FinishAtlas(canvas, batchImage, sampling, additive, count, deviceQuads && obj.IsAdditive, ref pending);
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
                Flush(canvas, batchImage, sampling, additive, atlasBuffer, count);
                count = 0;
            }
        }

        if (count != 0 || pending != 0)
            FinishAtlas(canvas, batchImage, sampling, additive, count, false, ref pending);
        if (mesh.Count > 0)
            FlushMesh(canvas, batchImage, additive, deviceQuads);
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

    private (float Sin, float Cos) ImageRotation(float radians)
    {
        // SKCanvas.RotateRadians goes through degrees. Match Skia's rounding
        // and its snap to zero near multiples of a quarter turn.
        var (sin, cos) = Rotation(radians * (180f / MathF.PI) * (MathF.PI / 180f));
        const float threshold = 1f / 65536;
        return (MathF.Abs(sin) <= threshold ? 0 : sin, MathF.Abs(cos) <= threshold ? 0 : cos);
    }

    private static bool SkipBeforeLookup(in StoryboardSprite sprite) =>
        sprite.Color.W == 0 || sprite.Scale.X == 0;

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

    private void FlushMesh(SKCanvas canvas, SKImage image, bool additive, bool deviceQuads)
    {
        SpritesDrawn += mesh.Count;
        MeshCalls++;
        if (!deviceQuads)
        {
            mesh.Draw(canvas, image, additive, counted);
            return;
        }
        canvas.Save();
        try
        {
            canvas.ResetMatrix();
            mesh.Draw(canvas, image, additive, counted);
        }
        finally
        {
            canvas.Restore();
        }
    }

    // Plus sums non-negative channels, so consecutive additive runs may share
    // a draw by texture. End the span before any SrcOver, mesh or image draw.
    private void FinishAtlas(SKCanvas canvas, SKImage image, SKSamplingOptions sampling, bool additive,
        int count, bool nextAdditive, ref int pending)
    {
        if (count != 0)
        {
            if (additive && count <= AdditiveCapacity && (nextAdditive || pending != 0))
                QueueAdditive(canvas, image, sampling, count, ref pending);
            else
                Flush(canvas, image, sampling, additive, atlasBuffer, count);
        }
        if (pending != 0 && !nextAdditive)
            FlushAdditive(canvas, sampling, ref pending);
    }

    // Keep a bounded set of short runs for alternating particles and glyphs.
    // Each draw still samples its own image, including its own mip chain.
    private void QueueAdditive(SKCanvas canvas, SKImage image, SKSamplingOptions sampling, int count, ref int pending)
    {
        additiveRuns ??= new AdditiveRun[MaxAdditiveTextures];
        var i = 0;
        while (i < pending && additiveRuns[i].Image != image)
            i++;
        if (i == additiveRuns.Length)
        {
            FlushAdditive(canvas, sampling, ref pending);
            i = 0;
        }

        ref var run = ref additiveRuns[i];
        if (i == pending)
        {
            pending++;
            run.Image = image;
            run.Sprites ??= new Buffer(AdditiveCapacity);
            run.Count = 0;
        }
        else if (run.Count + count > AdditiveCapacity)
        {
            Flush(canvas, image, sampling, true, run.Sprites, run.Count);
            run.Count = 0;
        }
        atlasBuffer.CopyTo(run.Sprites, run.Count, count);
        run.Count += count;
    }

    private void FlushAdditive(SKCanvas canvas, SKSamplingOptions sampling, ref int pending)
    {
        foreach (ref var run in additiveRuns.AsSpan(0, pending))
        {
            Flush(canvas, run.Image, sampling, true, run.Sprites, run.Count);
            run.Image = null;
        }
        pending = 0;
    }

    private void Flush(SKCanvas canvas, SKImage image, SKSamplingOptions sampling, bool additive, Buffer batch, int count)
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
                batch.CopyTo(buffer, 0, count);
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
