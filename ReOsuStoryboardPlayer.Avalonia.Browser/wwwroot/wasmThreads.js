export function configureWasmThreads(config, browser) {
    const properties = config.runtimeConfig?.runtimeOptions?.configProperties;
    if (properties?.['System.Runtime.CompilerServices.RuntimeFeature.IsMultithreadingSupported'] !== true)
        return;

    if (browser.crossOriginIsolated !== true || typeof browser.SharedArrayBuffer !== 'function'
        || typeof browser.Worker !== 'function')
        throw new Error('The threaded runtime requires cross-origin isolation, SharedArrayBuffer and Web Workers.');

    // Starting Avalonia's UI thread can stall if .NET has to load workers on demand.
    // Keep spare workers for the UI, rendering and background loading.
    config.pthreadPoolInitialSize = Math.max(config.pthreadPoolInitialSize ?? 0, 12);
}
