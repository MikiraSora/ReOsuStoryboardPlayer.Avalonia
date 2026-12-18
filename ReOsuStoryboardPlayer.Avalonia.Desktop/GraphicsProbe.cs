using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.Vulkan;
using ReOsuStoryboardPlayer.Avalonia.Models;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

internal sealed record ProbeReport(GraphicsAdapter[] Devices, GraphicsAdapter Selected, string Error,
    bool CanSwitchPresentMode = false, bool Direct = false);

[JsonSerializable(typeof(ProbeReport))]
[JsonSerializable(typeof(GraphicsAdapter))]
internal partial class ProbeJson : JsonSerializerContext;

// A native crash after device creation cannot be caught by Avalonia's rendering mode list.
// Probe in a separate process and return device details only via its redirected output.
internal sealed partial class GraphicsProbe
{
    private const int TimeoutMs = 4000;
    private const string Argument = "--probe-graphics";
    private const string Prefix = "REOSU_GRAPHICS ";
    internal bool Passed { get; private set; }
    internal Version Version { get; private set; }
    internal GraphicsAdapter[] Devices { get; private set; } = [];
    internal GraphicsAdapter Selected { get; private set; }
    internal bool CanSwitchPresentMode { get; private set; }
    internal bool Direct { get; private set; }
    internal string Error { get; private set; }

    internal static GraphicsProbe Run(GraphicsApi api, GraphicsAdapter preferred)
    {
        var probe = new GraphicsProbe();
        var timer = Stopwatch.StartNew();
        try
        {
            if (api == GraphicsApi.Vulkan)
            {
                probe.Version = VulkanProbe.SelectVersion(ceiling => probe.Attempt(api, preferred, ceiling, timer));
                probe.Passed = probe.Version != null;
            }
            else
                probe.Passed = probe.Attempt(api, preferred, 0, timer) == 0;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException
                                  or IOException or JsonException)
        {
            probe.Error = e.Message;
        }
        if (probe.Error != null)
            probe.Error = $"{DesktopGraphics.Label(api)} — {probe.Error}";
        return probe;
    }

