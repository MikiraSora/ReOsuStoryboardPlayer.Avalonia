using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.OpenGL;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using SkiaSharp;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class PlaybackStatisticsTests
{
    [Fact]
    public void BrowserOverlayReportsOnlyTheObservedWebGlVersion()
    {
        Assert.Equal("WebGL 2", PlaybackStatistics.BrowserBackendName(GRBackend.OpenGL, new GlVersion(GlProfileType.OpenGLES, 3, 0)));
        Assert.Equal("WebGL 1", PlaybackStatistics.BrowserBackendName(GRBackend.OpenGL, new GlVersion(GlProfileType.OpenGLES, 2, 0)));
        Assert.Equal("WebGL", PlaybackStatistics.BrowserBackendName(GRBackend.OpenGL, null));
        Assert.Equal("WebGL", PlaybackStatistics.BrowserBackendName(GRBackend.OpenGL, new GlVersion(GlProfileType.OpenGL, 3, 0)));
        Assert.Equal("Software 2D", PlaybackStatistics.BrowserBackendName(null, null));
    }

    [Theory]
    [InlineData("ANGLE (Direct3D 11)", null)]
    [InlineData("OpenGL (WGL)", "Vulkan could not initialize.")]
    public void OverlayUsesActualWindowsApiEvenWhenSkiaReportsOpenGL(string api, string startupError)
    {
        var status = new TaskCompletionSource<GraphicsStatus>();
        var stats = new PlaybackStatistics(status.Task);
        Assert.Equal("OpenGL", stats.BackendName(GRBackend.OpenGL));

        status.SetResult(new GraphicsStatus(api, "GPU", startupError, null));
        Assert.Equal(api, stats.BackendName(GRBackend.OpenGL));
    }

    [Fact]
    public void OverlayKeepsSkiaAndCpuLabelsWithoutPlatformStatus()
    {
        var stats = new PlaybackStatistics();
        Assert.Equal("Vulkan", stats.BackendName(GRBackend.Vulkan));
        Assert.Equal("CPU", stats.BackendName(null));
    }

    [Fact]
    public void UsesElapsedFrameIntervalsAndAveragesCpuTimingsSeparately()
    {
        var stats = new PlaybackStatistics();
        Assert.Null(stats.RecordFrame(TimeSpan.Zero, 99, 99));
        Assert.Null(stats.RecordFrame(TimeSpan.FromMilliseconds(200), 10, 20));
        var result = stats.RecordFrame(TimeSpan.FromMilliseconds(500), 30, 60);

        Assert.NotNull(result);
        Assert.Equal(4, result.Value.Fps);
        Assert.Equal(250, result.Value.FrameMs);
        Assert.Equal(20_000d / Stopwatch.Frequency, result.Value.UpdateMs, 12);
        Assert.Equal(40_000d / Stopwatch.Frequency, result.Value.DrawMs, 12);
        var next = stats.RecordFrame(TimeSpan.FromMilliseconds(1500), 0, 0);
        Assert.Equal(new PlaybackStatistics.Averages(1, 1000, 0, 0), next);
    }

    [Fact]
    public void SupportsSubMillisecondFrameTimes()
    {
        var stats = new PlaybackStatistics();
        for (var i = 0; i < 2000; i++)
            Assert.Null(stats.RecordFrame(TimeSpan.FromTicks(i * 2500), 0, 0));

        var result = stats.RecordFrame(TimeSpan.FromMilliseconds(500), 0, 0);
        Assert.Equal(new PlaybackStatistics.Averages(4000, 0.25, 0, 0), result);
    }
}
