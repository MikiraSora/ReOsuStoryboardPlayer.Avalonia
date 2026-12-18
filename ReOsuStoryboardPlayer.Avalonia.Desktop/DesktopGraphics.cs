using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
    private const string ProbeArgument = "--probe-vulkan";
    private const int ProbeTimeoutMs = 4000;

    internal static AppBuilder Configure(AppBuilder builder)
    {
        Win32RenderingMode[] fallback = [Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software];
        var version = Design.IsDesignMode || Environment.GetEnvironmentVariable("REOSU_DISABLE_VULKAN") == "1"
            ? null : CheckVulkan();
        return Configure(builder, version == null ? fallback : [Win32RenderingMode.Vulkan, .. fallback], version);
    }

    private static AppBuilder Configure(AppBuilder builder, Win32RenderingMode[] modes, Version version)
    {
        if (version != null)
            builder.With(new VulkanOptions
            {
                VulkanInstanceCreationOptions = { VulkanVersion = version },
                VulkanDeviceCreationOptions = { PreferDiscreteGpu = true }
            });
        return builder.UseWin32()
            .With(new Win32PlatformOptions { RenderingMode = modes, UseCompositionSwapChain = true })
            .UseHarfBuzz()
            .UseSkia()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = StoryboardLoader.GpuCacheHeadroomBytes,
                UseOpacitySaveLayer = false,
                UseStencilBuffers = false
            });
    }

    // A native crash can occur after device creation, during Skia setup or the first draw.
    // Avalonia's rendering mode list can handle initialization errors but cannot catch a native crash.
    private static Version CheckVulkan()
    {
        if (Environment.ProcessPath is not { } exe)
            return null;

        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add(ProbeArgument);
            start.ArgumentList.Add(string.Empty);
            var timer = Stopwatch.StartNew();
            return VulkanProbe.SelectVersion(ceiling =>
            {
                if (timer.ElapsedMilliseconds >= ProbeTimeoutMs)
                    return VulkanProbe.Failed;
                start.ArgumentList[^1] = ceiling.ToString(CultureInfo.InvariantCulture);
                using var probe = Process.Start(start);
                if (probe == null)
                    return VulkanProbe.Failed;
                if (probe.WaitForExit((int)Math.Max(0, ProbeTimeoutMs - timer.ElapsedMilliseconds)))
                    return probe.ExitCode;
                probe.Kill();
                Trace.TraceWarning("Vulkan probe timed out.");
                return VulkanProbe.Failed;
            });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Trace.TraceWarning($"Vulkan probe failed: {e.Message}");
        }
        return null;
    }

    [LibraryImport("vulkan-1.dll", EntryPoint = "vkEnumerateInstanceVersion")]
    private static partial int EnumerateInstanceVersion(out uint apiVersion);

    internal static bool TryRunProbe(string[] args, out int exitCode)
    {
        exitCode = VulkanProbe.Failed;
        if (args is [ProbeArgument])
            exitCode = VulkanProbe.Succeeded(Probe(VulkanProbe.MaxMinor)) ? 0 : 1;
        else if (args is [ProbeArgument, var value] && int.TryParse(value, out var ceiling)
                 && ceiling is >= 1 and <= VulkanProbe.MaxMinor)
            exitCode = Probe(ceiling);
        else
            return false;
        return true;
    }

    // Only the probe process initializes this minimal application. Do not load player settings or audio.
    private static int Probe(int ceiling)
    {
        SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        var failure = VulkanProbe.Failed;
        try
        {
            if (EnumerateInstanceVersion(out var api) != 0)
                return VulkanProbe.Failed;
            var minor = VulkanProbe.ChooseMinor(api, ceiling);
            if (minor == 0)
                return VulkanProbe.Failed;
            // Only retry a managed failure during setup. A crash, hang or failed
            // presentation disqualifies Vulkan for this launch.
            failure = VulkanProbe.SetupFailed(minor);
            Configure(AppBuilder.Configure<Application>(), [Win32RenderingMode.Vulkan], new Version(1, minor, 0))
                .SetupWithoutStarting();
            failure = VulkanProbe.Failed;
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
            return handler.Ready ? VulkanProbe.Success(minor) : VulkanProbe.Failed;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Vulkan initialization failed: {e.Message}");
            return failure;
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
