using BepInEx.Configuration;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
namespace VPB
{
    class Settings
    {
        private static Settings instance;
        private static ConfigFile configFile;
        public static Settings Instance
        {
            get
            {
                if (instance == null) instance = new Settings();
                return instance;
            }
        }

        public static void SaveConfig()
        {
            if (configFile != null)
            {
                try
                {
                    configFile.Save();
                }
                catch (Exception ex)
                {
                    LogUtil.LogError("Failed to save config: " + ex.Message);
                }
            }
        }

        public ConfigEntry<string> UIKey;
        public ConfigEntry<string> GalleryKey;
        public ConfigEntry<string> CreateGalleryKey;
        public ConfigEntry<string> HubKey;
        public ConfigEntry<string> ClearConsoleKey;
        public ConfigEntry<string> BoneViewKey;
        public ConfigEntry<string> ToggleFixedGalleryKey;
        public ConfigEntry<float> UIScale;
        public ConfigEntry<Vector2> UIPosition;
        public ConfigEntry<bool> MiniMode;
        public ConfigEntry<Vector2> QuickMenuCreateGalleryPosDesktop;
        public ConfigEntry<Vector2> QuickMenuCreateGalleryPosVR;
        public ConfigEntry<Vector2> QuickMenuShowHidePosDesktop;
        public ConfigEntry<Vector2> QuickMenuShowHidePosVR;
        public ConfigEntry<bool> QuickMenuCreateGalleryUseSameInVR;
        public ConfigEntry<bool> QuickMenuShowHideUseSameInVR;
        public ConfigEntry<bool> QuickMenuCreateGalleryEnabled;
        public ConfigEntry<bool> QuickMenuShowHideEnabled;
        public ConfigEntry<bool> QuickMenuCreateGalleryAnchorBaselineMigrated;
        public ConfigEntry<bool> EnableZstdCompression;
        public ConfigEntry<int> ZstdCompressionLevel;
        public ConfigEntry<bool> DeleteOriginalCacheAfterCompression;
        public ConfigEntry<bool> Downscale8kTo4kBeforeZstdCache;
        public ConfigEntry<int> ThumbnailThreshold;
        public ConfigEntry<int> MaxLoaderThreads;
        public ConfigEntry<int> MaxThumbnailThreads;
        public ConfigEntry<int> MaxDeepScanWorkers;

        public ConfigEntry<string> LastGalleryPage;
        public ConfigEntry<int> TextureLogLevel;

        public ConfigEntry<bool> LogStartupDetails;
        public ConfigEntry<bool> VerboseLogging;
        public ConfigEntry<string> IndexDiagUidSubstring;
        public ConfigEntry<bool> LogStartupTiming;
        public ConfigEntry<bool> StartupDeferGallerySqlRebuild;
        public ConfigEntry<float> StartupDeferGallerySqlRebuildDelaySec;
        public ConfigEntry<bool> StartupSkipRedundantSyncVamX;
        public ConfigEntry<bool> StartupSkipGallerySqlRebuildIfValid;
        public ConfigEntry<bool> StartupPreferIncrementalGallerySqlIndex;
        public ConfigEntry<int> StartupIncrementalGallerySqlMaxDelta;
        public ConfigEntry<bool> StartupDeferDependencyGraphRebuild;
        public ConfigEntry<bool> StartupDeferPackageDeepScanUntilReady;
        public ConfigEntry<bool> StartupUseCachedVarPathInventory;
        public ConfigEntry<bool> StartupSkipBootstrapNativeRefresh;
        public ConfigEntry<bool> StartupSqlBatchCatMem;
        public ConfigEntry<bool> LoadParallelAssetBundles;
        public ConfigEntry<int> LoadParallelAssetBundleWorkers;
        public ConfigEntry<bool> LoadAttributeSlowFrames;
        public ConfigEntry<bool> LoadProfileScenePhases;
        public ConfigEntry<int> LoadProfileSlowFrameMs;
        public ConfigEntry<int> StartupSqlBatchCatMemRows;
        public ConfigEntry<bool> LogHubRequests;
        public ConfigEntry<bool> LogPerfTelemetry;
        public ConfigEntry<int> LogPerfTelemetryIntervalSeconds;
        public ConfigEntry<bool> LogPerfDiagnostics;
        public ConfigEntry<bool> PerfSilenceVaMPerfMon;
        public ConfigEntry<bool> PerfDetectGiveMeFpsConflict;
        public ConfigEntry<bool> PerfFastNativePackageRefresh;
        public ConfigEntry<bool> LogSavePerf;
        public ConfigEntry<bool> LogStateMachineApply;

