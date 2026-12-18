using Injectio.Attributes;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Plaform;

[RegisterSingleton<IPlatform>]
public class BrowserPlatform : IPlatform
{
    // Only the threaded WASM runtime can offload loading.
#if WASM_ENABLE_THREADS
    public bool SupportMultiThread => true;
#else
    public bool SupportMultiThread => false;
#endif
}
