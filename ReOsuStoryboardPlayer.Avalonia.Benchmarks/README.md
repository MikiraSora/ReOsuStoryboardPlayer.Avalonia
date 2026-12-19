# Storyboard playback benchmarks

Run these commands from the solution root with a Release build. The benchmark leaves normal playback timing unchanged.

## Window playback

```text
dotnet run -c Release --project ReOsuStoryboardPlayer.Avalonia.Benchmarks -- --window "D:\maps\song" 30000 "D:\maps\song" 176366
```

Each directory and millisecond position selects one fixed scene. The benchmark opens a 1904 × 984 window outside the desktop and uses the normal player, overlay and swapchain with no FPS limit. The graphics API and GPU come from `setting.json` beside the benchmark executable. Check the reported active backend for fallback. After 1.2 seconds of warmup, each measurement counts new playback clock samples over 2.4 seconds. The final overlay text covers a shorter interval. Window occlusion and driver power management can affect the results.

Use `--window-live` in place of `--window` to advance the clock at normal playback speed from each selected position after warmup. This exercises changing sprite runs and batch boundaries without decoding audio. Compare the reported `Fps` across several runs with the same starting positions. It measures frame generation, which can exceed the display refresh rate.

`CpuUs` divides the process CPU time consumed during the measurement by the number of new storyboard frames. It includes all threads in the process, including any background update worker. `FrameUs` divides elapsed time by the same count. When multiple threads run at once, `CpuUs` can exceed `FrameUs`. Compare medians across alternating runs on the same GPU and backend.

## Full GPU replay

Each sample advances the storyboard clock by 1/60 second.

```text
dotnet run -c Release --project ReOsuStoryboardPlayer.Avalonia.Benchmarks -- "D:\maps\song" serial.csv --serial
dotnet run -c Release --project ReOsuStoryboardPlayer.Avalonia.Benchmarks -- "D:\maps\song" pipeline.csv
```

The player selects one difficulty and storyboard with its usual loader. For sets with several independent `.osb` files, use a separate copy of the assets and matching difficulty with each script. The run covers the audio duration and all finite events. It uses a 1920 × 1009 Skia surface, linear filtering, no edge antialiasing, a submission per frame and a final GPU fence.

- `--serial` measures update and draw on one thread. The default benchmark overlaps them with a desktop-only producer thread. In that mode `update_ms` overlaps the render thread and `wait_ms` is time spent waiting for a prepared frame.
- `--sync-seconds` adds a GPU fence every 60 samples for diagnosing queue stalls. Compare runs with the same fence policy.
- `WallMs` includes the final GPU drain. The CSV records the per-frame stages before that final drain. `CpuMs` covers the whole process. Neither the submission time nor the drain alone measures GPU utilization.

## Standalone script replay

```text
dotnet run -c Release --project ReOsuStoryboardPlayer.Avalonia.Benchmarks -- --core results.csv "D:\fixtures" "D:\maps\song\full.osb"
```

This mode runs each `.osu` or `.osb` independently. Directories expand to their top-level scripts. No textures, audio, graphics context or external trigger input are needed. The last finite event determines the sample count. The CSV gives medians for five full passes after one warm-up, including managed bytes allocated by the updating thread.

An additional untimed pass fingerprints the ordered sprite state at every sample and after 400 deterministic seeks. Compare `sha256_with_seeks` across builds on the same machine with the same input. The digest includes invisible objects and image paths. Pixel checks for the Skia paths live in `ReOsuStoryboardPlayer.Avalonia.Tests`.

For paired measurements, alternate builds on the same machine, keep CPU/GPU load stable and compare medians. Keep the script results separate from the GPU and audio-duration runs.
