using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.OpenGL;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

internal sealed class PlaybackStatistics(Task<GraphicsStatus> graphicsStatus = null)
{
    private TimeSpan? start;
    private int frames;
    private long totalUpdateTicks;
    private long totalDrawTicks;

    internal readonly record struct Averages(double Fps, double FrameMs, double UpdateMs, double DrawMs);

    // Avalonia maps the WebGL context's major version to its GLES profile.
    internal static string BrowserBackendName(GRBackend? backend, GlVersion? version) => backend switch
    {
        null => "Software 2D",
        GRBackend.OpenGL => version switch
        {
            { Type: GlProfileType.OpenGLES, Major: 3 } => "WebGL 2",
            { Type: GlProfileType.OpenGLES, Major: 2 } => "WebGL 1",
            _ => "WebGL"
        },
        _ => backend.ToString()
    };

    internal string BackendName(GRBackend? skiaBackend)
    {
        // Skia reports OpenGL for both ANGLE and WGL. Use the same observed
        // backend as the home page, without ever waiting on the render thread.
        if (graphicsStatus?.IsCompletedSuccessfully == true &&
            graphicsStatus.Result.Api is { Length: > 0 } api && api != "Unknown")
            return api;
        return skiaBackend?.ToString() ?? "CPU";
    }

    public Averages? RecordFrame(TimeSpan now, long updateTicks, long drawTicks)
    {
        // The first frame establishes the start of the first complete interval.
        if (start == null)
        {
            start = now;
            return null;
        }

        frames++;
        totalUpdateTicks += updateTicks;
        totalDrawTicks += drawTicks;
        var elapsed = now - start.Value;
        if (elapsed < TimeSpan.FromMilliseconds(500))
            return null;

        // Convert raw Stopwatch ticks only when publishing the sample.
        var scale = 1000d / Stopwatch.Frequency / frames;
        var averages = new Averages(frames / elapsed.TotalSeconds, elapsed.TotalMilliseconds / frames,
            totalUpdateTicks * scale, totalDrawTicks * scale);
        start = now;
        frames = 0;
        totalUpdateTicks = totalDrawTicks = 0;
        return averages;
    }
}
