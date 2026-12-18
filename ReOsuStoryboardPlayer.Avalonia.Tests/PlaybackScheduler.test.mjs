import assert from 'node:assert/strict';
import {test} from 'node:test';
import {setTimeout as delay} from 'node:timers/promises';
import {createPlaybackScheduler} from '../ReOsuStoryboardPlayer.Avalonia.Browser/wwwroot/playbackScheduler.js';

test('uncapped playback stops on hide and can stop inside a frame', {timeout: 3000}, async t => {
    globalThis.document = new EventTarget();
    let loads = 0;
    let frames = 0;
    const hidden = Promise.withResolvers();
    const stopped = Promise.withResolvers();
    const setEnabled = createPlaybackScheduler(async name => {
        assert.equal(name, 'Avalonia.Browser.dll');
        loads++;
        return {Avalonia: {Browser: {Interop: {TimerHelper: {JsExportOnAnimationFrame: tick}}}}};
    });
    t.after(() => {
        setEnabled(false);
        delete globalThis.document;
    });
    function setHidden(value) {
        document.hidden = value;
        document.dispatchEvent(new Event('visibilitychange'));
    }
    function tick(timestamp) {
        assert.ok(Number.isFinite(timestamp));
        frames++;
        if (frames === 2) {
            setHidden(true);
            hidden.resolve();
        } else if (frames === 4) {
            setEnabled(false);
            stopped.resolve();
        }
    }
    setEnabled(false);
    assert.equal(loads, 0);
    setEnabled(true);
    setEnabled(true);
    await hidden.promise;
    await delay(10);
    assert.equal(frames, 2);
    setHidden(false);
    await stopped.promise;
    setHidden(true);
    setHidden(false);
    await delay(10);
    assert.equal(frames, 4);
    assert.equal(loads, 1);
});