        public ConfigEntry<string> HubHostedOption;
        public ConfigEntry<string> HubPayTypeFilter;
        public ConfigEntry<string> HubCategoryFilter;
        public ConfigEntry<string> HubCreatorFilter;
        public ConfigEntry<string> HubTagsFilter;
        public ConfigEntry<string> HubSearchText;
        public ConfigEntry<string> HubSortPrimary;
        public ConfigEntry<string> HubSortSecondary;
        public ConfigEntry<int> HubItemsPerPage;
        public ConfigEntry<int> HubCurrentPage;
        public ConfigEntry<bool> HubOnlyDownloadable;
        public ConfigEntry<bool> HubHideDownloaded;

        public ConfigEntry<bool> LogImageQueueEvents;
        public ConfigEntry<bool> LogVerboseUi;
        /// <summary>When true, logs every VPB.cfg Save/Load/TriggerChange with millisecond timings. When false, only logs if a step is unusually slow.</summary>
        public ConfigEntry<bool> LogConfigPerf;
        public ConfigEntry<bool> EnableUiTransparency;
        public ConfigEntry<float> UiTransparencyValue;
        public ConfigEntry<bool> ShowGalleryDuplicates;
        public ConfigEntry<bool> ShowGalleryIndexBuildOverlay;
        public ConfigEntry<bool> AutoPageEnabled;
        public ConfigEntry<bool> HideOldVersions;
        public ConfigEntry<bool> LoadDependenciesWithPackage;
        public ConfigEntry<bool> SyncRefreshOnPresetLoad;
        public ConfigEntry<bool> SkipPackageMorphRefreshOnClothingHairCatalog;
        public ConfigEntry<bool> PreferLightClothingHairCatalogBeforeNativeRefresh;
        public ConfigEntry<bool> HairSwapKeepVisibleUntilLoaded;
        public ConfigEntry<bool> ReturnToSceneViewOnStartup;
        public ConfigEntry<string> StartupScenePath;
        public ConfigEntry<bool> ForceLatestDependencies;
        public ConfigEntry<bool> ForceLatestAllDependencies;
        public ConfigEntry<string> ForceLatestDependencyPackageGroups;
        public ConfigEntry<string> ForceLatestDependencyIgnorePackageGroups;
        public ConfigEntry<bool> RespectPackageReferenceVersionOption;
        /// <summary>When true, always treat package refs as Exact (never upgrade versioned UIDs).</summary>
        public ConfigEntry<bool> ForceExactPackageVersions;
        public ConfigEntry<bool> PluginConsolidateCslist;

