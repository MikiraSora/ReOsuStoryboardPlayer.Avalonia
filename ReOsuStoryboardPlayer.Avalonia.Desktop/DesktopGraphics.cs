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
        var api = Design.IsDesignMode ? GraphicsApi.OpenGL : settings.GraphicsApi;
        var disableVulkan = api is GraphicsApi.Auto or GraphicsApi.Vulkan &&
                            Environment.GetEnvironmentVariable("REOSU_DISABLE_VULKAN") == "1";
        if (disableVulkan)
            apiError = "Vulkan was disabled by REOSU_DISABLE_VULKAN.";
        GraphicsProbe selected = null;
        var order = WindowsGraphicsPolicy.Select(api, disableVulkan, candidate =>
        {
            if (Design.IsDesignMode)
                return true;
            // GPU identifiers are specific to the explicitly selected API.
            var preferred = candidate != api ? null : candidate switch
            {
                GraphicsApi.Vulkan => settings.VulkanGpu,
                GraphicsApi.Angle => settings.AngleGpu,
                _ => null
            };
            var check = GraphicsProbe.Run(candidate, preferred);
            apiError = check.Error ?? apiError;
            devices[candidate] = Task.FromResult(new GraphicsDevices(check.Devices, check.Passed ? null : check.Error));
            if (preferred != null && (!check.Passed || preferred.Id != check.Selected?.Id))
            {
                gpuError = check.Passed
                    ? $"{preferred.Name} is unavailable. Using automatic GPU selection."
                    : $"{preferred.Name} could not be used with {Label(candidate)}.";
                preferred = null;
            }
            if (!check.Passed)
                return false;
            selected = check;
            requested = preferred;
            return true;
        });

        planned = order[0];
        version = selected?.Version;
        if (selected?.Direct == true)
            builder.AfterSetup(app =>
            {
                if (app.Instance?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
                    lifetime.Startup += (_, _) => VulkanWindowSurface.Install(lifetime.MainWindow, Presentation);
            });

        adapters = new GraphicsAdapters(requested, selected?.CanSwitchPresentMode == true ? Presentation : null);
        return Configure(builder, Array.ConvertAll(order, RenderingMode), version, adapters);
    }

    internal static Win32RenderingMode RenderingMode(GraphicsApi api) => api switch
    {
        GraphicsApi.Vulkan => Win32RenderingMode.Vulkan,
        GraphicsApi.Angle => Win32RenderingMode.AngleEgl,
        GraphicsApi.OpenGL => Win32RenderingMode.Wgl,
        _ => Win32RenderingMode.Software
    };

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
            OverlayPopups = true,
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
