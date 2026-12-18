using System;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Vulkan;
using Vortice.Vulkan;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

// Skia draws into the acquired swapchain image. Avalonia still owns the GPU
// context, GRContext, command submission for drawing and the compositor loop.
internal sealed unsafe class VulkanWindowTarget : IVulkanRenderTarget
{
    private const VkImageUsageFlags Usage = VkImageUsageFlags.ColorAttachment |
        VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc;
    private readonly IVulkanPlatformGraphicsContext context;
    private readonly IVulkanKhrSurfacePlatformSurface window;
    private readonly VulkanPresentation presentation;
    private readonly VkInstanceApi instance;
    private readonly VkDeviceApi device;
    private readonly VkQueue queue;
    private readonly VkPhysicalDevice physical;
    private readonly Session session;
    private VkSurfaceKHR surface;
    private VkSwapchainKHR swapchain;
    private VkCommandPool pool;
    private VkFormat format;
    private PixelSize size;
    private bool manualPlayback;
    private bool invalid;
    private bool disposed;
    private Image[] images = [];
    private VkFence available;
    private VkFence[] frames = [];
    private int slot;
    private uint index;

    private struct Image
    {
        public VkImage Handle;
        public VkCommandBuffer End;
        // A present wait semaphore is reusable only once this image is acquired again.
        public VkSemaphore Ready;
    }

    private VulkanWindowTarget(IVulkanPlatformGraphicsContext context, INativePlatformHandleSurface native,
        VulkanPresentation presentation)
    {
        this.context = context;
        this.presentation = presentation;
        instance = new VkInstanceApi(new VkInstance(context.Instance.Handle));
        device = new VkDeviceApi(instance, new VkDevice(context.Device.Handle));
        physical = new VkPhysicalDevice(context.Device.PhysicalDeviceHandle);
        queue = new VkQueue(context.Device.MainQueueHandle);
        session = new Session(this);
        var factory = context.TryGetFeature<IVulkanKhrSurfacePlatformSurfaceFactory>() ??
                      throw new NotSupportedException("No Vulkan window surface factory.");
        window = factory.CreateSurface(context, native);
    }

    private static readonly Lazy<VkResult> Loader = new(() => Vulkan.vkInitialize());

