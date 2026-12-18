using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.Vulkan;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

internal static partial class DesktopGraphics
{
    internal const string ProbeArgument = "--probe-vulkan";

    internal static AppBuilder Configure(AppBuilder builder)
    {
        Win32RenderingMode[] fallback = [Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software];
        var tryVulkan = !Design.IsDesignMode && Environment.GetEnvironmentVariable("REOSU_DISABLE_VULKAN") != "1"
                        && CheckVulkan();
        return Configure(builder, tryVulkan ? [Win32RenderingMode.Vulkan, .. fallback] : fallback);
    }

    private static AppBuilder Configure(AppBuilder builder, Win32RenderingMode[] modes)
        => builder.UseWin32()
            .With(new Win32PlatformOptions { RenderingMode = modes, UseCompositionSwapChain = true })
            .With(new VulkanOptions { VulkanDeviceCreationOptions = { PreferDiscreteGpu = true } })
            .UseHarfBuzz()
            .UseSkia()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = StoryboardLoader.GpuCacheHeadroomBytes,
                UseOpacitySaveLayer = false,
                UseStencilBuffers = false
            });

    // Some drivers pass device creation and then crash inside the first swapchain draw.
    // Avalonia's rendering mode list can handle initialization errors but cannot catch a native crash.
    private static bool CheckVulkan()
    {
        if (Environment.ProcessPath is not { } exe)
            return false;

        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add(ProbeArgument);
            using var probe = Process.Start(start);
            if (probe == null)
                return false;
            if (probe.WaitForExit(4000))
            {
                if (probe.ExitCode == 0)
                    return true;
                Trace.TraceWarning($"Vulkan probe exited with code 0x{probe.ExitCode:X8}.");
            }
            else
            {
                probe.Kill();
                Trace.TraceWarning("Vulkan probe timed out.");
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Trace.TraceWarning($"Vulkan probe failed: {e.Message}");
        }
        return false;
    }

    // Only the probe process initializes this minimal application. Do not load player settings or audio.
    internal static int Probe()
    {
        SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        try
        {
            Configure(AppBuilder.Configure<Application>(), [Win32RenderingMode.Vulkan]).SetupWithoutStarting();
            var window = new Window
            {
                Width = 96, Height = 96, Position = new PixelPoint(-16000, -16000),
                WindowDecorations = WindowDecorations.None, ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var handler = new ProbeVisual(timeout);
            var compositor = ElementComposition.GetElementVisual(window).Compositor;
            var visual = compositor.CreateCustomVisual(handler);
            visual.Size = new Vector(96, 96);
            ElementComposition.SetElementChildVisual(window, visual);
            Dispatcher.UIThread.MainLoop(timeout.Token);
            window.Close();
            return handler.Ready ? 0 : 1;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Vulkan initialization failed: {e.Message}");
            return 1;
        }
    }

    private sealed class ProbeVisual(CancellationTokenSource done) : CompositionCustomVisualHandler
    {
        private int frames;
        public bool Ready { get; private set; }

        public override void OnAnimationFrameUpdate() => Invalidate();

        public override void OnRender(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                return;
            using var lease = feature.Lease();
            if (lease.SkSurface?.Context?.Backend != GRBackend.Vulkan)
                return;
            lease.SkCanvas.Clear(SKColors.Black);
            // A second draw exercises the swapchain after the first presentation.
            if (++frames == 1)
                RegisterForNextAnimationFrameUpdate();
            else if (frames == 2)
            {
                Ready = true;
                Dispatcher.UIThread.Post(done.Cancel);
            }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);
}
