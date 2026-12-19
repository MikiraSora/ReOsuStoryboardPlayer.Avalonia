using System.Runtime.CompilerServices;
using Injectio.Attributes;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Plaform;

[RegisterSingleton<IPlatform>]
public class BrowserPlatform : IPlatform
{
    // Browser startup checks page isolation before Avalonia selects its dispatcher.
    public bool SupportMultiThread => RuntimeFeature.IsMultithreadingSupported;
}
