using System.Collections.Generic;
using ReOsuStoryboardPlayer.Avalonia.Desktop;
using ReOsuStoryboardPlayer.Avalonia.Models;
using Xunit;
using static ReOsuStoryboardPlayer.Avalonia.Models.GraphicsApi;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class WindowsGraphicsPolicyTests
{
    [Theory]
    [InlineData(Auto, false, new[] { Vulkan, Angle, OpenGL, Software })]
    [InlineData(Vulkan, false, new[] { Vulkan, Angle, OpenGL, Software })]
    [InlineData(Auto, true, new[] { Angle, OpenGL, Software })]
    [InlineData(Vulkan, true, new[] { Angle, OpenGL, Software })]
    [InlineData(Angle, false, new[] { Angle, OpenGL, Software })]
    [InlineData(OpenGL, false, new[] { OpenGL, Angle, Software })]
    [InlineData(OpenGL, true, new[] { OpenGL, Angle, Software })]
    [InlineData(Software, false, new[] { Software })]
    public void StopsAtFirstSuccessAndDoesNotOfferRejectedDriversAgain(
        GraphicsApi requested, bool disableVulkan, GraphicsApi[] expected)
    {
        // Include the case in which all hardware probes fail.
        for (var first = 0; first < expected.Length; first++)
        {
            var probes = new List<GraphicsApi>();
            var order = WindowsGraphicsPolicy.Select(requested, disableVulkan, api =>
            {
                probes.Add(api);
                return api == expected[first];
            });

            var end = expected[first] == Software ? first : first + 1;
            Assert.Equal(expected[..end], probes);
            Assert.Equal(expected[first..], order);
        }
    }
}
