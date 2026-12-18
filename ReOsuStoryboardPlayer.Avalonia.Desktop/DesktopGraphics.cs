using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.Skia;
using Avalonia.Vulkan;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

internal sealed class DesktopGraphics : IGraphicsService
{
    private readonly Dictionary<GraphicsApi, Task<GraphicsDevices>> devices = new();
    private readonly TaskCompletionSource<GraphicsStatus> status = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private GraphicsAdapters adapters;
    private GraphicsApi planned;
    private GraphicsAdapter requested;
    private Version version;
    private string apiError;
    private string gpuError;
    internal VulkanPresentation Presentation { get; } = new();

    internal AppBuilder Configure(AppBuilder builder, StoryboardPlayerSetting settings)
    {
        var api = settings.GraphicsApi;
        GraphicsApi? rejected = null;
        bool canSwitchPresentMode = false;
        var preferred = api switch
        {
            GraphicsApi.Vulkan => settings.VulkanGpu,
            GraphicsApi.Angle => settings.AngleGpu,
            _ => null
        };
        if (Design.IsDesignMode)
            api = GraphicsApi.OpenGL;
        else if (api is GraphicsApi.Auto or GraphicsApi.Vulkan &&
                 Environment.GetEnvironmentVariable("REOSU_DISABLE_VULKAN") == "1")
        {
            apiError = "Vulkan was disabled by REOSU_DISABLE_VULKAN.";
            api = GraphicsApi.OpenGL;
            preferred = null;
        }
        else if (api != GraphicsApi.Software)
        {
            if (api == GraphicsApi.Auto)
                api = GraphicsApi.Vulkan;
            var check = GraphicsProbe.Run(api, preferred);
            canSwitchPresentMode = check.Passed && check.CanSwitchPresentMode;
            if (check.Passed && check.Direct)
                builder.AfterSetup(app =>
                {
                    if (app.Instance?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
                        lifetime.Startup += (_, _) => VulkanWindowSurface.Install(lifetime.MainWindow, Presentation);
                });
            version = check.Version;
            apiError = check.Error;
            // Do not start a second test when the home page opens after a crash or timeout.
            devices[api] = Task.FromResult(new GraphicsDevices(check.Devices));
            if (preferred != null && (!check.Passed || preferred.Id != check.Selected?.Id))
            {
                gpuError = check.Passed
                    ? $"{preferred.Name} is unavailable. Using automatic GPU selection."
                    : $"{preferred.Name} could not be used with {Label(api)}.";
                preferred = null;
            }
            if (!check.Passed)
            {
                rejected = api;
                api = api == GraphicsApi.OpenGL ? GraphicsApi.Angle : GraphicsApi.OpenGL;
            }
        }

        planned = api;
        requested = preferred;
        adapters = new GraphicsAdapters(preferred, canSwitchPresentMode ? Presentation : null);
        Win32RenderingMode[] modes = api switch
        {
            GraphicsApi.Vulkan => [Win32RenderingMode.Vulkan, Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            GraphicsApi.Angle when rejected == GraphicsApi.OpenGL => [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            GraphicsApi.Angle => [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software],
            GraphicsApi.OpenGL when rejected == GraphicsApi.Angle => [Win32RenderingMode.Wgl, Win32RenderingMode.Software],
            GraphicsApi.OpenGL => [Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            _ => [Win32RenderingMode.Software]
        };
        return Configure(builder, modes, version, adapters);
    }

    internal static AppBuilder Configure(AppBuilder builder, Win32RenderingMode[] modes, Version version,
        GraphicsAdapters adapters)
    {
        if (version != null)
        {
            var options = new VulkanOptions
            {
                VulkanInstanceCreationOptions = { VulkanVersion = version },
                VulkanDeviceCreationOptions = { PreferDiscreteGpu = true }
            };
            if (adapters.NeedsCustomResolver)
                options.VulkanInstanceCreationOptions.CustomGetProcAddressDelegate = adapters.GetProcAddress;
            builder.With(options);
        }
        var win32 = new Win32PlatformOptions
        {
            RenderingMode = modes,
            // WinUI composition drives the whole render loop from DWM commits.
            // Use a window surface so ANGLE honors EGL's swap interval, including on fallback.
            CompositionMode = [Win32CompositionMode.RedirectionSurface]
        };
        if (modes[0] == Win32RenderingMode.AngleEgl)
            win32.GraphicsAdapterSelectionCallback = adapters.SelectAngle;
        return builder.UseWin32().With(win32)
            .UseHarfBuzz()
            .UseSkia()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = StoryboardLoader.GpuCacheHeadroomBytes,
                UseOpacitySaveLayer = false,
                UseStencilBuffers = false
            });
    }

    public Task<GraphicsDevices> GetDevices(GraphicsApi api)
    {
        if (!devices.TryGetValue(api, out var result))
        {
            result = Task.Run(() =>
            {
                if (api == GraphicsApi.Vulkan && Environment.GetEnvironmentVariable("REOSU_DISABLE_VULKAN") == "1")
                    return new GraphicsDevices([], "Vulkan was disabled by REOSU_DISABLE_VULKAN.");
                var check = GraphicsProbe.Run(api, null);
                return new GraphicsDevices(check.Devices, check.Passed ? null : check.Error);
            });
            devices.Add(api, result);
        }
        return result;
    }

    public Task<GraphicsStatus> GetStatus() => status.Task;

    // Win32 may fall back again in the main process. Read its actual Skia context once.
    internal void Observe(IRenderManager renderer)
    {
        renderer.InvokeInRender(context =>
        {
            try
            {
                var (api, gpu, id) = ReadBackend(context);
                if (api != planned)
                    apiError = $"{Label(planned)} could not initialize. Using {Label(api)}.";
                if (requested != null && requested.Id != id)
                    gpuError = $"{requested.Name} was not available at startup. Using {gpu}.";
                var name = api == GraphicsApi.Vulkan ? $"Vulkan {version?.ToString(2)}" : Label(api);
                status.TrySetResult(new GraphicsStatus(name, gpu, apiError ?? Presentation.DirectError, gpuError));
            }
            catch (Exception e)
            {
                status.TrySetResult(new GraphicsStatus("Unknown", "Unknown", apiError ?? e.Message, gpuError));
            }
        });
    }

    private (GraphicsApi, string, string) ReadBackend(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
            throw new InvalidOperationException("Skia did not expose a graphics context.");
        using var lease = feature.Lease();
        using var platform = lease.TryLeasePlatformGraphicsApi();
        if (platform?.Context is IVulkanPlatformGraphicsContext vk)
        {
            var adapter = GraphicsAdapters.Describe(vk.Device.PhysicalDeviceHandle);
            return (GraphicsApi.Vulkan, adapter.Name, adapter.Id);
        }
        if (platform?.Context is IGlContext gl)
        {
            var angle = gl.Version.Type == GlProfileType.OpenGLES;
            return (angle ? GraphicsApi.Angle : GraphicsApi.OpenGL,
                (angle ? adapters.Selected?.Name : null) ?? gl.GlInterface.Renderer ?? "System default", angle ? adapters.Selected?.Id : null);
        }
        if (lease.GrContext == null)
            return (GraphicsApi.Software, "CPU", null);
        return (lease.GrContext.Backend == GRBackend.Vulkan ? GraphicsApi.Vulkan : GraphicsApi.OpenGL, "System default", null);
    }

    internal static string Label(GraphicsApi api) => api switch
    {
        GraphicsApi.OpenGL => "OpenGL (WGL)",
        GraphicsApi.Angle => "ANGLE (Direct3D 11)",
        GraphicsApi.Software => "Software (CPU)",
        _ => api.ToString()
    };

    internal static bool TryRunProbe(string[] args, out int exitCode) => GraphicsProbe.TryRun(args, out exitCode);
}
