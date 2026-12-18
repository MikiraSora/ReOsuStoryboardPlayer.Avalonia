using System;
using ReOsuStoryboardPlayer.Avalonia.Models;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

internal static class WindowsGraphicsPolicy
{
    // Keep an explicit GL choice out of the Vulkan driver. ANGLE is Avalonia's
    // native Windows default and can use D3D11 without a vendor OpenGL ICD.
    internal static GraphicsApi[] Select(GraphicsApi requested, bool disableVulkan, Func<GraphicsApi, bool> probe)
    {
        GraphicsApi[] order = requested switch
        {
            GraphicsApi.Auto or GraphicsApi.Vulkan when !disableVulkan =>
                [GraphicsApi.Vulkan, GraphicsApi.Angle, GraphicsApi.OpenGL, GraphicsApi.Software],
            GraphicsApi.OpenGL => [GraphicsApi.OpenGL, GraphicsApi.Angle, GraphicsApi.Software],
            GraphicsApi.Software => [GraphicsApi.Software],
            _ => [GraphicsApi.Angle, GraphicsApi.OpenGL, GraphicsApi.Software]
        };

        // Probe only up to the first success. Avalonia can still fall back
        // during real window setup, but must not retry a rejected driver.
        var first = 0;
        while (order[first] != GraphicsApi.Software && !probe(order[first]))
            first++;
        return first == 0 ? order : order[first..];
    }
}
