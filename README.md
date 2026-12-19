## ReOsuStoryboardPlayer.Avalonia
---------------
### Introduction
This repository is developed based on another repository [ReOsuStoryboardPlayer.Core](https://github.com/MikiraSora/ReOsuStoryboardPlayer/tree/master/ReOsuStoryboardPlayer.Core), primarily for learning Avalonia development and NativeAOT.
Program can build/run on Windows/Browser/Android

### Play & Download
[Browser Online](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia/) (Play [Demo1](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia?loadBeatmapSetId=548679) [Demo2](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia?loadBeatmapSetId=402680) [Demo3](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia?loadBeatmapSetId=499488))

Android: [arm64](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia/downloads/android_arm64.apk) | [x86_64](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia/downloads/android_x64.apk)

Windows: [x64](https://mikirasora.github.io/ReOsuStoryboardPlayer.Avalonia/downloads/win_x64.zip)

### Technology

* UI Framework: [Avalonia](https://github.com/AvaloniaUI/Avalonia)
* Rendering Implementation: [SkiaSharp](https://github.com/mono/SkiaSharp)
* Storyboard Implementation: [ReOsuStoryboardPlayer.Core](https://github.com/MikiraSora/ReOsuStoryboardPlayer/tree/master/ReOsuStoryboardPlayer.Core)
* Audio Implementation:[Windows MediaPlayer](https://learn.microsoft.com/zh-cn/uwp/api/windows.media.playback.mediaplayer) / [WASAPI&Media Foundation Powered by DirectNAot](https://github.com/smourier/DirectNAot) / [WebAudio](https://developer.mozilla.org/zh-CN/docs/Web/API/Web_Audio_API)

### Playback frame rate

Playback follows the platform refresh rate by default. In **Player Settings**, uncheck **Sync to display refresh rate** to set a playback FPS limit.

On Windows, enter `0` to render as fast as the CPU, GPU and graphics driver allow. With synchronization off, ANGLE and native OpenGL disable the swap interval where supported. The direct Vulkan renderer uses FIFO for synchronized playback. With synchronization off it prefers Immediate, then Mailbox, then FIFO. Immediate can cause tearing. Some drivers throttle visible Mailbox windows. Drivers that only support FIFO can still limit playback to the display refresh rate.

In the single-threaded browser build, `0` schedules additional rendering between browser animation frames while the page is visible. The browser decides when to present the result. This mode can increase CPU and GPU usage. Positive limits use the regular browser animation loop. The browser always evaluates each storyboard frame synchronously in this build, even when saved settings request more update threads. The background snapshot worker is part of the Windows desktop project only. Android playback follows the platform scheduler.

Use **FPS** on the playback toolbar to toggle the performance overlay. To keep it enabled across launches, select **Show performance overlay** in **Player Settings** and click **Save Settings**. The overlay reports the active graphics API, storyboard FPS and the average interval between new frames. **Update** and **Draw** measure CPU time spent updating the storyboard and issuing draw commands.

During unlimited Windows playback on machines with at least four logical processors, the player can update the next snapshot while drawing the previous one. This starts at 4096 active objects when frames are at most 2 ms apart. Playback discards a snapshot if the audio clock has moved backward or advanced more than 2 ms, or if playback paused. With overlapping work, **Update** and **Draw** can add up to more than the average frame interval.

### Browser threads

The default build and the GitHub Pages deployment use a single thread. For a separate threaded deployment, publish with `-p:WasmEnableThreads=true` to a different output directory. Serve it over HTTPS (or localhost) and allow same-origin Web Workers. A typical deployment sends these HTTP response headers.

```http
Cross-Origin-Opener-Policy: same-origin
Cross-Origin-Embedder-Policy: require-corp
```

Check `window.crossOriginIsolated` in the browser. The player enables parallel work only when the loaded .NET runtime has shared WASM memory and the page supports isolation and workers. Without shared memory the threaded runtime can fail before the player starts. Hosts that need to support both environments must select the appropriate build before loading `dotnet.js`.

### Player settings

Windows saves player settings, including playback volume and mute, in `setting.json` beside the executable. The file holds one JSON object. The player saves changes automatically and flushes pending changes on normal exit. **Save Settings** writes immediately. Use a writable folder. The home page reports read and write errors. Android uses app storage and the browser uses local storage.

### Windows graphics backend

Choose a **Graphics API** in **Player Settings**. Changing the API or its GPU reveals a **Restart** button that saves the settings and reopens the player. **Vulkan** and **ANGLE (Direct3D 11)** each remember a separate GPU selection. **OpenGL (WGL)** leaves GPU selection to Windows and the driver. **Software** renders on the CPU. The **In use** labels show the current session. Startup errors appear beside the affected option. Falling back leaves the saved preferences intact.

**Automatic** tries Vulkan, ANGLE (Direct3D 11), OpenGL (WGL), then software. Vulkan prefers a compatible discrete GPU when available. A separate process queries the Vulkan loader and targets its highest API version between 1.1 and 1.4. This lets Skia resolve the core functions exposed by newer drivers while keeping support for older devices.

The player tests candidates in separate processes until one succeeds. Each GPU backend gets up to four seconds, including any Vulkan version retries. A small offscreen window draws four frames for Vulkan or two for ANGLE and WGL. A crash, timeout or failed draw skips that backend. Avalonia can still fall back to the remaining choices during main window initialization. The FPS overlay shows the same **In use** API as the home page.

Choosing **Vulkan** uses the same fallback order as **Automatic** with your saved Vulkan GPU. Choosing **ANGLE** or **OpenGL** tries your choice first, then the other, then software. GPU selection is automatic when switching APIs during fallback. Choosing **Software** skips all GPU probes. This order applies only to Windows.

When the probe succeeds on a compatible Win32 surface, Skia can draw directly into the Vulkan swapchain, saving a full-window copy per frame. This integration depends on Avalonia 12.2's Win32 surface API. Unsupported surfaces use Avalonia's standard Vulkan target. Set `REOSU_DISABLE_DIRECT_VULKAN=1` to test that path explicitly.

Set `REOSU_DISABLE_VULKAN=1` to skip Vulkan for a driver issue or a benchmark comparison. Remove the variable to restore the saved selection. The player also probes devices when you first open a different API's GPU list. It does not recover a device lost during playback.

On Vulkan and both Windows OpenGL backends (WGL and ANGLE), adjacent sprites in the same atlas can share a mesh across rotations, reflections and changes of scale. This path preserves draw order and requires **None** or **Low** filtering with antialiasing off.

With **Low** filtering and antialiasing off, these backends also batch consecutive sprites that use the same standalone texture and blend mode when they need a reflection or different horizontal and vertical scales. This keeps the atlas size unchanged. Compared with drawing each image separately, color rounding can differ slightly.

On Windows, if **Low** filtering is selected and antialiasing is off at load time, the loader also looks for textures that frequently alternate in layer order while both sprites are active. It tries to pack them alongside existing animation frames and small sprites. Textures that may rotate need a transparent margin to qualify. Sharing the atlas reduces CPU draw submissions and preserves layer order. Filtering and tint rounding can change slightly.

The page stays within 2048 × 2048 pixels. If the new layout would displace an existing sprite or add more than 1 MiB to the estimated RGBA uploads, the loader keeps the original layout. Switching filters during playback keeps the current layout until the next load.

With the same settings, the player skips transparent margins on atlas sprites and, on Windows, large standalone textures. All four edges must be fully transparent. The player keeps a one-pixel border for linear filtering and uses the original sprite dimensions for positioning, rotation and flips. This reduces GPU work without changing texture resolution or layer order.

Windows starts with a 64 MiB Skia GPU cache budget. After uploading each map on Vulkan or WGL, the player sets the budget to the estimated size of its textures plus 64 MiB for temporary resources, capped at 512 MiB. This is a cache target. Textures still in use can exceed it.

### Full storyboard benchmark on Windows

For playback through the window compositor and GPU presentation path, pass a directory and position in milliseconds for each sample.

```powershell
dotnet run -c Release --project ReOsuStoryboardPlayer.Avalonia.Benchmarks -- --window "D:\Songs\My beatmap" 30000 "D:\Songs\My beatmap" 176366
```

`--window` holds the clock fixed. `--window-live` advances it at playback speed during the measurement. Both render a 1904 × 984 window outside the desktop with the performance overlay enabled. `LoadMs` measures storyboard loading through texture upload submission on the render thread. Each sample then warms up for 1.2 seconds before counting storyboard frames over 2.4 seconds. `CpuUs` reports the process CPU time per generated frame in microseconds. Several threads can run in parallel, so it can exceed the elapsed time per frame (`FrameUs`). Check the reported API, GPU and actual pixel size. The result measures uncapped playback throughput and can exceed the visible display rate.

For an offscreen render of the entire storyboard, specify the CSV output file.

```powershell
dotnet run -c Release --project ReOsuStoryboardPlayer.Avalonia.Benchmarks -- "D:\Songs\My beatmap" frames.csv
```

The runner opens a desktop window to acquire the Skia GPU context. Keep the window visible until it exits.
The benchmark requires a GPU. Check the `GPU=` line to confirm which backend ran.
It renders every sample at `frame * 1000 / 60` ms from zero through the audio duration or the last storyboard event, whichever ends later.
Rendering runs uncapped on a 1920 × 1009 offscreen surface with linear filtering, automatic widescreen selection and antialiasing off. Audio stays silent. Normal playback keeps its audio clock.

`LoadMs` covers loading and GPU setup. `WallMs` covers the entire render loop including the final GPU wait, excluding CSV export.
By default one worker evaluates the timeline into four reusable frame buffers while the render thread submits them to Skia in sequence.
No frames are dropped. Append `--serial` to evaluate and draw on the same thread, as during normal audio playback and in the browser.

In the CSV, `total_ms` measures elapsed time on the render thread. In parallel mode this includes `wait_ms` for the next frame, drawing and submission.
The worker's `update_ms` overlaps those stages. `thread_bytes` sums allocations on both threads. In serial mode `total_ms` includes the update directly and `wait_ms` is zero.
Submission can include waiting for earlier frames. The offscreen Vulkan benchmark drains the queue every 240 samples to limit pending work. Normal window playback uses the swapchain. Append `--sync-seconds` to drain every 60 samples on any GPU backend for a separate diagnostic run. The `DrainInterval` field reports this interval in samples, with zero for no periodic drain.
The reported FPS measures throughput. It does not measure display refresh or presentation latency.

### Todos:

- [x] Fix/Support FireFox
- [ ] ~~Support multithread in browser (migrate to .Net9/.Net10)~~
- [x] Fix/Optimize render
- [x] Integrate content
- [ ] Add Storyboard debugger who want debug his storyboard?
- [x] Support Android
- [x] Fix memory leak in heavy/cool storybaord
- [ ] Use low level render implement(Skia's performance and API design no longer meet requirements)
- [ ] Optimize others

### Screenshot
<img width="1915" height="1001" alt="image" src="https://github.com/user-attachments/assets/59d5471d-2586-4f1f-8441-49cab3e95ec1" />
<img width="1440" height="753" alt="image" src="https://github.com/user-attachments/assets/a75e5bec-b413-4ad6-87f8-f2489a438c58" />

