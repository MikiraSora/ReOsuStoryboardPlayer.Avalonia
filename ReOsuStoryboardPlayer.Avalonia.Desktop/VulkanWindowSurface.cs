using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Vulkan;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

// Win32 exposes the HWND as the first render surface. Keep its native handle,
// scaling and size live, supplying a custom target only to the Vulkan backend.
internal sealed class VulkanWindowSurface(INativePlatformHandleSurface native, VulkanPresentation presentation)
    : INativePlatformHandleSurface, IVulkanRenderTargetPlatformSurface
{
    public IntPtr Handle => native.Handle;
    public string HandleDescriptor => native.HandleDescriptor;
    public double Scaling => native.Scaling;
    public PixelSize Size => native.Size;

    internal static void Install(Window window, VulkanPresentation presentation)
    {
        try
        {
            var impl = window?.PlatformImpl;
            if (impl?.GetType().FullName != "Avalonia.Win32.WindowImpl" ||
                impl.Handle is not INativePlatformHandleSurface { HandleDescriptor: "HWND" } handle)
                return;
            SetHandle(impl, new VulkanWindowSurface(handle, presentation));
        }
        catch (Exception ex) when (ex is MissingMemberException or TypeLoadException)
        {
            presentation.DirectError = $"Direct Vulkan rendering unavailable. {ex.Message}";
        }
    }

    // Avalonia 12.2 has no public per-window surface registration on Win32.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Handle")]
    private static extern void SetHandle(
        [UnsafeAccessorType("Avalonia.Win32.WindowImpl, Avalonia.Win32")] object impl, IPlatformHandle handle);

    public IVulkanRenderTarget CreateRenderTarget(IVulkanPlatformGraphicsContext context)
    {
        if (presentation.DirectError == null)
        {
            try
            {
                var target = VulkanWindowTarget.Create(context, native, presentation);
                presentation.Direct = true;
                return target;
            }
            catch (Exception ex) when (ex is not RenderTargetNotReadyException)
            {
                presentation.DirectError = $"Using the standard Vulkan surface. {ex.Message}";
            }
        }
        presentation.Direct = false;
        // The standard target must establish its own mode-switch support.
        presentation.CanSwitch = false;
        return context.CreateRenderTarget([native]);
    }
}
