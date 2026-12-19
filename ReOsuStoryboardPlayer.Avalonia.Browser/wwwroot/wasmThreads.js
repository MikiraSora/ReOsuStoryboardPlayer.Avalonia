export function configureWasmThreads(config, browser) {
    const properties = config.runtimeConfig?.runtimeOptions?.configProperties;
    if (properties?.['System.Runtime.CompilerServices.RuntimeFeature.IsMultithreadingSupported'] !== true)
        return;

    if (browser.crossOriginIsolated !== true || typeof browser.SharedArrayBuffer !== 'function'
        || typeof browser.Worker !== 'function')
        throw new Error('The threaded runtime requires cross-origin isolation, SharedArrayBuffer and Web Workers.');

    // Growing the pool on demand can stall during parallel parsing of large maps.
    // Reserve workers for Avalonia, the runtime and storyboard updates up front.
    config.pthreadPoolInitialSize = Math.max(config.pthreadPoolInitialSize ?? 0, 24);
}
