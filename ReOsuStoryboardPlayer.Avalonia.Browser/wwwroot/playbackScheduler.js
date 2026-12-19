// Avalonia's regular requestAnimationFrame loop remains responsible for normal playback.
// In uncapped mode, schedule one extra compositor tick per task, yielding for input and paint.
export function createPlaybackScheduler(getAssemblyExports) {
    let enabled = false;
    let tick;
    let channel;

    function update() {
        if (!enabled || document.hidden) {
            channel?.port1.close();
            channel?.port2.close();
            channel = null;
            return;
        }
        if (channel || !tick) return;

        const current = new MessageChannel();
        channel = current;
        current.port1.onmessage = () => {
            if (channel !== current) return;
            tick(performance.now());
            // A tick can synchronously pause playback or detach the player.
            if (channel === current) current.port2.postMessage(null);
        };
        current.port2.postMessage(null);
    }

    return function setUncappedPlayback(value) {
        if (enabled === value) return;
        enabled = value;
        if (enabled) {
            document.addEventListener('visibilitychange', update);
            if (!tick) {
                getAssemblyExports('Avalonia.Browser.dll').then(exports => {
                    // Use the same entry point as Avalonia.Browser's own animation callback.
                    tick = exports.Avalonia.Browser.Interop.TimerHelper.JsExportOnAnimationFrame;
                    update();
                }).catch(error => console.warn('Using browser frame timing', error));
            }
        } else {
            document.removeEventListener('visibilitychange', update);
        }
        update();
    };
}
