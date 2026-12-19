using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Egl;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Avalonia.Vulkan;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Render;

[RegisterTransient<IPlaybackFramePacing>]
internal sealed partial class DesktopPlaybackFramePacing(
    IRenderManager renderManager, VulkanPresentation vulkan, ILogger<DesktopPlaybackFramePacing> logger) : IPlaybackFramePacing
{
    private SleepLoopRenderTimer timer;
    private bool initialized;
    private int originalFps;
    private int appliedFps;
    private bool highResolution;
    private nint deviceContext;
    private int originalInterval;
    private EglDisplay eglDisplay;
    private bool restorePending;

    public void Apply(Compositor compositor, ISkiaSharpApiLease lease, int? frameRateLimit)
    {
        if (!initialized)
        {
            initialized = true;
            timer = FindTimer(compositor);
        }

        restorePending = false;
        using var platform = lease.TryLeasePlatformGraphicsApi();
        if (platform?.Context is IVulkanPlatformGraphicsContext && vulkan.CanSwitch)
        {
            vulkan.ManualPlayback = frameRateLimit != null;
            // FIFO handles synchronization, so avoid waiting twice.
            SetTimer(frameRateLimit ?? 0);
            return;
        }

        if (timer != null && platform?.Context is EglContext egl && egl.IsCurrent)
        {
            var display = egl.Display;
            var sync = frameRateLimit == null;
            if (display.EglInterface.SwapInterval(display.Handle, sync ? 1 : 0))
            {
                eglDisplay = sync ? null : display;
                // The EGL swap already waits for vblank. A second wait in the
                // render timer can drop synchronized playback to half refresh.
                SetTimer(frameRateLimit ?? 0);
                return;
            }
        }

        if (frameRateLimit == null)
        {
            Restore();
            // With coarse waits a 120 Hz tick can take ~16 ms and miss every
            // other vblank. Keep the display timer as a fallback for drivers
            // that override WGL swap control in their control panel.
            if (timer != null && platform?.Context is IGlContext { Version.Type: GlProfileType.OpenGL })
                SetHighResolution(true);
            return;
        }

        SetTimer(frameRateLimit.Value);
        // WGL also waits in SwapBuffers, independently of Avalonia's timer.
        var dc = wglGetCurrentDC();
        if (dc != deviceContext)
        {
            deviceContext = dc;
            originalInterval = dc == 0 ? 0 : DisableSwapInterval();
        }
    }

    private void SetTimer(int frameRateLimit)
    {
        if (timer != null)
        {
            // Win32 can update the timer when the monitor configuration changes.
            var current = GetDesiredFps(timer);
            if (current != appliedFps)
                originalFps = current;
            // Zero-duration ticks for unlimited playback. For a positive cap, wake
            // ahead of the deadline so timer rounding doesn't halve the frame rate.
            var desired = frameRateLimit is 0 or >= 1000
                ? int.MaxValue : Math.Max(originalFps, frameRateLimit * 2);
            if (desired != appliedFps)
            {
                // SleepLoopRenderTimer only sleeps for intervals longer than 1 ms.
                SetHighResolution(desired < 1000);
                appliedFps = desired;
            }
            if (desired != current)
                SetDesiredFps(timer, desired);
        }
    }

    public void Restore()
    {
        vulkan.ManualPlayback = false;
        // Synchronized WGL also requests precision without changing DesiredFps.
        SetHighResolution(false);
        if (appliedFps != 0)
        {
            if (originalFps != appliedFps && GetDesiredFps(timer) == appliedFps)
                SetDesiredFps(timer, originalFps);
            appliedFps = 0;
        }

        if (eglDisplay == null && (deviceContext == 0 || originalInterval == 0))
            return;

        if (eglDisplay != null && eglDisplay.EglInterface.GetCurrentDisplay() == eglDisplay.Handle)
        {
            eglDisplay.EglInterface.SwapInterval(eglDisplay.Handle, 1);
            eglDisplay = null;
            restorePending = false;
        }
        else if (deviceContext != 0 && wglGetCurrentDC() == deviceContext)
        {
            SetSwapInterval(originalInterval);
            deviceContext = 0;
            restorePending = false;
        }
        else if (!restorePending)
        {
            // The visual may have been hidden or detached outside a GL drawing session.
            restorePending = true;
            renderManager.InvokeInRender(_ =>
            {
                if (restorePending)
                    Restore();
            });
        }
    }

    private void SetHighResolution(bool enabled)
    {
        if (highResolution == enabled)
            return;
        if (enabled)
            highResolution = timeBeginPeriod(1) == 0;
        else
        {
            timeEndPeriod(1);
            highResolution = false;
        }
    }

    private SleepLoopRenderTimer FindTimer(Compositor compositor)
    {
        try
        {
            var loop = GetLoop(compositor);
            if (loop.GetType().FullName == "Avalonia.Rendering.DefaultRenderLoop" &&
                GetTimer(loop) is SleepLoopRenderTimer sleepTimer)
            {
                // Check both accessors before changing presentation state.
                SetDesiredFps(sleepTimer, GetDesiredFps(sleepTimer));
                return sleepTimer;
            }
        }
        catch (Exception ex) when (ex is MissingMemberException or TypeLoadException)
        {
            logger.LogWarning(ex, "Could not access the Avalonia Win32 render timer");
        }
        return null;
    }

    // Avalonia 12.2 creates this timer inside Win32Platform.Initialize and exposes
    // no public per-window rate control. Keep the version-specific access here.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Loop")]
    private static extern IRenderLoop GetLoop(Compositor compositor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Timer")]
    private static extern IRenderTimer GetTimer(
        [UnsafeAccessorType("Avalonia.Rendering.DefaultRenderLoop, Avalonia.Base")] object loop);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_DesiredFps")]
    private static extern int GetDesiredFps(SleepLoopRenderTimer timer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DesiredFps")]
    private static extern void SetDesiredFps(SleepLoopRenderTimer timer, int fps);

    [LibraryImport("winmm.dll")]
    private static partial uint timeBeginPeriod(uint period);

    [LibraryImport("winmm.dll")]
    private static partial uint timeEndPeriod(uint period);

    [LibraryImport("opengl32.dll")]
    private static partial nint wglGetCurrentDC();

    [LibraryImport("opengl32.dll", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint wglGetProcAddress(string name);

    private static unsafe int DisableSwapInterval()
    {
        var address = wglGetProcAddress("wglGetSwapIntervalEXT");
        if (address is >= -1 and <= 3)
            return 0;
        var get = (delegate* unmanaged[Stdcall]<int>)address;
        var interval = get();
        return interval != 0 && SetSwapInterval(0) ? interval : 0;
    }

    private static unsafe bool SetSwapInterval(int interval)
    {
        var address = wglGetProcAddress("wglSwapIntervalEXT");
        if (address is >= -1 and <= 3)
            return false;
        var set = (delegate* unmanaged[Stdcall]<int, int>)address;
        return set(interval) != 0;
    }
}
