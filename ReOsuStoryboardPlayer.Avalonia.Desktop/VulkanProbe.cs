using System;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

// Only the child loads Vulkan during probing. Its exit code carries the exact version
// that presented successfully, or a lower ceiling to try in a fresh process.
internal static class VulkanProbe
{
    internal const int MaxMinor = 4;
    internal const int Failed = 1;
    private const int Passed = 0x564B1000;
    private const int Retry = 0x564B2000;

    internal static int ChooseMinor(uint loaderVersion, int ceiling)
    {
        // VK_MAKE_API_VERSION packs variant, major, minor and patch into 3/7/10/12 bits.
        // Skia requires Vulkan 1.1. A low instance version can hide core entry points
        // that Skia expects on newer devices, including Intel UHD 770.
        if ((loaderVersion >> 29) != 0)
            return 0;
        var major = loaderVersion >> 22;
        var minor = (int)((loaderVersion >> 12) & 0x3ff);
        return major switch
        {
            0 => 0,
            1 => Math.Min(minor, ceiling),
            _ => ceiling
        };
    }

    internal static int Success(int minor) => Passed + minor;
    internal static int SetupFailed(int minor) => minor > 1 ? Retry + minor - 1 : Failed;
    internal static bool Succeeded(int code) => code is > Passed and <= Passed + MaxMinor;

    internal static Version SelectVersion(Func<int, int> runProbe)
    {
        var ceiling = MaxMinor;
        while (true)
        {
            var code = runProbe(ceiling);
            if (Succeeded(code) && code <= Passed + ceiling)
                return new Version(1, code - Passed, 0);
            if (code <= Retry || code >= Retry + ceiling)
                return null;
            ceiling = code - Retry;
        }
    }
}
