using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Vortice.Vulkan;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

// Avalonia 12.2 chooses Mailbox, then FIFO, even when Immediate is supported.
// Only install the callbacks in the player if the separate window probe found
// FIFO + Immediate without Mailbox. All swapchain work runs on the compositor.
internal sealed unsafe partial class VulkanPresentation
{
    private readonly GetModes getModes;
    private readonly GetDeviceProc getDeviceProc;
    private readonly CreateSwapchain create;
    private readonly DestroySwapchain destroy;
    private readonly AcquireImage acquire;
    private readonly Dictionary<ulong, bool> immediateBySwapchain = new();
    private ulong switchableSurface;
    private ulong checkedSwapchain;

    internal bool CanSwitch { get; set; }
    internal bool Direct { get; set; }
    internal string DirectError { get; set; }
    internal VkResult? ImmediateError { get; private set; }
    internal bool ManualPlayback
    {
        get;
        set
        {
            if (field != value)
                checkedSwapchain = 0;
            field = value;
        }
    }

    internal VulkanPresentation()
    {
        getModes = QueryModes;
        getDeviceProc = ResolveDevice;
        create = Create;
        destroy = Destroy;
        acquire = Acquire;
    }

    internal nint Resolve(string name, nint address) => name switch
    {
        "vkGetPhysicalDeviceSurfacePresentModesKHR" => Marshal.GetFunctionPointerForDelegate(getModes),
        "vkGetDeviceProcAddr" => Marshal.GetFunctionPointerForDelegate(getDeviceProc),
        _ => address
    };

    private nint ResolveDevice(nint device, byte* name)
    {
        var address = GetDeviceProcAddr(device, name);
        if (address == 0)
            return 0;
        var symbol = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        if (symbol.SequenceEqual("vkCreateSwapchainKHR"u8))
            return Marshal.GetFunctionPointerForDelegate(create);
        if (symbol.SequenceEqual("vkDestroySwapchainKHR"u8))
            return Marshal.GetFunctionPointerForDelegate(destroy);
        if (symbol.SequenceEqual("vkAcquireNextImageKHR"u8))
            return Marshal.GetFunctionPointerForDelegate(acquire);
        return address;
    }

    // Avalonia queries the surface immediately before creating its swapchain.
    // Recheck the actual window, even when the probe reported support.
    private VkResult QueryModes(nint device, ulong surface, uint* count, VkPresentModeKHR* modes)
    {
        var result = GetSurfacePresentModes(device, surface, count, modes);
        if (result == VkResult.Success && modes != null)
        {
            var available = new ReadOnlySpan<VkPresentModeKHR>(modes, (int)*count);
            switchableSurface = available.Contains(VkPresentModeKHR.Immediate) &&
                                available.Contains(VkPresentModeKHR.Fifo) &&
                                !available.Contains(VkPresentModeKHR.Mailbox) ? surface : 0;
        }
        return result;
    }

    private VkResult Create(nint device, VkSwapchainCreateInfoKHR* info, nint allocator, ulong* swapchain)
    {
        if (ImmediateError != null || info->surface.Handle != switchableSurface || info->presentMode != VkPresentModeKHR.Fifo)
            return CreateSwapchainKHR(device, info, allocator, swapchain);

        var options = *info;
        if (ManualPlayback)
            options.presentMode = VkPresentModeKHR.Immediate;
        var result = CreateSwapchainKHR(device, &options, allocator, swapchain);
        if (ManualPlayback && result is VkResult.ErrorInitializationFailed or VkResult.ErrorUnknown or VkResult.ErrorFormatNotSupported)
        {
            // A failed create also retires oldSwapchain. Retry FIFO with a fresh
            // chain and leave this driver on Avalonia's default for the session.
            ImmediateError = result;
            CanSwitch = false;
            options = *info;
            options.oldSwapchain = default;
            return CreateSwapchainKHR(device, &options, allocator, swapchain);
        }
        if (result == VkResult.Success)
        {
            CanSwitch = true;
            immediateBySwapchain[*swapchain] = ManualPlayback;
        }
        return result;
    }

    private void Destroy(nint device, ulong swapchain, nint allocator)
    {
        immediateBySwapchain.Remove(swapchain);
        if (checkedSwapchain == swapchain)
            checkedSwapchain = 0;
        DestroySwapchainKHR(device, swapchain, allocator);
    }

    private VkResult Acquire(nint device, ulong swapchain, ulong timeout, ulong semaphore, ulong fence, uint* image)
    {
        // A swapchain's present mode is immutable. Ask Avalonia to recreate it
        // before acquisition, while no image or semaphore has been consumed.
        if (checkedSwapchain != swapchain)
        {
            if (immediateBySwapchain.TryGetValue(swapchain, out var current) && current != ManualPlayback)
                return VkResult.ErrorOutOfDateKHR;
            checkedSwapchain = swapchain;
        }
        return AcquireNextImageKHR(device, swapchain, timeout, semaphore, fence, image);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate VkResult GetModes(nint device, ulong surface, uint* count, VkPresentModeKHR* modes);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetDeviceProc(nint device, byte* name);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate VkResult CreateSwapchain(nint device, VkSwapchainCreateInfoKHR* info, nint allocator, ulong* swapchain);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void DestroySwapchain(nint device, ulong swapchain, nint allocator);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate VkResult AcquireImage(nint device, ulong swapchain, ulong timeout, ulong semaphore, ulong fence, uint* image);

    [LibraryImport("vulkan-1.dll", EntryPoint = "vkGetPhysicalDeviceSurfacePresentModesKHR")]
    private static partial VkResult GetSurfacePresentModes(nint device, ulong surface, uint* count, VkPresentModeKHR* modes);
    [LibraryImport("vulkan-1.dll", EntryPoint = "vkGetDeviceProcAddr")]
    private static partial nint GetDeviceProcAddr(nint device, byte* name);
    [LibraryImport("vulkan-1.dll", EntryPoint = "vkCreateSwapchainKHR")]
    private static partial VkResult CreateSwapchainKHR(nint device, VkSwapchainCreateInfoKHR* info, nint allocator, ulong* swapchain);
    [LibraryImport("vulkan-1.dll", EntryPoint = "vkDestroySwapchainKHR")]
    private static partial void DestroySwapchainKHR(nint device, ulong swapchain, nint allocator);
    [LibraryImport("vulkan-1.dll", EntryPoint = "vkAcquireNextImageKHR")]
    private static partial VkResult AcquireNextImageKHR(nint device, ulong swapchain, ulong timeout, ulong semaphore, ulong fence, uint* image);
}
