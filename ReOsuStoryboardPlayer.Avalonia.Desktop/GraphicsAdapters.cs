using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Platform;
using Avalonia.Vulkan;
using ReOsuStoryboardPlayer.Avalonia.Models;
using Vortice.Vulkan;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

internal sealed unsafe partial class GraphicsAdapters
{
    private readonly GraphicsAdapter requested;
    private readonly EnumerateDevices enumerate;
    private readonly VulkanPresentation presentation;
    internal bool NeedsCustomResolver => requested != null || presentation != null;

    internal GraphicsAdapters(GraphicsAdapter requested, VulkanPresentation presentation)
    {
        this.requested = requested;
        // The Vulkan options retain this instance and its delegate for the instance lifetime.
        enumerate = EnumerateSelectedDevice;
        this.presentation = presentation;
    }

    internal GraphicsAdapter[] Devices { get; private set; } = [];
    internal GraphicsAdapter Selected { get; private set; }

    internal int SelectAngle(IReadOnlyList<PlatformGraphicsDeviceAdapterDescription> adapters)
    {
        Devices = adapters.Select(a =>
        {
            // DXGI LUIDs can change after a reboot. Only use one to distinguish identical models.
            var name = a.Description ?? "Unknown adapter";
            var id = adapters.Count(other => other.Description == a.Description) > 1
                ? $"{name} ({Convert.ToHexString(a.DeviceLuid ?? [])})" : name;
            return new GraphicsAdapter(id, id);
        }).ToArray();
        var index = Array.FindIndex(Devices, a => a.Id == requested?.Id);
        if (index < 0 && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            index = Array.FindIndex(Devices, a => !a.Name.Contains("adreno", StringComparison.OrdinalIgnoreCase));
        index = Math.Max(index, 0);
        Selected = Devices[index];
        return index;
    }

    [LibraryImport("vulkan-1.dll", EntryPoint = "vkGetInstanceProcAddr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetInstanceProcAddr(nint instance, string name);

    [LibraryImport("vulkan-1.dll", EntryPoint = "vkEnumeratePhysicalDevices")]
    private static partial int EnumeratePhysicalDevices(nint instance, uint* count, nint* devices);

    [LibraryImport("vulkan-1.dll", EntryPoint = "vkGetPhysicalDeviceProperties2")]
    private static partial void GetProperties(nint device, VkPhysicalDeviceProperties2* properties);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int EnumerateDevices(nint instance, uint* count, nint* devices);

    // Avalonia only supports a discrete GPU preference for Vulkan. Limit its device
    // enumeration to the selected UUID, leaving all capability and surface checks intact.
    internal nint GetProcAddress(nint instance, string name)
    {
        if (instance != 0 && name == "vkEnumeratePhysicalDevices" && requested != null)
            return Marshal.GetFunctionPointerForDelegate(enumerate);
        var address = GetInstanceProcAddr(instance, name);
        return instance != 0 && address != 0 && presentation != null
            ? presentation.Resolve(name, address) : address;
    }

    private int EnumerateSelectedDevice(nint instance, uint* count, nint* devices)
    {
        try
        {
            var result = EnumeratePhysicalDevices(instance, count, devices);
            if (result != 0 || devices == null)
                return result;
            for (var i = 0; i < *count; i++)
            {
                if (Describe(devices[i]).Id != requested.Id)
                    continue;
                devices[0] = devices[i];
                *count = 1;
                break;
            }
            // A removed adapter leaves the normal automatic selection in place.
            return result;
        }
        catch (Exception)
        {
            // Managed exceptions cannot cross the native callback boundary.
            return (int)VkResult.ErrorInitializationFailed;
        }
    }

    internal static GraphicsAdapter Describe(nint device)
    {
        var id = new VkPhysicalDeviceIDProperties { sType = VkStructureType.PhysicalDeviceIdProperties };
        var properties = new VkPhysicalDeviceProperties2
        {
            sType = VkStructureType.PhysicalDeviceProperties2, pNext = &id
        };
        GetProperties(device, &properties);
        var name = new ReadOnlySpan<byte>(properties.properties.deviceName, 256);
        var end = name.IndexOf((byte)0);
        var description = Encoding.UTF8.GetString(end < 0 ? name : name[..end]);
        var uuid = Convert.ToHexString(new ReadOnlySpan<byte>(id.deviceUUID, 16));
        return new GraphicsAdapter(uuid, description);
    }

    internal void ReadVulkan(IVulkanPlatformGraphicsContext context)
    {
        Selected = Describe(context.Device.PhysicalDeviceHandle);
        var instance = context.Instance.Handle;
        uint count = 0;
        if (EnumeratePhysicalDevices(instance, &count, null) != 0 || count == 0)
            return;
        var devices = new nint[count];
        fixed (nint* ptr = devices)
        {
            if (EnumeratePhysicalDevices(instance, &count, ptr) == 0)
                Devices = devices.Take((int)count).Select(Describe).ToArray();
        }
    }
}
