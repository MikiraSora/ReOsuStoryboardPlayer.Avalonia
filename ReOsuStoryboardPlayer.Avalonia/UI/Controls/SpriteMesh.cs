using System;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

// DrawAtlas only accepts uniform scale. A pair of triangles also supports
// independent X/Y scale and reflections, with one tint per sprite.
internal sealed class SpriteMesh : IDisposable
{
    public const int Capacity = 256;
    private readonly SKPoint[] positions = new SKPoint[Capacity * 4];
    private readonly SKPoint[] texture = new SKPoint[Capacity * 4];
    private readonly SKColor[] colors = new SKColor[Capacity * 4];
    private readonly ushort[] indices = new ushort[Capacity * 6];
    private readonly SKPaint paint = new();
    private SKImage atlas;
    private SKSamplingOptions sampling;
    private int previousCount;
    public int Count { get; private set; }

    public SpriteMesh()
    {
        for (int i = 0, v = 0; i < indices.Length; i += 6, v += 4)
        {
            indices[i] = (ushort)v;
            indices[i + 1] = indices[i + 4] = (ushort)(v + 1);
            indices[i + 2] = indices[i + 3] = (ushort)(v + 2);
            indices[i + 5] = (ushort)(v + 3);
        }
    }

    public void Add(SKRect source, SKColor color, float left, float top, float right, float bottom)
    {
        var i = Count++ * 4;
        positions[i] = new SKPoint(left, top);
        positions[i + 1] = new SKPoint(right, top);
        positions[i + 2] = new SKPoint(left, bottom);
        positions[i + 3] = new SKPoint(right, bottom);
        texture[i] = new SKPoint(source.Left, source.Top);
        texture[i + 1] = new SKPoint(source.Right, source.Top);
        texture[i + 2] = new SKPoint(source.Left, source.Bottom);
        texture[i + 3] = new SKPoint(source.Right, source.Bottom);
        colors[i] = colors[i + 1] = colors[i + 2] = colors[i + 3] = color;
    }

    public void Draw(SKCanvas canvas, SKImage image, SKSamplingOptions options, bool additive)
    {
        if (atlas != image || sampling != options)
        {
            using var shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, options);
            paint.Shader = shader;
            atlas = image;
            sampling = options;
        }
        paint.BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
        // SkiaSharp consumes the entire array. Collapse the stale triangles in a partial batch.
        if (previousCount > Count)
            Array.Clear(positions, Count * 4, (previousCount - Count) * 4);
        previousCount = Count;
        Count = 0;
        canvas.DrawVertices(SKVertexMode.Triangles, positions, texture, colors, SKBlendMode.Modulate, indices, paint);
    }

    public void Dispose() => paint.Dispose();
}
