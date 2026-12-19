import {createPlaybackScheduler} from './playbackScheduler.js'
import {configureWasmThreads} from './wasmThreads.js'

async function createRuntime() {
    // A threaded dotnet.js can reject the page during import, before C# runs.
    const {default: createDotnetRuntime, dotnet} = await import('./_framework/dotnet.js');
    dotnet.withDiagnosticTracing(false).withApplicationArgumentsFromQuery();
    return createDotnetRuntime({onConfigLoaded: config => configureWasmThreads(config, globalThis)});
}

function showStartupError(message) {
    document.querySelector('.avalonia-splash h2').textContent = `Could not start the player. ${message}`;
}

// A blocked .NET worker can leave runtime creation pending without rejecting it.
function onPolicyViolation(event) {
    if (event.effectiveDirective === 'worker-src' && event.disposition === 'enforce')
        showStartupError('This site blocks Web Workers. Allow same-origin workers or use the single-threaded build.');
}

document.addEventListener('securitypolicyviolation', onPolicyViolation);
const dotnetRuntime = await createRuntime().catch(error => {
    // Keep the full loader exception in the console, including any nested stack trace.
    showStartupError(error.message?.includes('SharedArrayBuffer')
        ? 'This version needs cross-origin isolation, SharedArrayBuffer and Web Workers. Use the single-threaded version or check the server’s COOP and COEP headers.'
        : 'See the browser console for details.');
    throw error;
}).finally(() => document.removeEventListener('securitypolicyviolation', onPolicyViolation));

const config = dotnetRuntime.getConfig();

const {getAssemblyExports} = dotnetRuntime;
globalThis.setUncappedPlayback = createPlaybackScheduler(getAssemblyExports);
const exports = await getAssemblyExports(config.mainAssemblyName);

//import methods from .net/C#
if (!globalThis.AudioPlayer_OnPlaybackEnded) {
    var webaudio_OnPlaybackEnded = exports.ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Audio.WebAudioInterop.OnPlaybackEnded;
    globalThis.AudioPlayer_OnPlaybackEnded = webaudio_OnPlaybackEnded;
    console.log(`registered AudioPlayer_OnPlaybackEnded: ${webaudio_OnPlaybackEnded}`);
}

await dotnetRuntime.runMain(config.mainAssemblyName, [globalThis.location.href]);
