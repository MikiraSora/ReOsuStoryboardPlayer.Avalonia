using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Render;

[RegisterTransient<IPlaybackFramePacing>]
internal sealed partial class DesktopPlaybackFramePacing(
    IRenderManager renderManager, ILogger<DesktopPlaybackFramePacing> logger) : IPlaybackFramePacing
{
    private SleepLoopRenderTimer timer;
    private bool initialized;
    private int originalFps;
    private int appliedFps;
    private bool highResolution;
    private nint deviceContext;
    private int originalInterval;
    private bool restorePending;

    public void Apply(Compositor compositor, int frameRateLimit)
    {
        if (!initialized)
        {
            initialized = true;
            timer = FindTimer(compositor);
        }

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

        // WGL also waits in SwapBuffers, independently of Avalonia's timer.
        restorePending = false;
        var dc = wglGetCurrentDC();
        if (dc != deviceContext)
        {
            deviceContext = dc;
            originalInterval = dc == 0 ? 0 : DisableSwapInterval();
        }
    }

    public void Restore()
    {
        if (appliedFps != 0)
        {
            if (originalFps != appliedFps && GetDesiredFps(timer) == appliedFps)
                SetDesiredFps(timer, originalFps);
            SetHighResolution(false);
            appliedFps = 0;
        }

        if (deviceContext == 0 || originalInterval == 0)
            return;

        if (wglGetCurrentDC() == deviceContext)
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
