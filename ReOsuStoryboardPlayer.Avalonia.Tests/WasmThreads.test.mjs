import assert from 'node:assert/strict';
import {test} from 'node:test';
import {configureWasmThreads} from '../ReOsuStoryboardPlayer.Avalonia.Browser/wwwroot/wasmThreads.js';

const browser = {crossOriginIsolated: true, Worker: class {}, SharedArrayBuffer};
function runtimeConfig(threaded) {
    const configProperties = {'System.Runtime.CompilerServices.RuntimeFeature.IsMultithreadingSupported': threaded};
    return {runtimeConfig: {runtimeOptions: {configProperties}}};
}

test('single-threaded builds run with or without cross-origin isolation', () => {
    const config = runtimeConfig(false);
    configureWasmThreads(config, {});
    configureWasmThreads(config, browser);
    assert.equal(config.pthreadPoolInitialSize, undefined);
});

test('threaded builds require effective isolation, workers and shared memory', () => {
    for (const missing of [
        {crossOriginIsolated: false}, {crossOriginIsolated: undefined},
        {Worker: undefined}, {SharedArrayBuffer: undefined}
    ]) {
        assert.throws(() => configureWasmThreads(runtimeConfig(true), {...browser, ...missing}), /Web Workers/);
    }
});

test('threaded builds reserve startup workers and respect a larger pool', () => {
    const config = runtimeConfig(true);
    config.pthreadPoolInitialSize = 7;
    configureWasmThreads(config, browser);
    assert.equal(config.pthreadPoolInitialSize, 12);
    config.pthreadPoolInitialSize = 24;
    configureWasmThreads(config, browser);
    assert.equal(config.pthreadPoolInitialSize, 24);
});
