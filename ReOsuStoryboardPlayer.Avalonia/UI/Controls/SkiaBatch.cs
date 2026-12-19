using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

// The public SkiaSharp array overloads always submit the full array. Use the
// count-taking entry points in the same libSkiaSharp for partial batches.
internal static unsafe partial class SkiaBatch
{
    // SkiaSharp 4.159 links the same C entry points into the browser's WASM
    // module. Keep browser software rendering on the public array overloads.
    internal static bool IsSupported(GRBackend? backend) =>
        (OperatingSystem.IsWindows() && Environment.Is64BitProcess) ||
        (OperatingSystem.IsBrowser() && backend == GRBackend.OpenGL);

    internal static void DrawAtlas(SKCanvas canvas, SKImage image, SKRotationScaleMatrix[] transforms,
        SKRect[] sources, SKColor[] colors, int count, SKSamplingOptions sampling, SKPaint paint)
    {
        if ((uint)count > transforms.Length || (uint)count > sources.Length ||
            (colors != null && (uint)count > colors.Length))
            throw new ArgumentOutOfRangeException(nameof(count));

        ObjectDisposedException.ThrowIf(canvas.Handle == 0, canvas);
        ObjectDisposedException.ThrowIf(image.Handle == 0, image);
        ObjectDisposedException.ThrowIf(paint.Handle == 0, paint);
        fixed (SKRotationScaleMatrix* xform = transforms)
        fixed (SKRect* tex = sources)
        fixed (SKColor* tint = colors)
            DrawAtlas(canvas.Handle, image.Handle, xform, tex, tint, count, SKBlendMode.Modulate,
                &sampling, null, paint.Handle);
        GC.KeepAlive(canvas);
        GC.KeepAlive(image);
        GC.KeepAlive(paint);
    }

    internal static void DrawMesh(SKCanvas canvas, SKPoint[] points, SKPoint[] texture,
        SKColor[] colors, ushort[] indices, int count, SKPaint paint)
    {
        if ((uint)count > points.Length / 4 || (uint)count > texture.Length / 4 ||
            (uint)count > colors.Length / 4 || (uint)count > indices.Length / 6)
            throw new ArgumentOutOfRangeException(nameof(count));

        ObjectDisposedException.ThrowIf(canvas.Handle == 0, canvas);
        ObjectDisposedException.ThrowIf(paint.Handle == 0, paint);
        // MakeCopy owns a copy after the fixed block. Release our reference
        // immediately after draw, even if the canvas queues work on the GPU.
        nint vertices;
        fixed (SKPoint* pos = points)
        fixed (SKPoint* uv = texture)
        fixed (SKColor* tint = colors)
        fixed (ushort* ix = indices)
            vertices = MakeCopy(SKVertexMode.Triangles, count * 4, pos, uv, tint, count * 6, ix);
        if (vertices == 0)
            throw new InvalidOperationException("Cannot create Skia vertices.");
        try
        {
            DrawVertices(canvas.Handle, vertices, SKBlendMode.Modulate, paint.Handle);
        }
        finally
        {
            Unref(vertices);
            GC.KeepAlive(canvas);
            GC.KeepAlive(paint);
        }
    }

    // The paint retains the native filter. Reuse the paint on cache misses
    // without allocating and registering a temporary SKColorFilter wrapper.
    internal static void SetModulation(SKPaint paint, SKColor tint)
    {
        ObjectDisposedException.ThrowIf(paint.Handle == 0, paint);
        var filter = CreateFilter((uint)tint, SKBlendMode.Modulate);
        if (filter == 0)
            throw new InvalidOperationException("Cannot create a Skia color filter.");
        try
        {
            SetColorFilter(paint.Handle, filter);
        }
        finally
        {
            UnrefFilter(filter);
            GC.KeepAlive(paint);
        }
    }

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_colorfilter_new_mode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CreateFilter(uint color, SKBlendMode mode);

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_paint_set_colorfilter")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SetColorFilter(nint paint, nint filter);

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_colorfilter_unref")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void UnrefFilter(nint filter);

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_canvas_draw_atlas")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void DrawAtlas(nint canvas, nint image, SKRotationScaleMatrix* transforms,
        SKRect* sources, SKColor* colors, int count, SKBlendMode mode, SKSamplingOptions* sampling, SKRect* cull, nint paint);

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_vertices_make_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MakeCopy(SKVertexMode mode, int vertexCount, SKPoint* positions,
        SKPoint* texture, SKColor* colors, int indexCount, ushort* indices);

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_canvas_draw_vertices")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void DrawVertices(nint canvas, nint vertices, SKBlendMode blend, nint paint);

    [LibraryImport("libSkiaSharp", EntryPoint = "sk_vertices_unref")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void Unref(nint vertices);
}
