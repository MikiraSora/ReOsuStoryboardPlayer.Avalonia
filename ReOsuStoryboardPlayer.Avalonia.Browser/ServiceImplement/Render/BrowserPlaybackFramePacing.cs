#if !WASM_ENABLE_THREADS
using System.Runtime.InteropServices.JavaScript;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Render;

[RegisterTransient<IPlaybackFramePacing>]
internal sealed partial class BrowserPlaybackFramePacing : IPlaybackFramePacing
{
    private bool uncapped;

    public void Apply(Compositor compositor, ISkiaSharpApiLease lease, int? frameRateLimit) =>
        SetUncapped(frameRateLimit == 0);

    public void Restore() => SetUncapped(false);

    private void SetUncapped(bool enabled)
    {
        if (uncapped == enabled)
            return;

        SetUncappedPlayback(enabled);
        uncapped = enabled;
    }

    [JSImport("globalThis.setUncappedPlayback")]
    private static partial void SetUncappedPlayback(bool enabled);
}
#endif
