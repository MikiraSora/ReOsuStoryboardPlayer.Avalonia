using System;
using System.Collections.Generic;
using System.Numerics;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

// DrawAtlas only accepts uniform scale. A pair of triangles also supports
// independent X/Y scale and reflections, with one tint per sprite.
internal sealed class SpriteMesh(int capacity) : IDisposable
{
    public int Capacity => batch.Positions.Length / 4;
    private sealed class Buffer
    {
        public readonly SKPoint[] Positions;
        public readonly SKPoint[] Texture;
        public readonly SKColor[] Colors;
        public readonly ushort[] Indices;

        public Buffer(int size)
        {
            Positions = new SKPoint[size * 4];
            Texture = new SKPoint[size * 4];
            Colors = new SKColor[size * 4];
            Indices = new ushort[size * 6];
            for (int i = 0, v = 0; i < Indices.Length; i += 6, v += 4)
            {
                Indices[i] = (ushort)v;
                Indices[i + 1] = Indices[i + 4] = (ushort)(v + 1);
                Indices[i + 2] = Indices[i + 3] = (ushort)(v + 2);
                Indices[i + 5] = (ushort)(v + 3);
            }
        }
    }

    private readonly Buffer batch = new(capacity);
    private readonly Buffer[] tails = new Buffer[BitOperations.Log2((uint)capacity)];
    private readonly SKPaint paint = new();
    private readonly Dictionary<SKImage, SKShader> shaders = new(ReferenceEqualityComparer.Instance);
    private StoryboardResource resources;
    private SKImage currentImage;
    private SKSamplingOptions sampling;
    private bool additiveBlend;
    public int Count { get; private set; }

    public void Add(SKRect source, SKColor color, float left, float top, float right, float bottom)
    {
        var positions = batch.Positions;
        var i = AddTexture(source, color);
        positions[i] = new SKPoint(left, top);
        positions[i + 1] = new SKPoint(right, top);
        positions[i + 2] = new SKPoint(left, bottom);
        positions[i + 3] = new SKPoint(right, bottom);
    }

    public void AddRotated(SKRect source, SKColor color, float x, float y, float sin, float cos,
        float left, float top, float right, float bottom)
    {
        var positions = batch.Positions;
        var i = AddTexture(source, color);
        positions[i] = Rotate(left, top);
        positions[i + 1] = Rotate(right, top);
        positions[i + 2] = Rotate(left, bottom);
        positions[i + 3] = Rotate(right, bottom);

        SKPoint Rotate(float u, float v) => new(x + (cos * u - sin * v), y + (sin * u + cos * v));
    }

    // Match the device-space quad produced by DrawImage. Applying the canvas
    // scale after rounding the vertices in storyboard space can move a thin,
    // rotated edge across a pixel centre. Keep the original texture coordinates.
    public void AddDeviceQuad(in SKMatrix canvas, SKRect source, SKColor color, float x, float y,
        float sin, float cos, float ox, float oy, float sx, float sy)
    {
        var tx = canvas.TransX + canvas.ScaleX * x;
        var ty = canvas.TransY + canvas.ScaleY * y;
        var xx = canvas.ScaleX * cos * sx;
        var xy = canvas.ScaleY * sin * sx;
        var yx = canvas.ScaleX * -sin * sy;
        var yy = canvas.ScaleY * cos * sy;
        var top = new SKPoint(tx + yx * oy, ty + yy * oy);
        var bottom = new SKPoint(tx + yx * (oy + source.Height), ty + yy * (oy + source.Height));
        var left = new SKPoint(xx * ox, xy * ox);
        var right = new SKPoint(xx * (ox + source.Width), xy * (ox + source.Width));
        var i = AddTexture(source, color);
        var positions = batch.Positions;
        positions[i] = top + left;
        positions[i + 1] = top + right;
        positions[i + 2] = bottom + left;
        positions[i + 3] = bottom + right;
    }

    private int AddTexture(SKRect source, SKColor color)
    {
        var texture = batch.Texture;
        var colors = batch.Colors;
        var i = Count++ * 4;
        texture[i] = new SKPoint(source.Left, source.Top);
        texture[i + 1] = new SKPoint(source.Right, source.Top);
        texture[i + 2] = new SKPoint(source.Left, source.Bottom);
        texture[i + 3] = new SKPoint(source.Right, source.Bottom);
        colors[i] = colors[i + 1] = colors[i + 2] = colors[i + 3] = color;
        return i;
    }

    public void BeginFrame(StoryboardResource source, SKSamplingOptions options)
    {
        if (resources == source && sampling == options)
            return;

        // Shaders retain their textures. Never carry them into another storyboard.
        ClearShaders();
        resources = source;
        sampling = options;
    }

    public void Draw(SKCanvas canvas, SKImage image, bool additive, bool counted)
    {
        if (currentImage != image)
        {
            if (!shaders.TryGetValue(image, out var shader))
            {
                shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
                shaders.Add(image, shader);
            }
            paint.Shader = shader;
            currentImage = image;
        }
        if (additiveBlend != additive)
        {
            paint.BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
            additiveBlend = additive;
        }

        if (counted)
        {
            SkiaBatch.DrawMesh(canvas, batch.Positions, batch.Texture, batch.Colors, batch.Indices, Count, paint);
            Count = 0;
            return;
        }

        // DrawVertices copies all supplied vertices, even for a single quad.
        // Keep a bounded set of small buffers. Only clear the unused positions.
        var size = (int)BitOperations.RoundUpToPowerOf2((uint)Count);
        var buffer = batch;
        var used = Count * 4;
        if (size < Capacity)
        {
            buffer = tails[BitOperations.Log2((uint)size)] ??= new Buffer(size);
            Array.Copy(batch.Positions, buffer.Positions, used);
            Array.Copy(batch.Texture, buffer.Texture, used);
            Array.Copy(batch.Colors, buffer.Colors, used);
        }
        Array.Clear(buffer.Positions, used, buffer.Positions.Length - used);
        Count = 0;
        canvas.DrawVertices(SKVertexMode.Triangles, buffer.Positions, buffer.Texture, buffer.Colors,
            SKBlendMode.Modulate, buffer.Indices, paint);
    }

    private void ClearShaders()
    {
        if (shaders.Count == 0)
            return;
        paint.Shader = null;
        currentImage = null;
        foreach (var shader in shaders.Values)
            shader.Dispose();
        shaders.Clear();
    }

    public void Dispose()
    {
        ClearShaders();
        resources = null;
        paint.Dispose();
    }
}