    private int Attempt(GraphicsApi api, GraphicsAdapter preferred, int ceiling, Stopwatch timer)
    {
        if (timer.ElapsedMilliseconds >= TimeoutMs)
            return Fail("Startup test timed out after 4 seconds.");
        var start = Program.CreateStartInfo();
        start.RedirectStandardOutput = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(api.ToString());
        start.ArgumentList.Add(ceiling.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(JsonSerializer.Serialize(preferred, ProbeJson.Default.GraphicsAdapter));
        using var child = Process.Start(start);
        if (child == null)
            return Fail("Cannot start the graphics test.");
        var output = child.StandardOutput.ReadToEndAsync();
        if (!child.WaitForExit((int)Math.Max(0, TimeoutMs - timer.ElapsedMilliseconds)))
        {
            child.Kill();
            return Fail("Startup test timed out after 4 seconds.");
        }
        var code = child.ExitCode;
        if (output.Wait((int)Math.Max(0, TimeoutMs - timer.ElapsedMilliseconds)))
        {
            var line = output.Result.Split('\n').LastOrDefault(s => s.StartsWith(Prefix, StringComparison.Ordinal));
            if (line != null)
            {
                var report = JsonSerializer.Deserialize(line[Prefix.Length..], ProbeJson.Default.ProbeReport);
                Devices = report.Devices;
                Selected = report.Selected;
                CanSwitchPresentMode = report.CanSwitchPresentMode;
                Direct = report.Direct;
                // Keep the last rejection visible after a successful lower-version retry.
                Error = report.Error ?? Error;
                return code;
            }
        }
        return Fail($"Graphics test exited without a result (0x{code:X8}).");
    }

    private int Fail(string message)
    {
        Error = message;
        return VulkanProbe.Failed;
    }

    internal static bool TryRun(string[] args, out int code)
    {
        code = VulkanProbe.Failed;
        if (args is ["--probe-vulkan"] or ["--probe-vulkan", _])
        {
            var limit = VulkanProbe.MaxMinor;
            if (args.Length == 2 && (!int.TryParse(args[1], out limit) || limit is < 1 or > VulkanProbe.MaxMinor))
                return true;
            code = Test(GraphicsApi.Vulkan, limit, null, out _);
            if (args.Length == 1)
                code = VulkanProbe.Succeeded(code) ? 0 : 1;
            return true;
        }
        if (args is not [Argument, var backend, var value, var gpu])
            return false;
        if (!Enum.TryParse<GraphicsApi>(backend, out var api) ||
            api is not (GraphicsApi.Vulkan or GraphicsApi.OpenGL or GraphicsApi.Angle) ||
            !int.TryParse(value, out var ceiling) || ceiling is < 0 or > VulkanProbe.MaxMinor)
            return true;
        GraphicsAdapter preferred;
        try { preferred = JsonSerializer.Deserialize(gpu, ProbeJson.Default.GraphicsAdapter); }
        catch (JsonException) { return true; }
        code = Test(api, ceiling, preferred, out var report);
        Console.WriteLine(Prefix + JsonSerializer.Serialize(report, ProbeJson.Default.ProbeReport));
        return true;
    }

    [LibraryImport("vulkan-1.dll", EntryPoint = "vkEnumerateInstanceVersion")]
    private static partial int EnumerateInstanceVersion(out uint apiVersion);

    private static int Test(GraphicsApi api, int ceiling, GraphicsAdapter preferred, out ProbeReport report)
    {
        SetErrorMode(0x0001 | 0x0002);
        var presentation = api == GraphicsApi.Vulkan ? new VulkanPresentation { ManualPlayback = true } : null;
        var adapters = new GraphicsAdapters(preferred, presentation);
        var failure = VulkanProbe.Failed;
        var log = new ProbeLog();
        Logger.Sink = log;
        Version version = null;
        try
        {
            var mode = api switch
            {
                GraphicsApi.Vulkan => Win32RenderingMode.Vulkan,
                GraphicsApi.Angle => Win32RenderingMode.AngleEgl,
                _ => Win32RenderingMode.Wgl
            };
            if (api == GraphicsApi.Vulkan)
            {
                if (EnumerateInstanceVersion(out var supported) != 0)
                    throw new InvalidOperationException("The Vulkan loader did not report a version.");
                var minor = VulkanProbe.ChooseMinor(supported, ceiling);
                if (minor == 0)
                    throw new InvalidOperationException("Skia requires Vulkan 1.1 or later.");
                version = new Version(1, minor, 0);
                failure = VulkanProbe.SetupFailed(minor);
            }
            DesktopGraphics.Configure(AppBuilder.Configure<Application>(), [mode], version, adapters)
                .SetupWithoutStarting();
            failure = VulkanProbe.Failed;
            var window = new Window
            {
                Width = 96, Height = 96, Position = new PixelPoint(-16000, -16000),
                WindowDecorations = WindowDecorations.None, ShowActivated = false, ShowInTaskbar = false
            };
            if (presentation != null && Environment.GetEnvironmentVariable("REOSU_DISABLE_DIRECT_VULKAN") != "1")
                VulkanWindowSurface.Install(window, presentation);
            window.Show();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var handler = new ProbeVisual(timeout, api, adapters);
            var compositor = ElementComposition.GetElementVisual(window).Compositor;
            var visual = compositor.CreateCustomVisual(handler);
            visual.Size = new Vector(96, 96);
            ElementComposition.SetElementChildVisual(window, visual);
            Dispatcher.UIThread.MainLoop(timeout.Token);
            window.Close();
            if (!handler.Ready)
                throw new InvalidOperationException("The test window could not complete the rendering probe.");
            var warning = presentation?.ImmediateError is { } error
                ? $"Immediate presentation failed ({error}). Using FIFO at the display refresh rate." : null;
            report = new(adapters.Devices, adapters.Selected, warning ?? presentation?.DirectError,
                presentation?.CanSwitch == true, presentation?.Direct == true);
            return version == null ? 0 : VulkanProbe.Success(version.Minor);
        }
        catch (Exception e)
        {
            var reason = log.LastError ?? e.Message;
            report = new(adapters.Devices, adapters.Selected,
                version == null ? reason : $"Version {version.ToString(2)} failed. {reason}");
            return failure;
        }
    }

    private sealed class ProbeLog : ILogSink
    {
        internal string LastError { get; private set; }
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;
        public void Log(LogEventLevel level, string area, object source, string messageTemplate)
            => LastError = messageTemplate;
        public void Log(LogEventLevel level, string area, object source, string messageTemplate, params object[] propertyValues)
            => LastError = propertyValues.OfType<Exception>().LastOrDefault()?.Message ??
                (propertyValues.Length == 0 ? messageTemplate : propertyValues[^1]?.ToString());
    }

    private sealed class ProbeVisual(CancellationTokenSource done, GraphicsApi api, GraphicsAdapters adapters)
        : CompositionCustomVisualHandler
    {
        private int frames;
        public bool Ready { get; private set; }
        public override void OnAnimationFrameUpdate() => Invalidate();
        public override void OnRender(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                return;
            using var lease = feature.Lease();
            if (lease.SkSurface?.Context?.Backend != (api == GraphicsApi.Vulkan ? GRBackend.Vulkan : GRBackend.OpenGL))
                return;
            lease.SkCanvas.Clear(SKColors.Black);
            var required = api == GraphicsApi.Vulkan ? 4 : 2;
            if (++frames < required)
                RegisterForNextAnimationFrameUpdate();
            else if (frames == required)
            {
                if (api == GraphicsApi.Vulkan)
                {
                    using var platform = lease.TryLeasePlatformGraphicsApi();
                    if (platform?.Context is IVulkanPlatformGraphicsContext vk)
                        adapters.ReadVulkan(vk);
                }
                Ready = true;
                Dispatcher.UIThread.Post(done.Cancel);
            }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);
}
