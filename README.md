# Celeste Speedrun Tool

[中文说明](./README_CN.md)

## Download
[GameBanana](https://gamebanana.com/tools/6597)

## Features

- Create save states* to practice certain segments of the room, automatically loaded after death. Customizable keyboard/controller shortcut for saving and loading.
- Save states survive chapter changes: loading a state that was saved in another chapter automatically re-enters the chapter it was saved in and then restores it. The old "clear the state when leaving the chapter" behaviour is still available as **Auto Clear State on Chapter Transition** in the State settings (off by default). The option was hidden in older release builds, so v3.28.0 migrates an existing settings file once: a stored `On` value is treated as the old default and switched to `Off`; enable it again in the State settings if you really want the legacy behaviour.
- Room timer compatible with Summit flags. Personal best is recorded.
- Statistics on deaths, including location, time lost, etc.
- Controller support for debug map: use confirm to teleport, right analog to zoom.
- Debug mode F6 teleport bug-fix – Dream blocks and Badeline not activating in Old Site, incorrect ice/fire state in Core, Celestial Resort huge mess hall being strangely lit, wind sound does not play in Summit 2000m.

## Lua desync protection

Savestates that capture live Lua VM state (Lua cutscenes, Lua bosses) cannot be restored safely: the
C# side is rewound but the global Lua VM is not. The mod therefore refuses such saves by default.
One State setting controls this:

- **Allow Unsafe Lua Savestates**: skip every Lua desync check, including Lua cutscenes and Lua
  bosses. Savestates made in those states may load with an inconsistent Lua state; leave it off
  unless you accept that risk.

The v3.28.0 checker also finds Lua values nested in arrays/collections/generic containers, refuses
saves while an unskippable Lua talker's coroutine is still running, and logs the entity type plus
field path when a late check clears a save.

## Save/Load transition

Saving or loading a state ends in a transition selected by **State → Save/Load Transition**:

- **Black Fade** (default): SRT's own black fade, controlled by **Transition Speed**.
- **Camera Fade**: freezes the world and, before cloning, builds a 320×180 camera atlas. Short paths
  use a continuous 2D tile grid; long paths fall back to up to 8 sampled keyframes, with the final
  keyframe interval kept as a small continuous tail, so memory and render passes stay capped.
  The camera move starts when the key is pressed and keeps going *while the clone blocks*: the vendored
  cloner calls back every few hundred objects and the transition presents the current crop / nearest
  keyframe (the clone itself cannot render; a worker thread cannot own the GPU context). Every presented
  frame costs one vsync, so a load with the transition takes longer than one without it.
  When the clone is done the real level takes over; continuous paths slide the last crop into the saved
  camera, keyframe paths dissolve the last frame at the saved camera (120 ms), and Madeline fades in. It
  needs the post-load freeze (**Pause Game after Save/Load**); saves, loads that cross a room or a
  chapter, and loads with the freeze off fall back to **Black Fade**.
- **Area Wipe**: the area's own black screen wipe, controlled by **Transition Speed**.

## Performance

**Multi-slot performance is not guaranteed on low-memory machines.** The optimized path is one
resident savestate: on the fixed-harness 8 GB run its frame p99 is ~30-32 ms, matching upstream
LegacySupport. Holding 3 states adds a GC tail (fixed-harness phase-c p99 ~92 ms, `gc_pause_ms`
~1.0 s per 20 s phase). Multi-slot still works and slots are never auto-evicted; only performance
is not guaranteed on 8 GB hardware.

A save state has to keep a deep copy of the room's object graph, so it is heavy by nature. Recent
versions keep that cost predictable and expose the main memory/speed trade-off:

- **Pre-clone for Faster Load** (State settings, default `On`): the object graph needed by the
  next load is prepared on a background thread, which makes loading noticeably faster but keeps a
  second copy of the saved entities in memory. `On` is the default: on the 8 GB benchmark the
  extra memory was only a few tens of MB while load time roughly halved, so choose `Off`
  explicitly if you need to minimize the savestate footprint.
- **First level load is ~1.4 s longer once per game session** (new machine; ~4.5 s on the 8 GB old machine) (v3.29.1): a dedicated warm-up save is
  performed on the loading screen to warm the first-save JIT path, so the first real save is no longer
  slower than the following ones. Set `WarmUpFirstSave: false` in the mod settings file to disable.
- Save-state thumbnails are stored as small textures (<= 480 px on the long edge), not as
  full-screen captures, and capture buffers are reused.
- Loading a state saved in another chapter first has to load that chapter (map data, tilesets,
  audio) before the state is restored, so it costs roughly one chapter load on top of a normal
  same-chapter load. If entering the chapter fails, the state is kept and the game returns to the
  chapter select instead of getting stuck.
- The existing "GC after Clear State" option still controls when the mod forces a collection; if
  you see a hitch while clearing states, try turning it off.
- Diagnostics (opt-in, zero cost in the shipped build): a normal Release build compiles the
  profiler out completely (the call sites are erased, so there is nothing to pay for). To
  diagnose, build with `-p:SrtProfiling=true`, put an empty `srt-profile.flag` next to
  SpeedrunTool.dll (or set `SRT_PROFILE=1`), and log.txt will contain one `SRT_PROFILE ...`
  line per save/load with per-segment milliseconds, allocation and GC/heap numbers.

The ModInterop surface is split by job. A mod whose own state should survive a savestate imports
`SpeedrunTool.SaveLoad` (`RegisterSaveLoadAction`, `RegisterStaticTypes`, `Unregister`,
`IgnoreSaveState`, `DeepClone`, plus the clone-rule hooks); a tool that drives the pipeline imports
`SpeedrunTool.SaveLoadControl` (`GetSlotName`, `SaveState`, `LoadState`, `ClearState`,
`ClearAllStates`, `SwitchSlot`, `IsSaved`). Freeze-free TAS save/load is the separate
`SpeedrunTool.TasAction` export (`SaveState(slot)`, `LoadState(slot)`, `ClearState(slot)`,
`TasIsSaved(slot)`, `OnTasDisableRun`), the surface CelesteTAS and TASHelper already import.
Benchmark/automation-only knobs (`SetPreCloneEnabled`, `SetAllowSaveLoadWhenWaiting`) live in a
separate `SpeedrunTool.Bench` export, so the public mod-facing contract stays small.

## Building

The mod builds with the .NET SDK (no Visual Studio required). Point `CelestePrefix` at a Celeste
installation that has Everest and the referenced assemblies:

```bash
dotnet build -c Release -p:CelestePrefix="/path/to/Celeste"
# optional: deploy the built mod straight into the game
dotnet build -c Release -p:CelestePrefix="/path/to/Celeste" -p:DeployDir="/path/to/Celeste/Mods/SpeedrunTool"
```

A release zip (same layout the old `toZip.cmd` produced: `everest.yaml` + `SpeedrunTool.dll` at the
zip root plus `Dialog/` and `Graphics/`) is made explicitly, not on every build:

```bash
dotnet build -c Release -p:CelestePrefix="/path/to/Celeste" -p:PackageMod=true -p:SrtPackageVersion=3.29.2
# -> dist/SpeedrunTool-3.29.2.zip
```

The version in `everest.yaml` remains the single source of truth; `SrtPackageVersion` only names the
release asset. Use a CI step (on a tag) to call this, so a debug build can never produce a release zip.

## Previews

![preview1](./Preview/preview1.jpg)

![preview2](./Preview/preview2.jpg)

## Acknowledgments

- [DemoJameson](https://github.com/DemoJameson) — creator and original maintainer of SpeedrunTool. Thanks for laying the foundation this project builds on.
- A huge shout-out to [Extremely OK Games, Ltd.](https://exok.com/) for designing [Celeste](http://www.celestegame.com/) , it has been my favorite platformer ever since.
- [Everest](https://everestapi.github.io/) – Celeste Mod Loader and modding API, making this Mod a reality.
- [Ahorn](https://github.com/CelestialCartographers/Ahorn) – Map maker and level editor, useful for identifying different entities in the game.
- [Power Up Audio](https://www.powerupaudio.com/) – Curated library of high-quality sound effects for games, used to acquire Celeste audio project
- [西瓜](https://space.bilibili.com/18705633), [buhbai](https://www.speedrun.com/user/buhbai), [Evansfight](https://www.speedrun.com/user/Evansfight), [Lev067](https://www.speedrun.com/user/Lev067), [sonicyellow](https://www.speedrun.com/user/sonicyellow), [nameguy](https://gamebanana.com/members/1653060) – Mod tester.
- [rjdimo](https://steamcommunity.com/id/rjdimo/) – Shameless self-promoting translator of this readme file.