        internal static void Init(ConfigFile config)
        {
            Instance.Load(config);
        }
        private void Load(ConfigFile config)
        {
            configFile = config;
            UIKey = config.Bind<string>("UI", "UIKey", "Ctrl+V", "Shortcut key for Show/Hide Var Browser.");
            GalleryKey = config.Bind<string>("UI", "GalleryKey", "Ctrl+G", "Shortcut key for Show/Hide Gallery Panes.");
            CreateGalleryKey = config.Bind<string>("UI", "CreateGalleryKey", "Ctrl+N", "Shortcut key for Create Gallery Pane.");
            HubKey = config.Bind<string>("UI", "HubKey", "Ctrl+H", "Shortcut key for Open Hub Browser.");
            ClearConsoleKey = config.Bind<string>("UI", "ClearConsoleKey", "F2", "Shortcut key to clear the BepInEx console output.");
            BoneViewKey = config.Bind<string>("UI", "BoneViewKey", "F9", "Shortcut key to toggle Bone View mode (draws skeleton over characters).");
            ToggleFixedGalleryKey = config.Bind<string>("UI", "ToggleFixedGalleryKey", "B", "Shortcut key to toggle the fixed gallery menu open/closed.");
            UIScale = config.Bind<float>("UI", "Scale", 1.5f, "Set UI Scale.");
            UIPosition = config.Bind<Vector2>("UI", "Position", Vector2.zero, "Set UI Position.");
            MiniMode = config.Bind<bool>("UI", "MiniMode", false, "Set Mini Mode.");
            QuickMenuCreateGalleryPosDesktop = config.Bind<Vector2>("UI", "QuickMenuCreateGalleryPosDesktop", new Vector2(-515f, -12f), "Anchored position for Quick Menu Create Gallery button in Desktop mode.");
            QuickMenuCreateGalleryPosVR = config.Bind<Vector2>("UI", "QuickMenuCreateGalleryPosVR", new Vector2(-515f, -12f), "Anchored position for Quick Menu Create Gallery button in VR mode.");
            QuickMenuShowHidePosDesktop = config.Bind<Vector2>("UI", "QuickMenuShowHidePosDesktop", new Vector2(-470f, -216f), "Anchored position for Quick Menu Show/Hide button in Desktop mode.");
            QuickMenuShowHidePosVR = config.Bind<Vector2>("UI", "QuickMenuShowHidePosVR", new Vector2(-470f, -216f), "Anchored position for Quick Menu Show/Hide button in VR mode.");
            QuickMenuCreateGalleryUseSameInVR = config.Bind<bool>("UI", "QuickMenuCreateGalleryUseSameInVR", true, "Use the same Quick Menu Create Gallery position in VR as Desktop.");
            QuickMenuShowHideUseSameInVR = config.Bind<bool>("UI", "QuickMenuShowHideUseSameInVR", true, "Use the same Quick Menu Show/Hide position in VR as Desktop.");
            QuickMenuCreateGalleryEnabled = config.Bind<bool>("UI", "QuickMenuCreateGalleryEnabled", true, "Show the Quick Menu Create Gallery button.");
            QuickMenuShowHideEnabled = config.Bind<bool>("UI", "QuickMenuShowHideEnabled", true, "Show the Quick Menu Show/Hide button.");
            QuickMenuCreateGalleryAnchorBaselineMigrated = config.Bind<bool>("UI", "QuickMenuCreateGalleryAnchorBaselineMigrated", false, "Internal: set true after Quick Menu anchor baseline migration runs once.");
            EnableZstdCompression = config.Bind<bool>("Optimze", "EnableZstdCompression", true, "Enable Zstd compression for texture cache.");
            
            ZstdCompressionLevel = config.Bind<int>("Optimze", "ZstdCompressionLevel", 5, "Zstd compression level (1-22, higher = better compression but slower).");
            DeleteOriginalCacheAfterCompression = config.Bind<bool>("Optimze", "DeleteOriginalCacheAfterCompression", true, "Delete original .vamcache files after successful Zstd compression.");
            Downscale8kTo4kBeforeZstdCache = config.Bind<bool>("Optimze", "Downscale8kTo4kBeforeZstdCache", false, "Downscale 8K (8192x8192) textures to 4K before writing Zstd texture cache.");
            ThumbnailThreshold = config.Bind<int>("Optimze", "ThumbnailThreshold", 600, "Resolution threshold (width & height) below which a texture is considered a thumbnail and skipped by VPB optimizations.");
            MaxLoaderThreads = config.Bind<int>("Optimze", "MaxLoaderThreads", 0, "Concurrent image decode workers (full-res queue). 0 = auto: scales with ProcessorCount; lower cap when TurboJPEG path active.");
            MaxThumbnailThreads = config.Bind<int>("Optimze", "MaxThumbnailThreads", 0, "Concurrent thumbnail decode workers. 0 = auto: scales with ProcessorCount; lower cap when TurboJPEG path active.");
            MaxDeepScanWorkers = config.Bind<int>("Optimze", "MaxDeepScanWorkers", 0, "Parallel workers for deep VAR package scan (zip index). 0 = auto: min(ProcessorCount, 12); else clamped 1–32.");

            EnableUiTransparency = config.Bind<bool>("UI", "EnableUiTransparency", true, "Enable dynamic UI transparency (fade when idle).");
            UiTransparencyValue = config.Bind<float>("UI", "UiTransparencyValue", 0.5f, "Transparency level when idle (0.0 = Opaque, 1.0 = Invisible).");
            ShowGalleryDuplicates = config.Bind<bool>("UI", "ShowGalleryDuplicates", false, "Show every packaged copy of identical assets in all gallery windows.");
            ShowGalleryIndexBuildOverlay = config.Bind<bool>("UI", "ShowGalleryIndexBuildOverlay", true, "Show top progress banner while VAR packages are scanned and the gallery SQLite index is built at startup. Warns not to close VaM during first-time or full rebuild indexing.");
            AutoPageEnabled = config.Bind<bool>("UI", "AutoPageEnabled", false, "Enable Auto Paging in Gallery on scroll.");
            HideOldVersions = config.Bind<bool>("UI", "HideOldVersions", true, "Legacy cfg: hide older VAR versions (newest per Creator.Package). Default on. Synced with Filters → Old versions → Newest. Prefer the Filters UI; SQL uses pkg.is_newest when the index is ready.");
            LoadDependenciesWithPackage = config.Bind<bool>("Settings", "LoadDependenciesWithPackage", true, "When loading a package, also load all its dependencies.");
            SyncRefreshOnPresetLoad = config.Bind<bool>("Settings", "SyncRefreshOnPresetLoad", true, "On interactive preset apply (appearance/clothing/hair/plugin preset), run a synchronous coalesced native VaM FileManager.Refresh before VaM binds storables. Required for first-click preset apply to find morphs/clothing/hair from packages registered on demand. When false: coalesced native refresh only (~250ms delay) — first-click preset apply for on-demand packages may miss catalog entries until refresh completes; safe to disable if sync refresh causes stalls. No full VPB rescan on preset apply.");
            SkipPackageMorphRefreshOnClothingHairCatalog = config.Bind<bool>("Settings", "SkipPackageMorphRefreshOnClothingHairCatalog", true, "During on-demand clothing/hair catalog FileManager.Refresh, skip DAZ RefreshPackageMorphs. Avoids ~18s/person morph re-ingest (e.g. Naturalis/TittyMagic) when only clothing/hair packages were registered. Morph packages still trigger full morph refresh. Disable if new morphs from a clothing .var are missing after dress.");
            PreferLightClothingHairCatalogBeforeNativeRefresh = config.Bind<bool>("Settings", "PreferLightClothingHairCatalogBeforeNativeRefresh", true, "Before forced native FileManager.Refresh on clothing/hair apply, try DAZ RefreshClothingItems/RefreshHairItems on the target Person. If the clothing/hair param already exists, cancel the pending native refresh (avoids multi-second Person refresh × all atoms).");
            HairSwapKeepVisibleUntilLoaded = config.Bind<bool>("Helpers", "HairSwapKeepVisibleUntilLoaded", true, "During hair preset replace, keep previous hair visible until new hair finishes loading. Outgoing hair collisions are disabled first; outgoing mesh is hidden only after incoming hair is ready.");
            ReturnToSceneViewOnStartup = config.Bind<bool>("Helpers", "ReturnToSceneViewOnStartup", false, "On startup, skip VaM main menu (World UI) and return to scene view (same as Return To Scene View). Ignored when StartupScenePath is set — that scene loads instead.");
            StartupScenePath = config.Bind<string>("Helpers", "StartupScenePath", "", "Scene JSON path or package uid (Author.Pkg.N:/Saves/scene/....json) loaded once after World UI is ready. Empty = VaM main menu. Set from gallery: right-click one scene → Set as startup scene.");
            ForceLatestDependencies = config.Bind<bool>("Settings", "ForceLatestDependencies", false, "When resolving package dependencies, force certain dependency references to use the newest locally installed version.");
            ForceLatestAllDependencies = config.Bind<bool>("Settings", "ForceLatestAllDependencies", false, "Always use the newest installed version of every package a scene, preset or package depends on, instead of the exact version it names. Groups in ForceLatestDependencyIgnorePackageGroups are excluded. A pinned version is kept when the newest version lacks the requested file, when the item comes from that same package group, and when ForceExactPackageVersions is on. Never downgrades: an older installed version is not used in place of a newer missing one.");
            ForceLatestDependencyPackageGroups = config.Bind<string>("Settings", "ForceLatestDependencyPackageGroups", "", "Comma/space separated list of package groups (Author.Package) for which dependency version resolution should be forced to newest locally installed.");
            ForceLatestDependencyIgnorePackageGroups = config.Bind<string>("Settings", "ForceLatestDependencyIgnorePackageGroups", "", "Package groups (Author.Package) that keep their exact version when ForceLatestAllDependencies or ForceLatestDependencies is on. Mirrored from VPB plugin data file dependency_whitelist.json on every start; edit it in Gallery Settings > Package versions > Excluded packages, not here.");
            RespectPackageReferenceVersionOption = config.Bind<bool>("Settings", "RespectPackageReferenceVersionOption", true, "When true, honor meta.json standardReferenceVersionOption / scriptReferenceVersionOption (Exact, Minimum, Latest) when a pinned package version is missing. Exact pins that exist on disk are always kept.");
            ForceExactPackageVersions = config.Bind<bool>("Settings", "ForceExactPackageVersions", false, "When true, never rewrite versioned package paths (Author.Pkg.N) to a newer version — always use the exact pin. Overrides meta Latest/Minimum for missing-version fallback.");
            PluginConsolidateCslist = config.Bind<bool>("Settings", "PluginConsolidateCslist", true, "In the Plugins gallery category, hide .cs files that are referenced by a .cslist so each multi-file plugin shows as a single row (its .cslist). Standalone .cs files (not in any .cslist) always show. Turn off to see every individual .cs file.");

            TextureLogLevel = config.Bind<int>("Logging", "TextureLogLevel", 0, "0=off, 1=summary only, 2=verbose per-texture trace.");
            VerboseLogging = config.Bind<bool>("Logging", "VerboseLogging", false, "Include per-package logging detail and bypass exact-repeat suppression. Does not enable expensive diagnostics or change their switches.");
            LogImageQueueEvents = config.Bind<bool>("Logging", "LogImageQueueEvents", false, "Log IMGQ enqueue/dequeue events (very verbose).");
            LogVerboseUi = config.Bind<bool>("Logging", "LogVerboseUi", false, "Log verbose UI lifecycle messages (can be noisy).");
            LogConfigPerf = config.Bind<bool>("Logging", "LogConfigPerf", false, "Log VPB.cfg Save timing and each ConfigChanged subscriber. Set false after troubleshooting.");

            LogStartupDetails = config.Bind<bool>("Logging", "LogStartupDetails", false, "Log additional startup/patch/initialization details (can be noisy). Enable when troubleshooting.");
            IndexDiagUidSubstring = config.Bind<string>("Logging", "IndexDiagUidSubstring", "", "When set (e.g. RunRudolf.AlternativeFuta), emit [VPB.IndexDiag] logs for that package through disk scan, registry, SQLite index, and gallery listing. Empty = off.");
            LogStartupTiming = config.Bind<bool>("Logging", "LogStartupTiming", false, "Emit [VPB.Startup.Timing] milestones and a cold-start summary (native/VPB package refresh, SyncVamX, bootstrap). Also enabled when LogStartupDetails is true.");
            StartupDeferGallerySqlRebuild = config.Bind<bool>("Startup", "DeferGallerySqlRebuildUntilReady", true, "Defer full gallery SQLite index rebuild until World UI / startup-ready milestone. Speeds cold start; gallery SQL queries wait until rebuild runs.");
            StartupDeferGallerySqlRebuildDelaySec = config.Bind<float>("Startup", "DeferGallerySqlRebuildDelaySec", 2f, "Seconds after READY before deferred gallery SQLite rebuild starts (0 = immediate). Gives UI/gallery a short window on restored index.");
            StartupSkipRedundantSyncVamX = config.Bind<bool>("Startup", "SkipRedundantSyncVamXWhenAbsent", true, "When vamX is absent, skip expensive vamX bootstrap FileExists/on-demand work during startup. SyncVamX always runs so main-menu Create tiles stay correct.");
            StartupSkipGallerySqlRebuildIfValid = config.Bind<bool>("Startup", "SkipGallerySqlRebuildIfValid", true, "Skip full gallery SQLite rebuild when on-disk index meta matches current categories and package inventory (e.g. after sqlRestore).");
            StartupPreferIncrementalGallerySqlIndex = config.Bind<bool>("Startup", "PreferIncrementalGallerySqlIndex", true, "When package inventory changes by a small delta (Hub download, few adds/removes), patch the gallery SQLite index instead of DELETE+rebuild of all rows.");
            StartupIncrementalGallerySqlMaxDelta = config.Bind<int>("Startup", "IncrementalGallerySqlMaxDelta", 0, "Max package add+remove count for incremental SQL index (0 = auto: min(32, 20% of indexed packages)). Larger changes use full rebuild.");
            StartupDeferDependencyGraphRebuild = config.Bind<bool>("Startup", "DeferDependencyGraphRebuildUntilReady", true, "After init package scan, post FileManagerRefresh immediately and rebuild dependency graph/counts after READY (avoids ~20s blocking SQLite per-package reads on large libraries).");
            StartupDeferPackageDeepScanUntilReady = config.Bind<bool>("Startup", "DeferPackageDeepScanUntilReady", true, "When manifest/SQL cache is missing, register all .var paths immediately but defer per-package zip deep scan (DumpVarPackage) until World UI / startup-ready. Unblocks VPB UI on cold start without SQL; gallery SQL waits until scan completes.");
            StartupUseCachedVarPathInventory = config.Bind<bool>("Startup", "UseCachedVarPathInventory", true, "Skip recursive AddonPackages/AllPackages .var walks when SQLite path inventory validates (parallel stat checks). Saves ~15s on large libraries when packages unchanged.");
            StartupSkipBootstrapNativeRefresh = config.Bind<bool>("Startup", "SkipBootstrapNativeRefreshWhenUnchanged", true, "When VPB init already ran native FileManager.Refresh and .var path inventory is unchanged, skip the synchronous Refresh inside SuperController.SyncToKeyFile (Awake). Avoids redundant scan + OnPackageRefresh/SyncVamX stall.");
            StartupSqlBatchCatMem = config.Bind<bool>("Startup", "SqlBatchCatMemInserts", false, "During gallery SQLite rebuild, batch cat_mem INSERT statements instead of one row per Step(). Off by default (prepared inserts are faster on large libraries).");
            StartupSqlBatchCatMemRows = config.Bind<int>("Startup", "SqlBatchCatMemRows", 150, "Rows per batched cat_mem INSERT when SqlBatchCatMemInserts is enabled.");
            LoadParallelAssetBundles = config.Bind<bool>("SceneLoad", "ParallelAssetBundles", true, "Replace VaM's strictly-serial CUA asset-bundle queue (one bundle per frame, fully awaited) with a deduplicated parallel loader. Requests for the same path share one load instead of racing. Turn off to restore VaM's loader if custom assets misbehave.");
            LoadParallelAssetBundleWorkers = config.Bind<int>("SceneLoad", "ParallelAssetBundleWorkers", 3, "Concurrent asset-bundle loads. Loads from the same .var are still serialized (VaM shares one ZipFile handle per package).");
            LoadAttributeSlowFrames = config.Bind<bool>("SceneLoad", "AttributeSlowFrames", false, "DIAGNOSTIC. Patches Update/LateUpdate/FixedUpdate and coroutine MoveNext across VaM and every plugin assembly, then names slow methods during scene loads and sustained callback costs in 5-second session samples separated by 30-second cooldowns. Includes calls that throw; timings are inclusive across instances and nested calls overlap. Costs seconds of patching and per-call overhead. Full log detail alone does not enable this. Enable for a benchmark run, then turn back off.");
            LoadProfileScenePhases = config.Bind<bool>("SceneLoad", "ProfileScenePhases", false, "Emit a per-phase timing breakdown at the end of every scene load (Clear+Unload, Loading Atoms, Restoring Atoms, Post-Restore, Waiting Async Load), plus the slowest frames and the time spent inside VPB's own FileExists / OpenStream / GetVarFileEntry hooks. Cheap to run but writes to the log on every load; enable when investigating slow scene loads.");
            LoadProfileSlowFrameMs = config.Bind<int>("SceneLoad", "ProfileSlowFrameMs", 250, "Frames longer than this (ms) during a scene load are recorded with the phase they occurred in.");
            LogHubRequests = config.Bind<bool>("Logging", "LogHubRequests", false, "Log detailed Hub request timing and payload information (very verbose). Enable when troubleshooting Hub issues.");
            LogPerfTelemetry = config.Bind<bool>("Logging", "LogPerfTelemetry", false, "Emit a periodic VPB_PERF_TELEMETRY line with cache sizes, queue depths, panel scroll-listener counts, and heap stats. Enable when diagnosing progressive FPS degradation.");
            LogPerfTelemetryIntervalSeconds = config.Bind<int>("Logging", "LogPerfTelemetryIntervalSeconds", 30, "Seconds between VPB_PERF_TELEMETRY snapshots (clamped 1-30). Only used when LogPerfTelemetry is enabled.");
            LogPerfDiagnostics = config.Bind<bool>("Logging", "LogPerfDiagnostics", false, "Emit a 1Hz VPB.Diag line with per-frame call counters (quick-menu refresh, icon GO churn, gallery Update gating, pointer sibling reorders) plus one-shot transition logs for show/hide/menu-gate. Enable temporarily to pinpoint frame-cost hotspots; disable for normal use.");
            PerfSilenceVaMPerfMon = config.Bind<bool>("Performance", "SilenceVaMPerfMonOnPerfPreset", true, "When gallery perf preset P1/P2 is active, silence MeshVR PerfMon camera/pre update hooks (reduces overlay cost).");
            PerfDetectGiveMeFpsConflict = config.Bind<bool>("Performance", "DetectGiveMeFpsConflict", true, "Log a one-time warning if Redeyes GiveMeFPS session plugin is loaded alongside VPB perf presets.");
            PerfFastNativePackageRefresh = config.Bind<bool>("Performance", "FastNativePackageRefresh", true, "Reuse VaM's AddonPackages listing between package refreshes while folder timestamps are unchanged, and stop VaM from offering every scan-excluded package to the scan filter one by one. Saves roughly 0.3-0.5s on each package catalog refresh (scene loads, on-demand package loads) in large libraries. Turn off if packages copied into AddonPackages while VaM runs are not picked up by a rescan.");
            LogSavePerf = config.Bind<bool>("Logging", "LogSavePerf", false, "Log scene-save timing split: bridge prep vs native SaveScene invocation. Enable when diagnosing save-time regressions vs native VaM baseline.");
            LogStateMachineApply = config.Bind<bool>("Logging", "LogStateMachineApply", false, "Trace MacGruber StateMachine storable restore: Atom.Restore entry, Atom.RestoreFromLast match outcome, MVRPluginManager.CreateScriptController insideRestore field, JSONStorable.RestoreFromJSON payload size. Off by default. Enable only when investigating per-instance storable apply failures (ref. issue #52).");

            HubHostedOption = config.Bind<string>("HubBrowser", "HostedOption", "Hub And Dependencies", "Hub Browser: Hosted option filter.");
            HubPayTypeFilter = config.Bind<string>("HubBrowser", "PayTypeFilter", "All", "Hub Browser: Pay type filter.");
            HubCategoryFilter = config.Bind<string>("HubBrowser", "CategoryFilter", "All", "Hub Browser: Category filter.");
            HubCreatorFilter = config.Bind<string>("HubBrowser", "CreatorFilter", "All", "Hub Browser: Creator filter.");
            HubTagsFilter = config.Bind<string>("HubBrowser", "TagsFilter", "All", "Hub Browser: Tags filter.");
            HubSearchText = config.Bind<string>("HubBrowser", "SearchText", "", "Hub Browser: Search text.");
            HubSortPrimary = config.Bind<string>("HubBrowser", "SortPrimary", "Latest Update", "Hub Browser: Primary sort.");
            HubSortSecondary = config.Bind<string>("HubBrowser", "SortSecondary", "None", "Hub Browser: Secondary sort.");
            HubItemsPerPage = config.Bind<int>("HubBrowser", "ItemsPerPage", 48, "Hub Browser: Items per page.");
            HubCurrentPage = config.Bind<int>("HubBrowser", "CurrentPage", 1, "Hub Browser: Current page.");
            HubOnlyDownloadable = config.Bind<bool>("HubBrowser", "OnlyDownloadable", false, "Hub Browser: Only show downloadable resources.");
            HubHideDownloaded = config.Bind<bool>("HubBrowser", "HideDownloaded", false, "Hub Browser: Hide packages already downloaded to disk.");

            LastGalleryPage = config.Bind<string>("UI", "LastGalleryPage", "", "Last opened Gallery page.");

            DropOrphanedMpConfig(config);
        }

        private static void DropOrphanedMpConfig(ConfigFile config)
        {
            if (config == null) return;
            try
            {
                FieldInfo field = typeof(ConfigFile).GetField("OrphanedEntries", BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null) return;
                IDictionary orphans = field.GetValue(config) as IDictionary;
                if (orphans == null || orphans.Count == 0) return;

                List<object> drop = new List<object>();
                foreach (DictionaryEntry kv in orphans)
                {
                    ConfigDefinition def = kv.Key as ConfigDefinition;
                    if (def == null) continue;
                    if (string.Equals(def.Section, "Net", StringComparison.OrdinalIgnoreCase))
                        drop.Add(kv.Key);
                    else if (string.Equals(def.Section, "Pose", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(def.Key, "DualAnchorAtMe", StringComparison.OrdinalIgnoreCase))
                        drop.Add(kv.Key);
                }
                if (drop.Count == 0) return;
                for (int i = 0; i < drop.Count; i++)
                    orphans.Remove(drop[i]);
                config.Save();
            }
            catch
            {
            }
        }
    }
}