    public static VulkanWindowTarget Create(IVulkanPlatformGraphicsContext context,
        INativePlatformHandleSurface native, VulkanPresentation presentation)
    {
        Check(Loader.Value);
        using var current = context.EnsureCurrent();
        var target = new VulkanWindowTarget(context, native, presentation);
        try
        {
            target.Initialize();
            return target;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    private void Initialize()
    {
        surface = new VkSurfaceKHR(window.CreateSurface(context));
        var family = context.Device.GraphicsQueueFamilyIndex;
        Check(instance.vkGetPhysicalDeviceSurfaceSupportKHR(physical, family, surface, out var supported));
        Check(instance.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(physical, surface, out var caps));
        if (!supported || (caps.supportedUsageFlags & Usage) != Usage ||
            (caps.supportedCompositeAlpha & VkCompositeAlphaFlagsKHR.Opaque) == 0 ||
            caps.currentTransform != VkSurfaceTransformFlagsKHR.Identity)
            throw new NotSupportedException("Incompatible Vulkan surface capabilities.");

        Check(instance.vkGetPhysicalDeviceSurfaceFormatsKHR(physical, surface, out var count));
        var formats = new VkSurfaceFormatKHR[count];
        Check(instance.vkGetPhysicalDeviceSurfaceFormatsKHR(physical, surface, formats));
        foreach (var candidate in formats)
        {
            if (candidate.colorSpace != VkColorSpaceKHR.SrgbNonLinear ||
                candidate.format is not (VkFormat.B8G8R8A8Unorm or VkFormat.R8G8B8A8Unorm))
                continue;
            format = candidate.format;
            break;
        }
        if (format == VkFormat.Undefined)
            throw new NotSupportedException("No compatible 8-bit Vulkan surface format.");

        Check(instance.vkGetPhysicalDeviceSurfacePresentModesKHR(physical, surface, out count));
        var modes = new VkPresentModeKHR[count];
        Check(instance.vkGetPhysicalDeviceSurfacePresentModesKHR(physical, surface, modes));
        var mailbox = Array.IndexOf(modes, VkPresentModeKHR.Mailbox) >= 0;
        // FIFO paces synchronized playback even on Mailbox devices. Mailbox
        // can replace queued frames, leaving pacing up to the render timer.
        var canSwitch = (mailbox || Array.IndexOf(modes, VkPresentModeKHR.Immediate) >= 0) &&
                        Array.IndexOf(modes, VkPresentModeKHR.Fifo) >= 0;
        manualPlayback = canSwitch && presentation.ManualPlayback;
        var extent = caps.currentExtent;
        if (extent.width == uint.MaxValue || extent.height == uint.MaxValue)
            throw new NotSupportedException("Vulkan surface has no fixed window extent.");
        // The HWND can be minimized or resized between the two size queries.
        // Retry on the next compositor tick without disabling direct rendering.
        if (extent.width == 0 || extent.height == 0)
            throw new RenderTargetNotReadyException();
        size = new PixelSize((int)extent.width, (int)extent.height);

        var info = new VkSwapchainCreateInfoKHR
        {
            sType = VkStructureType.SwapchainCreateInfoKHR,
            surface = surface,
            minImageCount = caps.maxImageCount == 0 ? caps.minImageCount + 1 :
                Math.Min(caps.maxImageCount, caps.minImageCount + 1),
            imageFormat = format,
            imageColorSpace = VkColorSpaceKHR.SrgbNonLinear,
            imageExtent = extent,
            imageArrayLayers = 1,
            imageUsage = Usage,
            imageSharingMode = VkSharingMode.Exclusive,
            preTransform = caps.currentTransform,
            compositeAlpha = VkCompositeAlphaFlagsKHR.Opaque,
            presentMode = !manualPlayback ? VkPresentModeKHR.Fifo :
                mailbox ? VkPresentModeKHR.Mailbox : VkPresentModeKHR.Immediate,
            clipped = true
        };
        var result = device.vkCreateSwapchainKHR(in info, out var chain);
        if (result == VkResult.ErrorOutOfDateKHR)
            throw new RenderTargetNotReadyException();
        Check(result);
        swapchain = chain;
        Check(device.vkGetSwapchainImagesKHR(swapchain, out count));
        var handles = new VkImage[count];
        Check(device.vkGetSwapchainImagesKHR(swapchain, handles));
        Check(device.vkCreateCommandPool(family, out pool));
        Check(device.vkCreateFence(default(VkFenceCreateFlags), out available));
        frames = new VkFence[count >= 3 ? 2 : 1];
        for (var i = 0; i < frames.Length; i++)
            Check(device.vkCreateFence(VkFenceCreateFlags.Signaled, out frames[i]));
        images = new Image[count];
        for (var i = 0; i < images.Length; i++)
        {
            ref var image = ref images[i];
            image.Handle = handles[i];
            Check(device.vkCreateSemaphore(out image.Ready));
            image.End = RecordPresentBarrier(image.Handle);
        }
        presentation.CanSwitch = canSwitch;
    }

    private VkCommandBuffer RecordPresentBarrier(VkImage image)
    {
        var allocation = new VkCommandBufferAllocateInfo
        {
            sType = VkStructureType.CommandBufferAllocateInfo, commandPool = pool,
            level = VkCommandBufferLevel.Primary, commandBufferCount = 1
        };
        VkCommandBuffer cmd;
        Check(device.vkAllocateCommandBuffers(&allocation, &cmd));
        Check(device.vkBeginCommandBuffer(cmd, default(VkCommandBufferUsageFlags)));
        var barrier = new VkImageMemoryBarrier
        {
            sType = VkStructureType.ImageMemoryBarrier,
            image = image,
            subresourceRange = new VkImageSubresourceRange(VkImageAspectFlags.Color, 0, 1, 0, 1),
            srcQueueFamilyIndex = uint.MaxValue, dstQueueFamilyIndex = uint.MaxValue,
            oldLayout = VkImageLayout.ColorAttachmentOptimal,
            newLayout = VkImageLayout.PresentSrcKHR,
            srcAccessMask = VkAccessFlags.ColorAttachmentWrite
        };
        device.vkCmdPipelineBarrier(cmd, VkPipelineStageFlags.ColorAttachmentOutput,
            VkPipelineStageFlags.BottomOfPipe,
            0, 0, null, 0, null, 1, &barrier);
        Check(device.vkEndCommandBuffer(cmd));
        return cmd;
    }

    public PlatformRenderTargetState State =>
        invalid || size != window.Size || (presentation.CanSwitch && manualPlayback != presentation.ManualPlayback)
            ? PlatformRenderTargetState.Corrupted : PlatformRenderTargetState.Ready;

    public IVulkanRenderSession BeginDraw()
    {
        var current = context.EnsureCurrent();
        try
        {
            Check(device.vkWaitForFences(frames[slot], true, ulong.MaxValue));
            var result = device.vkAcquireNextImageKHR(swapchain, ulong.MaxValue, default, available, out index);
            if (Lost(result))
                throw new RenderTargetCorruptedException();
            // Hand the acquired image to Skia with discarded contents. Its
            // first render pass includes the initial layout transition.
            Check(device.vkWaitForFences(available, true, ulong.MaxValue));
            Check(device.vkResetFences(available));
            session.Current = current;
            return session;
        }
        catch
        {
            invalid = true;
            current.Dispose();
            throw;
        }
    }

    private void Present()
    {
        var cmd = images[index].End;
        var ready = images[index].Ready;
        var submit = new VkSubmitInfo
        {
            sType = VkStructureType.SubmitInfo, commandBufferCount = 1, pCommandBuffers = &cmd,
            signalSemaphoreCount = 1, pSignalSemaphores = &ready
        };
        var finished = frames[slot];
        Check(device.vkResetFences(finished));
        Check(device.vkQueueSubmit(queue, 1, &submit, finished));
        Lost(device.vkQueuePresentKHR(queue, ready, swapchain, index));
        if (++slot == frames.Length)
            slot = 0;
    }

    private bool Lost(VkResult result)
    {
        if (result is VkResult.ErrorOutOfDateKHR or VkResult.ErrorSurfaceLostKHR)
            return invalid = true;
        if (result != VkResult.SuboptimalKHR)
            Check(result);
        return false;
    }

    private static void Check(VkResult result)
    {
        if (result != VkResult.Success)
            throw new InvalidOperationException($"Vulkan window operation failed ({result}).");
    }

    public void Dispose()
    {
        if (disposed)
            return;
        using var current = context.EnsureCurrent();
        disposed = true;
        if (swapchain.Handle != 0)
            device.vkDeviceWaitIdle();
        foreach (var image in images)
            if (image.Ready.Handle != 0)
                device.vkDestroySemaphore(image.Ready);
        if (available.Handle != 0) device.vkDestroyFence(available);
        foreach (var frame in frames)
            if (frame.Handle != 0) device.vkDestroyFence(frame);
        if (pool.Handle != 0) device.vkDestroyCommandPool(pool);
        if (swapchain.Handle != 0) device.vkDestroySwapchainKHR(swapchain);
        if (surface.Handle != 0) instance.vkDestroySurfaceKHR(surface);
        window.Dispose();
    }

    private sealed class Session(VulkanWindowTarget target) : IVulkanRenderSession
    {
        internal IDisposable Current;
        public double Scaling => target.window.Scaling;
        public PixelSize Size => target.size;
        public bool IsYFlipped => true;
        public bool IsRgba => target.format == VkFormat.R8G8B8A8Unorm;
        public VulkanImageInfo ImageInfo => new()
        {
            Format = (uint)target.format, PixelSize = Size, Handle = target.images[target.index].Handle,
            Layout = (uint)VkImageLayout.Undefined, Tiling = (uint)VkImageTiling.Optimal,
            UsageFlags = (uint)Usage, LevelCount = 1, SampleCount = 1
        };

        public void Dispose()
        {
            var current = Current;
            if (current == null)
                return;
            Current = null;
            try { target.Present(); }
            catch
            {
                // A failed submission can leave a reset fence unsignaled.
                // Never reuse that slot on the next compositor tick.
                target.invalid = true;
                throw;
            }
            finally { current.Dispose(); }
        }
    }
}
