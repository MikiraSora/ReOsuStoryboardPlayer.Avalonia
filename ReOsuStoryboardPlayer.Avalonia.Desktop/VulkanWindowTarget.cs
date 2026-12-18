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
    private bool immediate;
    private bool invalid;
    private Image[] images = [];
    private FrameSlot[] frames = [];
    private int slot;
    private uint index;

    // Wait only before recycling a slot. The presentation engine can keep
    // using an image after the fence fires, so Ready stays on Image.
    private struct FrameSlot
    {
        public VkSemaphore Acquired;
        public VkFence Finished;
    }

    private struct Image
    {
        public VkImage Handle;
        public VkCommandBuffer Begin;
        public VkCommandBuffer End;
        // A present wait semaphore is reusable only once this image is acquired again.
        public VkSemaphore Ready;
    }

    private VulkanWindowTarget(IVulkanPlatformGraphicsContext context, IVulkanKhrSurfacePlatformSurface window,
        VulkanPresentation presentation)
    {
        this.context = context;
        this.window = window;
        this.presentation = presentation;
        instance = new VkInstanceApi(new VkInstance(context.Instance.Handle));
        device = new VkDeviceApi(instance, new VkDevice(context.Device.Handle));
        physical = new VkPhysicalDevice(context.Device.PhysicalDeviceHandle);
        queue = new VkQueue(context.Device.MainQueueHandle);
        session = new Session(this);
    }

    private static readonly Lazy<VkResult> Loader = new(() => Vulkan.vkInitialize());

    public static VulkanWindowTarget Create(IVulkanPlatformGraphicsContext context,
        INativePlatformHandleSurface native, VulkanPresentation presentation)
    {
        Check(Loader.Value);
        using var current = context.EnsureCurrent();
        var factory = context.TryGetFeature<IVulkanKhrSurfacePlatformSurfaceFactory>() ??
                      throw new NotSupportedException("No Vulkan window surface factory.");
        var window = factory.CreateSurface(context, native);
        var target = new VulkanWindowTarget(context, window, presentation);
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
        var canSwitch = !mailbox && Array.IndexOf(modes, VkPresentModeKHR.Immediate) >= 0;
        immediate = canSwitch && presentation.ManualPlayback;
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
            presentMode = mailbox ? VkPresentModeKHR.Mailbox :
                immediate ? VkPresentModeKHR.Immediate : VkPresentModeKHR.Fifo,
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
        frames = new FrameSlot[count >= 3 ? 2 : 1];
        for (var i = 0; i < frames.Length; i++)
        {
            Check(device.vkCreateSemaphore(out frames[i].Acquired));
            Check(device.vkCreateFence(VkFenceCreateFlags.Signaled, out frames[i].Finished));
        }
        images = new Image[count];
        for (var i = 0; i < images.Length; i++)
        {
            ref var image = ref images[i];
            image.Handle = handles[i];
            Check(device.vkCreateSemaphore(out image.Ready));
            image.Begin = RecordBarrier(image.Handle, true);
            image.End = RecordBarrier(image.Handle, false);
        }
        presentation.CanSwitch = canSwitch;
    }

    // Both layout transitions are identical every time the same image returns.
    private VkCommandBuffer RecordBarrier(VkImage image, bool begin)
    {
        var allocation = new VkCommandBufferAllocateInfo
        {
            sType = VkStructureType.CommandBufferAllocateInfo, commandPool = pool,
            level = VkCommandBufferLevel.Primary, commandBufferCount = 1
        };
        VkCommandBuffer cmd;
        Check(device.vkAllocateCommandBuffers(&allocation, &cmd));
        // Reacquisition can return an image index before the semaphore signals.
        Check(device.vkBeginCommandBuffer(cmd, VkCommandBufferUsageFlags.SimultaneousUse));
        var barrier = new VkImageMemoryBarrier
        {
            sType = VkStructureType.ImageMemoryBarrier,
            image = image,
            subresourceRange = new VkImageSubresourceRange(VkImageAspectFlags.Color, 0, 1, 0, 1),
            srcQueueFamilyIndex = uint.MaxValue, dstQueueFamilyIndex = uint.MaxValue,
            oldLayout = begin ? VkImageLayout.Undefined : VkImageLayout.ColorAttachmentOptimal,
            newLayout = begin ? VkImageLayout.ColorAttachmentOptimal : VkImageLayout.PresentSrcKHR,
            srcAccessMask = begin ? 0 : VkAccessFlags.ColorAttachmentWrite,
            dstAccessMask = begin ? VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.ColorAttachmentRead : 0
        };
        device.vkCmdPipelineBarrier(cmd, VkPipelineStageFlags.ColorAttachmentOutput,
            begin ? VkPipelineStageFlags.ColorAttachmentOutput : VkPipelineStageFlags.BottomOfPipe,
            0, 0, null, 0, null, 1, &barrier);
        Check(device.vkEndCommandBuffer(cmd));
        return cmd;
    }

    public PlatformRenderTargetState State =>
        invalid || size != window.Size || (presentation.CanSwitch && immediate != presentation.ManualPlayback)
            ? PlatformRenderTargetState.Corrupted : PlatformRenderTargetState.Ready;

    public IVulkanRenderSession BeginDraw()
    {
        var current = context.EnsureCurrent();
        try
        {
            ref var frame = ref frames[slot];
            Check(device.vkWaitForFences(frame.Finished, true, ulong.MaxValue));
            var result = device.vkAcquireNextImageKHR(swapchain, ulong.MaxValue, frame.Acquired, default, out index);
            if (Lost(result))
                throw new RenderTargetCorruptedException();
            var wait = frame.Acquired;
            var stage = VkPipelineStageFlags.ColorAttachmentOutput;
            var cmd = images[index].Begin;
            var submit = new VkSubmitInfo
            {
                sType = VkStructureType.SubmitInfo,
                waitSemaphoreCount = 1, pWaitSemaphores = &wait, pWaitDstStageMask = &stage,
                commandBufferCount = 1, pCommandBuffers = &cmd
            };
            Check(device.vkQueueSubmit(queue, 1, &submit, default));
            session.Current = current;
            return session;
        }
        catch
        {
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
        var finished = frames[slot].Finished;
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
        using var current = context.EnsureCurrent();
        if (swapchain.Handle != 0)
            device.vkDeviceWaitIdle();
        foreach (var image in images)
            if (image.Ready.Handle != 0)
                device.vkDestroySemaphore(image.Ready);
        foreach (var frame in frames)
        {
            if (frame.Finished.Handle != 0) device.vkDestroyFence(frame.Finished);
            if (frame.Acquired.Handle != 0) device.vkDestroySemaphore(frame.Acquired);
        }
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
            Layout = (uint)VkImageLayout.ColorAttachmentOptimal, Tiling = (uint)VkImageTiling.Optimal,
            UsageFlags = (uint)Usage, LevelCount = 1, SampleCount = 1
        };

        public void Dispose()
        {
            try { target.Present(); }
            finally { Current.Dispose(); }
        }
    }
}
