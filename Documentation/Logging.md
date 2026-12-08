# VPB logging convention

Normal logs should explain what happened and what failed without listing every successful item. Verbose logs provide detail for investigation.

## What belongs in normal output

1. Failures, missing inputs, and missing dependencies, with package UID, path, and exception context where available.
2. Meaningful operation outcomes: what changed, counts, elapsed time, and result.
3. Startup identification and readiness, index summaries, migrations, and recovery decisions.
4. Batch summaries instead of one success line per package or file. Preserve individual failure identities outside any top-five summary.
5. Explicit diagnostics enabled through their own switches or diagnostic hotkeys.

Keep useful Info messages, including failures and operation results. Review each call by what it reports, not severity alone.

Per-item successes, intermediate phases, navigation traces, lookup detail, and routine image-load messages belong behind a detail guard. Distinguish attempts from completed work: starting registration does not mean a package was registered, moved, or installed.

## Writing log calls

Use existing `VPBLogger` module sources from `VPB.src.util`, such as `Files`, `Gallery`, `Hub`, or `Main`. Existing `LogUtil` wrappers also reach VPB logging.

Guard detail **before constructing messages**:

```csharp
if (VPBLogger.Verbose)
    VPBLogger.Files.LogInfo("Registered package: " + uid);
```

Use that success message only after registration succeeds. Keep operation calls, counters, state updates, and cleanup outside logging guards.

UI detail can also honor its existing diagnostic switch:

```csharp
if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true)
    VPBLogger.Gallery.LogInfo("Opened category: " + categoryName);
```

Hub request detail can honor `LogHubRequests`; preset/startup detail can honor `LogStartupDetails`. Preserve existing timing switches and diagnostic hotkeys. Do not make an explicitly enabled diagnostic depend on global verbose mode as well.

Background worker detail should read cached `VPBLogger.Verbose`. Do not query Unity objects or bind configuration merely to decide whether to log. The global verbose flag refreshes through the main-thread poll at most once per second.

Choose severity and in-game routing deliberately. `LogInfo` defaults to file-only routing; `LogMessage`, `LogWarning`, `LogError`, and `LogFatal` default to allowing in-game display. For a file-only failure:

```csharp
VPBLogger.Files.LogError("Package load failed: " + uid + " | " + ex, showInGame: false);
```

When cleaning up existing logs, preserve failure visibility and popup behavior. Do not move failures behind verbose or add popups as a side effect of changing severity.

## Configuration and automatic summaries

Normal mode is default in `BepInEx/config/VPB.cfg`:

```ini
[Logging]
VerboseLogging = false
```

Setting `VerboseLogging = true` restores guarded detail and bypasses the exact-repeat governor. It does not enable expensive profiling, queue probes, or every separate diagnostic switch. Those remain independent.

Users do not have to edit the file. Gallery → Settings → **Troubleshooting** exposes **Log detail** with three visible choices, this session's filename, **Copy this log** (the file path), **Show in folder**, and in VR **Copy log text**. A numbered recipe appears while Extra or Full is on. Point a user at the tab and the level, never at the config file.

| Level (UI) | Switches it sets |
|---|---|
| Normal | everything below off |
| Extra | `VerboseLogging`, `LogHubRequests`, `LogVerboseUi` |
| Full | the above plus `LogStartupDetails`, `LoadProfileScenePhases`, `LogPerfDiagnostics`, `LogPerfTelemetry`, `LogSavePerf` |

The level is derived from the entries rather than stored, so a hand-edited `VPB.cfg` still reads back as the nearest level, and re-selecting one normalises the whole set. Changing the level writes `VPB.cfg` immediately. Settings **Revert** restores the level that was in effect when the window opened. Close keeps the current level.

A footer chip (**Log Extra** / **Log Full**) stays visible on the gallery until Normal. Click it to reopen Troubleshooting.

Every level applies immediately, with one exception the UI handles for you: `LogStartupDetails` only affects a launch that has not happened yet. The panel captures whether it was on when the process started and shows a **Restart VaM to include it** row on Full until that is true. `LoadProfileScenePhases` is likewise read once, into `VamSceneLoadPhaseProfiler`, so applying a level re-runs `VamLoadPerfHooks.ApplySettings()` instead of asking for a restart.

When adding a switch to a level, check which kind it is: read live, read once into a cached flag that some `Apply*` call can refresh, or genuinely startup-only. Only the last deserves a restart hint.

Switches outside these levels — `TextureLogLevel`, `LogImageQueueEvents`, `LogStateMachineApply`, `LoadAttributeSlowFrames`, `IndexDiagUidSubstring`, and the interval and threshold numbers — stay config-file only. They are issue-specific or expensive enough to be worth dictating by hand.

For repeated events in normal mode:

- First 10 identical events pass within a 30-second window.
- Copy 11 produces one suppression notice; later omitted copies contribute to a count summary.
- Omitted totals emit on expiry, a later matching event, or logger flush at shutdown/teardown.
- Identity includes displayed source, severity, full message, and in-game routing. Different UIDs or paths remain distinct. Fatal always passes.
- State is bounded to 4,096 keys and 2,048 combined source/message characters per key. Oversized events and new keys at capacity pass unchanged. Unique-item floods still need caller-side guards or aggregation.

Suppression notices do not create repeated in-game popups.

Existing plugin-create statistics use one constant `plugin_create` key with sample count, failure count, and total/average/min/max milliseconds. Scene completion, periodic polling, and teardown each report and clear the collected samples. Do not label these as guaranteed whole-scene totals or add one metric key per plugin.

## Session files and limits

VPB writes `BepInEx/VPB/logs/VPB-<UTC>-<id>.log`. One process uses one filename, including plugin hard resets. Startup normally retains current session plus four previous sessions; locked files or filesystem failures can temporarily leave more.

Writer flushes every two seconds, immediately for Error/Fatal, and at shutdown/teardown. Abrupt termination can lose buffered tail data, pending repeat totals, and pending statistics. Flush does not guarantee survival of OS or hardware failure.

Only VPB-generated session files are pruned; shared `BepInEx/LogOutput.log` stays untouched. Capture starts with VPB's logger and includes VPB-routed events and Unity fault summaries. Use VaM's native log for output outside that coverage.

Source reference: [logger and routing](../src/util/VPBLogger.cs), [repeat governor](../src/util/VpbLogRepeatGovernor.cs), [session writer](../src/util/VpbSessionLog.cs).

## Runtime health diagnostics

Normal mode reports Unity errors, exceptions and assertions under `[VPB.Health]`. Fault summaries stay bounded and repeat-throttled at every log level.

Summaries reach the VPB session file, BepInEx output and the in-game message log without repeated splash popups. Verbose adds the first captured stack trace.

Callback profiling requires the separate `SceneLoad / AttributeSlowFrames` switch and adds instrumentation overhead. Full alone does not enable it.

Fault and timing reports help identify suspects, they do not establish the cause of a slowdown. Timings include nested work and all instances of a method, and exclude GPU time. `FAULT_QUIET` means no recent matching errors, not a confirmed fix.

## Morph catalogs

`[VPB.Morph]` reports patch availability and failures in normal mode. Verbose or the separate performance diagnostic switch adds catalog-refresh counts, native fallback reasons and append time. `no_baseline` means the bank must first complete a native rebuild. Package changes, ambiguous lookup names and active package formulas retain the native path. Favorite catalog and activation details use the same detail guard. These messages reach session files, BepInEx and the in-game message log.
