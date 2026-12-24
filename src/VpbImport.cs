using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SimpleJSON;
using UnityEngine;
using VPB.src.util;

namespace VPB
{
    internal enum VpbResourceType
    {
        Appearance,
        Clothing,
        Hair,
        Pose,
        ClothingItem,
        HairItem,
        Morphs,
        General,
        Skin,
        BreastPhysics,
        Glute,
        Plugins,
        CUA,
        Atoms
    }

    internal enum ClothingApplyMode
    {
        Keep,
        Replace,
        Merge,
        ClothingOnly,
        MergeOutfit
    }

    internal enum AppearanceOutfitPickKind
    {
        Clothing = 0,
        Hair = 1,
        Skin = 2
    }

    internal sealed class AppearanceOutfitPickItem
    {
        public string Uid;
        public string DisplayName;
        public string CategoryLabel;
        public AppearanceOutfitPickKind Kind;
    }

    internal static class VpbImport
    {
        internal static bool KeepClothingAppearanceLoadActive { get; private set; }

        public static void LoadPreset(
            FileEntry sourceEntry,
            Atom targetAtom,
            VpbResourceType resourceType,
            ClothingApplyMode clothingMode,
            JSONClass presetJC = null,
            bool suppressRoot = false,
            string storableNameOverride = null,
            bool skipDependencyPrewarm = false,
            bool updateLastRestoredData = true,
            bool? suppressScaleChange = null,
            bool sourcePrepared = false)
        {
            bool probe = resourceType == VpbResourceType.Appearance;
            if (probe)
            {
                AppearanceApplyProbe.Begin("VpbImport.Appearance",
                    "atom=" + (targetAtom != null ? targetAtom.uid : "null")
                    + " mode=" + clothingMode
                    + " entry=" + (sourceEntry != null ? (sourceEntry.Uid ?? sourceEntry.Path) : "(inline)")
                    + " skipPrewarm=" + (skipDependencyPrewarm ? 1 : 0));
            }

            bool enteredBlocking = false;
            try
            {
                VpbProgressService.EnterBlocking(
                    BlockingTitleForResource(resourceType),
                    "VaM may freeze — applying…");
                enteredBlocking = true;
            }
            catch { }

            bool referrerPushed = BeginForceLatestReferrer(sourceEntry);
            try
            {
                LoadPresetCore(sourceEntry, targetAtom, resourceType, clothingMode, presetJC,
                    suppressRoot, storableNameOverride, skipDependencyPrewarm,
                    updateLastRestoredData, suppressScaleChange, probe, sourcePrepared);
            }
            finally
            {
                if (referrerPushed)
                {
                    try { PackageReferenceVersionResolver.EndReferrerContext(); } catch { }
                }
                if (enteredBlocking)
                {
                    try { VpbProgressService.ExitBlocking(); } catch { }
                }
            }
        }

        private static bool BeginForceLatestReferrer(FileEntry sourceEntry)
        {
            if (sourceEntry == null || !FileManager.IsForceLatestAllEnabled()) return false;
            try
            {
                string uid = PackageReferenceVersionResolver.TryExtractPackageUid(sourceEntry.Uid ?? sourceEntry.Path);
                if (string.IsNullOrEmpty(uid)) return false;
                PackageReferenceVersionResolver.BeginReferrerContext(uid);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string BlockingTitleForResource(VpbResourceType resourceType)
        {
            switch (resourceType)
            {
                case VpbResourceType.Appearance: return "Applying appearance";
                case VpbResourceType.Clothing:
                case VpbResourceType.ClothingItem: return "Applying clothing";
                case VpbResourceType.Hair:
                case VpbResourceType.HairItem: return "Applying hair";
                case VpbResourceType.Pose: return "Applying pose";
                case VpbResourceType.Morphs: return "Applying morphs";
                case VpbResourceType.Skin: return "Applying skin";
                default: return "Applying preset";
            }
        }

        private static void LoadPresetCore(
            FileEntry sourceEntry,
            Atom targetAtom,
            VpbResourceType resourceType,
            ClothingApplyMode clothingMode,
            JSONClass presetJC,
            bool suppressRoot,
            string storableNameOverride,
            bool skipDependencyPrewarm,
            bool updateLastRestoredData,
            bool? suppressScaleChange,
            bool probe, bool sourcePrepared)
        {
            if (targetAtom == null)
            {
                LogUtil.LogWarning("VpbImport.LoadPreset: targetAtom is null; aborting.");
                if (probe) AppearanceApplyProbe.End("abort", "targetAtom=null");
                return;
            }

            if (sourceEntry == null && presetJC == null)
            {
                LogUtil.LogWarning("VpbImport.LoadPreset: both sourceEntry and presetJC are null; aborting.");
                if (probe) AppearanceApplyProbe.End("abort", "no source");
                return;
            }

            JSONClass preset = null;
            if (presetJC != null)
            {
                preset = presetJC;
            }
            else if (sourceEntry != null)
            {
                try
                {
                    if (probe) AppearanceApplyProbe.Phase("read_json_start");
                    string presetJson = FileManager.ReadAllText(sourceEntry);
                    preset = JSON.Parse(presetJson) as JSONClass;
                    if (probe) AppearanceApplyProbe.Phase("read_json_done",
                        "chars=" + (presetJson != null ? presetJson.Length : 0));
                }
                catch (Exception ex)
                {
                    LogUtil.LogWarning($"VpbImport.LoadPreset: failed to load preset from sourceEntry: {ex.Message}");
                    if (probe) AppearanceApplyProbe.Fail("read_json", ex);
                    if (probe) AppearanceApplyProbe.End("abort", "read_json");
                    return;
                }
            }

            if (preset == null)
            {
                LogUtil.LogWarning("VpbImport.LoadPreset: preset is null after resolution; aborting.");
                if (probe) AppearanceApplyProbe.End("abort", "preset=null");
                return;
            }

            if (probe) AppearanceApplyProbe.Phase("preset_summary", AppearanceApplyProbe.SummarizePreset(preset));

            bool importsMorphs = resourceType == VpbResourceType.Appearance || resourceType == VpbResourceType.Morphs
                || (resourceType == VpbResourceType.General && storableNameOverride == "MorphPresets");
            bool presetClonedForOwnerlessMorphs = false;
            if (!sourcePrepared && importsMorphs
                && sourceEntry != null
                && !UI.IsLikelyVarPackageReference(UI.NormalizePath(sourceEntry.Uid)))
            {
                if (presetJC != null)
                {
                    preset = CloneJsonClassStatic(preset);
                    presetClonedForOwnerlessMorphs = true;
                }
                try
                {
                    List<string> inferredMorphOwners = VarPresetPathFixups.ResolveOwnerlessMorphPaths(preset);
                    if (probe) AppearanceApplyProbe.Phase("morph_owner_fixups",
                        "owners=" + inferredMorphOwners.Count);
                }
                catch (Exception ex)
                {
                    LogUtil.LogWarning("VpbImport.LoadPreset: ownerless morph resolution failed: " + ex.Message);
                    if (probe) AppearanceApplyProbe.Warn("morph_owner_fixups: " + ex.Message);
                }
            }

            if (sourceEntry != null && !skipDependencyPrewarm)
            {
                try
                {
                    if (probe) AppearanceApplyProbe.Phase("ensure_installed_start");
                    List<string> movedUids = null;
                    bool ensured = UI.EnsureInstalled(sourceEntry, movedUids);
                    if (ensured)
                    {
                        if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log("[VpbImport] Dependencies ensured installed.");
                    }
                    if (probe) AppearanceApplyProbe.Phase("ensure_installed_done", "ensured=" + (ensured ? 1 : 0));
                }
                catch (Exception ex)
                {
                    LogUtil.LogWarning($"VpbImport.LoadPreset: EnsureInstalled failed: {ex.Message}");
                    if (probe) AppearanceApplyProbe.Warn("EnsureInstalled: " + ex.Message);
                }

                try
                {
                    if (probe) AppearanceApplyProbe.Phase("prewarm_start");
                    int prewarmed = SceneLoadingUtils.PrewarmOnDemandPackagesForEntry(sourceEntry, sourceEntry.Uid);
                    if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log($"[VpbImport] Prewarm complete: {prewarmed} packages.");
                    if (probe) AppearanceApplyProbe.Phase("prewarm_done", "packages=" + prewarmed);
                }
                catch (Exception ex)
                {
                    LogUtil.LogWarning($"VpbImport.LoadPreset: PrewarmOnDemandPackagesForEntry failed: {ex.Message}");
                    if (probe) AppearanceApplyProbe.Warn("prewarm: " + ex.Message);
                }
            }

            // Must run after prewarm and before LoadPresetFromJSON.
            if (!skipDependencyPrewarm)
            {
                try
                {
                    if (probe) AppearanceApplyProbe.Phase("flush_refresh_start",
                        VamOnDemandLoader.DescribePendingCatalogRefreshForProbe());
                    bool ran = VamOnDemandLoader.ForceRunPendingCoalescedVamRefresh("vpb_import_prewarm_flush");
                    if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log("[VpbImport] Coalesced refresh flushed.");
                    if (probe) AppearanceApplyProbe.Phase("flush_refresh_done", "ran=" + (ran ? 1 : 0));
                }
                catch (Exception ex)
                {
                    LogUtil.LogWarning($"VpbImport.LoadPreset: ForceRunPendingCoalescedVamRefresh failed: {ex.Message}");
                    if (probe) AppearanceApplyProbe.Fail("flush_refresh", ex);
                }
            }

            // Appearance / Morphs: ensure package morphs are in DAZ banks before LoadPresetFromJSON.
            if (importsMorphs)
            {
                try
                {
                    if (probe) AppearanceApplyProbe.Phase("morph_ingest_start",
                        VamOnDemandLoader.DescribePendingCatalogRefreshForProbe());
                    string morphProbeJson = null;
                    if (preset != null)
                    {
                        try { morphProbeJson = JsonSerializationUtil.Serialize(preset, 1 << 20); }
                        catch { morphProbeJson = null; }
                    }
                    // A morph merge keeps every value the slice does not name, so the zeroing that precedes a replace must not run.
                    bool mergesMorphs = clothingMode == ClothingApplyMode.Merge && (resourceType == VpbResourceType.Morphs
                        || (resourceType == VpbResourceType.General && storableNameOverride == "MorphPresets"));
                    bool morphChanged = VamOnDemandLoader.EnsurePackageMorphsIngestedIfNeeded(
                        targetAtom,
                        morphProbeJson,
                        "VpbImport." + resourceType,
                        mergesMorphs ? (bool?)false : null);
                    if (probe) AppearanceApplyProbe.Phase("morph_ingest_done", "changed=" + (morphChanged ? 1 : 0));
                }
                catch (Exception ex)
                {
                    LogUtil.LogWarning("VpbImport.LoadPreset: EnsurePackageMorphsIngested failed: " + ex.Message);
                    if (probe) AppearanceApplyProbe.Warn("morph_ingest: " + ex.Message);
                }
            }

            if (!sourcePrepared && resourceType == VpbResourceType.Appearance && sourceEntry != null)
            {
                if (presetJC != null && !presetClonedForOwnerlessMorphs)
                    preset = CloneJsonClassStatic(preset);
                VarPresetPathFixups.Apply(preset, UI.NormalizePath(sourceEntry.Uid));
                if (probe) AppearanceApplyProbe.Phase("path_fixups_done");
            }

            switch (resourceType)
            {
                case VpbResourceType.Appearance:
                {
                    try
                    {
                        if (probe) AppearanceApplyProbe.Phase("appearance_dispatch", "clothingMode=" + clothingMode);

                        bool doSuppressScale = suppressScaleChange ?? (VPBConfig.Instance != null && VPBConfig.Instance.SuppressAppearanceScaleChange);
                        if (doSuppressScale)
                        {
                            bool patched = AppearancePresetSuppress.PatchScaleToTargetCurrent(preset, targetAtom);
                            if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log($"[VPB Scale] core suppress=ON patched={patched}");
                            if (probe) AppearanceApplyProbe.Phase("scale_patch", "patched=" + (patched ? 1 : 0));
                        }

                        // Keep live pose: snapshot → strip look pose/controllers → restore after load.
                        List<JSONClass> livePoseSnap = null;
                        bool fullLookApply = clothingMode != ClothingApplyMode.ClothingOnly
                            && clothingMode != ClothingApplyMode.MergeOutfit;
                        if (fullLookApply && targetAtom.type == "Person")
                        {
                            livePoseSnap = AppearancePresetSuppress.CaptureLivePoseStorables(targetAtom);
                            int stripped = AppearancePresetSuppress.StripPoseStorables(preset);
                            if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log("[VPB] Appearance: pose snap="
                                + (livePoseSnap != null ? livePoseSnap.Count : 0)
                                + " stripped=" + stripped);
                            AppearancePresetSuppress.BeginPosePreserve(targetAtom, livePoseSnap, seconds: 8f);
                            if (probe) AppearanceApplyProbe.Phase("pose_preserve",
                                "snap=" + (livePoseSnap != null ? livePoseSnap.Count : 0) + " stripped=" + stripped);
                        }
                        else
                        {
                            int strippedOnly = AppearancePresetSuppress.StripPoseStorables(preset);
                            if (probe) AppearanceApplyProbe.Phase("pose_strip_only", "stripped=" + strippedOnly);
                        }

                        JSONStorable presetStorable = targetAtom.GetStorableByID("AppearancePresets");
                        if (presetStorable == null)
                        {
                            LogUtil.LogWarning("VpbImport: AppearancePresets storable not found on target atom; aborting.");
                            if (probe) AppearanceApplyProbe.End("abort", "no AppearancePresets storable");
                            return;
                        }
                        MeshVR.PresetManager presetManager = presetStorable.GetComponentInChildren<MeshVR.PresetManager>();
                        if (presetManager == null)
                        {
                            LogUtil.LogWarning("VpbImport: PresetManager not found in AppearancePresets storable; aborting.");
                            if (probe) AppearanceApplyProbe.End("abort", "no PresetManager");
                            return;
                        }
                        if (probe) AppearanceApplyProbe.Phase("preset_manager_ok");

                        // Suppress loadPresetOnSelect so internal callbacks don't auto-trigger a second load.
                        JSONStorableBool lpos = presetStorable.GetBoolJSONParam("loadPresetOnSelect");
                        bool lposPre = lpos != null ? lpos.val : false;
                        JSONStorableString psName = presetStorable.GetStringJSONParam("presetName");
                        string psNamePre = psName != null ? psName.val : "";
                        if (lpos != null) lpos.val = false;

                        // Suppress PosePresets loadPresetOnSelect so appearance loads do not re-apply a browse-path pose.
                        JSONStorable poseStorable = targetAtom.GetStorableByID("PosePresets");
                        JSONStorableBool poseLpos = poseStorable != null ? poseStorable.GetBoolJSONParam("loadPresetOnSelect") : null;
                        bool poseLposPre = poseLpos != null ? poseLpos.val : false;
                        if (poseLpos != null) poseLpos.val = false;

                        string sourcePath = sourceEntry != null ? sourceEntry.Uid : "";

                        if (clothingMode == ClothingApplyMode.MergeOutfit)
                        {
                            if (probe) AppearanceApplyProbe.Phase("merge_outfit_start");
                            MergeAppearanceOutfitItems(sourceEntry, targetAtom, selectedUids: null, presetJC: preset);
                            if (lpos != null) lpos.val = lposPre;
                            if (psName != null) psName.val = psNamePre;
                            if (poseLpos != null) poseLpos.val = poseLposPre;
                            if (probe) AppearanceApplyProbe.End("ok", "MergeOutfit");
                            break;
                        }

                        if (clothingMode == ClothingApplyMode.ClothingOnly)
                        {
                            if (probe) AppearanceApplyProbe.Phase("clothing_only_start");
                            JSONClass keepCosmetics = null;
                            try
                            {
                                JSONArray dump = new JSONArray();
                                targetAtom.Store(dump, true, true);
                                if (dump.Count > 0) keepCosmetics = dump[0].AsObject;
                            }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: ClothingOnly current-clothing capture failed: {ex.Message}"); }

                            JSONClass slice = BuildClothingOnlyPresetSlice(preset, keepCosmetics);
                            if (slice == null)
                            {
                                LogUtil.LogWarning("VpbImport: ClothingOnly slice empty; source preset has no garment storables.");
                                if (lpos != null) lpos.val = lposPre;
                                if (psName != null) psName.val = psNamePre;
                                if (poseLpos != null) poseLpos.val = poseLposPre;
                                if (probe) AppearanceApplyProbe.End("abort", "ClothingOnly empty slice");
                                break;
                            }

                            try { DumpOutfitOnlyDiag(preset, keepCosmetics, slice); }
                            catch (Exception ex) { LogUtil.LogWarning($"[VPB OutfitDiag] dump failed: {ex.Message}"); }

                            MeshVR.PresetManager clothingPM = null;
                            JSONStorable clothingPresetStorable = targetAtom.GetStorableByID("ClothingPresets");
                            if (clothingPresetStorable != null)
                                clothingPM = clothingPresetStorable.GetComponentInChildren<MeshVR.PresetManager>();
                            if (clothingPM == null)
                            {
                                LogUtil.LogWarning("VpbImport: ClothingPresets PresetManager not found; aborting ClothingOnly.");
                                if (lpos != null) lpos.val = lposPre;
                                if (psName != null) psName.val = psNamePre;
                                if (poseLpos != null) poseLpos.val = poseLposPre;
                                if (probe) AppearanceApplyProbe.End("abort", "no ClothingPresets PM");
                                break;
                            }

                            PresetParamsSnapshot clothingSnap = CapturePresetParamsSnapshot(targetAtom, "ClothingPresets");
                            MaybeSetLastRestoredData(targetAtom, slice, updateLastRestoredData);

                            try
                            {
                                if (!string.IsNullOrEmpty(sourcePath))
                                    MVR.FileManagement.FileManager.PushLoadDirFromFilePath(UI.NormalizePath(sourcePath));
                                if (probe) AppearanceApplyProbe.Phase("clothing_only_LoadPresetFromJSON_start");
                                InvokeLoadPresetFromJSON(clothingPM, slice, mergeLoad: false);
                                if (probe) AppearanceApplyProbe.Phase("clothing_only_LoadPresetFromJSON_done");
                            }
                            finally
                            {
                                if (!string.IsNullOrEmpty(sourcePath))
                                    MVR.FileManagement.FileManager.PopLoadDir();
                                RestorePresetParamsSnapshot(targetAtom, clothingSnap);
                                if (lpos != null) lpos.val = lposPre;
                                if (psName != null) psName.val = psNamePre;
                                if (poseLpos != null) poseLpos.val = poseLposPre;
                            }

                            TryApplyPluginsFromSource(presetManager, preset);

                            try { DAZClothingHook.ScheduleAtomCustomTextureResync(targetAtom); }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: clothing custom texture resync schedule failed: {ex.Message}"); }

                            if (targetAtom.type == "Person")
                            {
                                try { SceneLoadingUtils.SchedulePostPersonApplyFixup(targetAtom); }
                                catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Post-apply fixup failed: {ex.Message}"); }
                            }
                            if (probe) AppearanceApplyProbe.End("ok", "ClothingOnly");
                            break;
                        }

                        if (clothingMode == ClothingApplyMode.Replace)
                        {
                            try { ClearUnlockedClothingAndHair(targetAtom); }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Replace pre-cleanup failed: {ex.Message}"); }
                            if (probe) AppearanceApplyProbe.Phase("replace_clear_clothing_done");
                        }

                        // Keep: lock ClothingPresets PMC so VaM's preset loader skips clothing storables during the load.
                        PresetLockStore lockStore = null;
                        List<JSONClass> keepClothingMaterialSnapshots = null;
                        lockStore = new PresetLockStore();
                        bool lockClothing = clothingMode == ClothingApplyMode.Keep && targetAtom.type == "Person";
                        lockStore.StorePresetLocks(targetAtom, clearAllLocks: true, lockClothingPreset: lockClothing, lockMorphPreset: false, lockPosePreset: true);
                        if (probe) AppearanceApplyProbe.Phase("locks_stored", "lockClothing=" + (lockClothing ? 1 : 0));

                        if (lockClothing)
                        {
                            // Non-merge appearance loads reset unlisted material storables even when clothing selection is locked.
                            try { keepClothingMaterialSnapshots = ClothingLoadingUtils.CaptureActiveClothingStorableSnapshots(targetAtom); }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Keep clothing material snapshot failed: {ex.Message}"); }
                        }

                        bool mergeLoad = clothingMode == ClothingApplyMode.Merge;
                        MaybeSetLastRestoredData(targetAtom, preset, updateLastRestoredData);

                        if (!mergeLoad)
                        {
                            try
                            {
                                VamOnDemandLoader.ResetAppearanceMorphValues(targetAtom, "VpbImport.Appearance_pre_apply");
                                if (probe) AppearanceApplyProbe.Phase("morph_reset_pre_apply");
                            }
                            catch (Exception ex)
                            {
                                LogUtil.LogWarning("VpbImport: ResetAppearanceMorphValues failed: " + ex.Message);
                                if (probe) AppearanceApplyProbe.Warn("morph_reset: " + ex.Message);
                            }
                        }

                        try
                        {
                            if (!string.IsNullOrEmpty(sourcePath))
                                MVR.FileManagement.FileManager.PushLoadDirFromFilePath(UI.NormalizePath(sourcePath));
                            if (probe) AppearanceApplyProbe.Phase("LoadPresetFromJSON_start",
                                "mergeLoad=" + (mergeLoad ? 1 : 0) + " " + AppearanceApplyProbe.SummarizePreset(preset));
                            KeepClothingAppearanceLoadActive = lockClothing;
                            InvokeLoadPresetFromJSON(presetManager, preset, mergeLoad);
                            if (probe) AppearanceApplyProbe.Phase("LoadPresetFromJSON_done");

                            if (!mergeLoad)
                            {
                                try
                                {
                                    VamOnDemandLoader.UnloadInactiveDemandMorphs(targetAtom, "VpbImport.Appearance_post_apply");
                                    if (probe) AppearanceApplyProbe.Phase("morph_unload_demand");
                                }
                                catch (Exception ex)
                                {
                                    LogUtil.LogWarning("VpbImport: UnloadInactiveDemandMorphs failed: " + ex.Message);
                                }
                            }
                        }
                        finally
                        {
                            KeepClothingAppearanceLoadActive = false;
                            if (!string.IsNullOrEmpty(sourcePath))
                                MVR.FileManagement.FileManager.PopLoadDir();
                            if (lpos != null) lpos.val = lposPre;
                            if (psName != null) psName.val = psNamePre;
                            if (poseLpos != null) poseLpos.val = poseLposPre;
                            if (lockStore != null) lockStore.RestorePresetLocks(targetAtom);
                        }

                        if (keepClothingMaterialSnapshots != null && keepClothingMaterialSnapshots.Count > 0)
                        {
                            try { ClothingLoadingUtils.RestoreClothingStorableSnapshots(targetAtom, keepClothingMaterialSnapshots); }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Keep clothing material restore failed: {ex.Message}"); }
                        }

                        // Force live pose back once (no per-frame RestoreFromJSON spam).
                        if (livePoseSnap != null && livePoseSnap.Count > 0)
                        {
                            try
                            {
                                int n = AppearancePresetSuppress.RestoreLivePoseStorables(targetAtom, livePoseSnap);
                                if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log("[VPB] Appearance: restored live pose controllers=" + n + " (immediate)");
                                if (probe) AppearanceApplyProbe.Phase("pose_restore", "controllers=" + n);
                            }
                            catch (Exception ex) { LogUtil.LogWarning("VpbImport: live pose restore failed: " + ex.Message); }
                            try
                            {
                                if (SuperController.singleton != null)
                                    SuperController.singleton.StartCoroutine(
                                        AppearancePresetSuppress.RestoreLivePoseDeferred(targetAtom, livePoseSnap, frames: 3));
                            }
                            catch (Exception ex) { LogUtil.LogWarning("VpbImport: deferred pose restore failed: " + ex.Message); }
                        }

                        if (clothingMode != ClothingApplyMode.Keep)
                        {
                            try { DAZClothingHook.ScheduleAtomCustomTextureResync(targetAtom); }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: clothing custom texture resync schedule failed: {ex.Message}"); }
                        }

                        if (targetAtom.type == "Person")
                        {
                            try { SceneLoadingUtils.SchedulePostPersonApplyFixup(targetAtom); }
                            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Post-apply fixup failed: {ex.Message}"); }
                        }
                        if (probe) AppearanceApplyProbe.End("ok", "fullLook mode=" + clothingMode);
                    }
                    catch (Exception ex)
                    {
                        LogUtil.LogError($"VpbImport: Appearance dispatch caught exception: {ex.Message}");
                        if (probe) AppearanceApplyProbe.Fail("appearance_dispatch", ex);
                        if (probe) AppearanceApplyProbe.End("exception", ex.Message);
                    }
                    break;
                }

                case VpbResourceType.Clothing:
                {
                    try
                    {
                        if (!ApplyPresetToStorable(targetAtom, "ClothingPresets", "ClothingPresets", "Clothing preset", preset,
                            clothingMode == ClothingApplyMode.Merge, sourceEntry, updateLastRestoredData))
                            return;

                        try { DAZClothingHook.ScheduleAtomCustomTextureResync(targetAtom); }
                        catch (Exception ex) { LogUtil.LogWarning($"VpbImport: clothing custom texture resync schedule failed: {ex.Message}"); }
                    }
                    catch (Exception ex)
                    {
                        LogUtil.LogError($"VpbImport: Clothing dispatch caught exception: {ex.Message}");
                    }
                    break;
                }

                case VpbResourceType.Pose:
                {
                    try
                    {
                        if (preset["atoms"] != null)
                        {
                            JSONClass extracted = ExtractAtomFromSceneHelper(preset, "Person");
                            if (extracted != null)
                            {
                                preset = extracted;
                                if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log("[VpbImport] Pose dispatch: extracted Person atom from scene dump.");
                            }
                        }

                        if (suppressRoot)
                        {
                            CleanPresetsHelper(preset);
                            if (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true) LogUtil.Log("[VpbImport] Pose dispatch: suppressRoot stripping applied.");
                        }

                        EnsurePrimaryPoseControlStatesHelper(preset);

                        VPB.src.util.PoseImportDiagnostics.CaptureSource(preset, targetAtom != null ? targetAtom.uid : null);

                        ApplyPresetToStorable(targetAtom, "PosePresets", "PosePresets", "Pose preset", preset,
                            clothingMode == ClothingApplyMode.Merge, sourceEntry, updateLastRestoredData);
                    }
                    catch (Exception ex)
                    {
                        LogUtil.LogError($"VpbImport: Pose dispatch caught exception: {ex.Message}");
                    }
                    break;
                }

                case VpbResourceType.Hair:
                {
                    try
                    {
                        ApplyPresetToStorable(targetAtom, "HairPresets", "HairPresets", "Hair preset", preset,
                            clothingMode == ClothingApplyMode.Merge, sourceEntry, updateLastRestoredData);
                    }
                    catch (Exception ex)
                    {
                        LogUtil.LogError($"VpbImport: Hair dispatch caught exception: {ex.Message}");
                    }
                    break;
                }

                case VpbResourceType.ClothingItem:
                {
                    // Item-level paths convert .vam/.vab to preset JSON before apply; use Clothing branch instead.
                    LogUtil.LogWarning("VpbImport: ClothingItem not yet implemented");
                    return;
                }

                case VpbResourceType.HairItem:
                {
                    // Item-level paths convert .vam/.vab to preset JSON before apply; use Hair branch instead.
                    LogUtil.LogWarning("VpbImport: HairItem not yet implemented");
                    return;
                }

                case VpbResourceType.Morphs:
                {
                    LogUtil.LogWarning("VpbImport: Morphs not yet implemented");
                    return;
                }

                case VpbResourceType.General:
                {
                    try
                    {
                        if (string.IsNullOrEmpty(storableNameOverride))
                        {
                            LogUtil.LogWarning("VpbImport: General dispatch requires storableNameOverride; aborting.");
                            return;
                        }

                        ApplyPresetToStorable(targetAtom, storableNameOverride, "'" + storableNameOverride + "'", "Generic '" + storableNameOverride + "' preset", preset,
                            clothingMode == ClothingApplyMode.Merge, sourceEntry, updateLastRestoredData, applyManagerOptions: true);
                    }
                    catch (Exception ex)
                    {
                        LogUtil.LogError($"VpbImport: General dispatch caught exception: {ex.Message}");
                    }
                    break;
                }

                default:
                {
                    LogUtil.LogWarning($"VpbImport: Unknown resource type {resourceType}; aborting.");
                    return;
                }
            }
        }

        private static bool ApplyPresetToStorable(Atom targetAtom, string storableName, string storableLabel, string appliedLabel,
            JSONClass preset, bool mergeLoad, FileEntry sourceEntry, bool updateLastRestoredData, bool applyManagerOptions = false)
        {
            JSONStorable presetStorable = targetAtom.GetStorableByID(storableName);
            if (presetStorable == null)
            {
                LogUtil.LogWarning($"VpbImport: {storableLabel} storable not found on target atom; aborting.");
                return false;
            }

            MeshVR.PresetManager presetManager = presetStorable.GetComponentInChildren<MeshVR.PresetManager>();
            if (presetManager == null)
            {
                LogUtil.LogWarning($"VpbImport: PresetManager not found in {storableLabel} storable; aborting.");
                return false;
            }

            string sourcePath = sourceEntry != null ? sourceEntry.Uid : "";

            // PresetManager.LoadPresetFromJSON overwrites the storable's "storable" lock-state child plus loadPresetOnSelect/presetName.
            PresetParamsSnapshot snap = CapturePresetParamsSnapshot(targetAtom, storableName);

            bool includeAppearance = presetManager.includeAppearance;
            bool includePhysical = presetManager.includePhysical;
            bool includeOptional = presetManager.includeOptional;
            JSONClass options = applyManagerOptions ? FindPresetOptions(preset, storableName) : null;
            JSONClass loadPreset = preset;
            if (mergeLoad && storableName == "PluginPresets")
            {
                JSONStorable manager = targetAtom.GetStorableByID("PluginManager");
                JSONClass slots = manager != null ? manager.GetJSON(forceStore: true)?["plugins"]?.AsObject : null;
                if (slots == null) throw new InvalidOperationException("Cannot read the target's plugin slots.");
                loadPreset = PreparePluginAppend(preset, slots, targetAtom.uid);
            }
            MaybeSetLastRestoredData(targetAtom, preset, updateLastRestoredData);

            try
            {
                if (options != null)
                {
                    if (options["includeAppearance"] != null) presetManager.includeAppearance = options["includeAppearance"].AsBool;
                    if (options["includePhysical"] != null) presetManager.includePhysical = options["includePhysical"].AsBool;
                    if (options["includeOptional"] != null) presetManager.includeOptional = options["includeOptional"].AsBool;
                }
                if (!string.IsNullOrEmpty(sourcePath))
                    MVR.FileManagement.FileManager.PushLoadDirFromFilePath(UI.NormalizePath(sourcePath));
                InvokeLoadPresetFromJSON(presetManager, loadPreset, mergeLoad, appliedLabel);
            }
            finally
            {
                if (applyManagerOptions)
                {
                    presetManager.includeAppearance = includeAppearance;
                    presetManager.includePhysical = includePhysical;
                    presetManager.includeOptional = includeOptional;
                }
                RestorePresetParamsSnapshot(targetAtom, snap);
                if (!string.IsNullOrEmpty(sourcePath))
                    MVR.FileManagement.FileManager.PopLoadDir();
            }

            return true;
        }

        private static void InvokeLoadPresetFromJSON(MeshVR.PresetManager presetManager, JSONClass preset, bool mergeLoad, string appliedLabel = "Preset")
        {
            if (presetManager == null || preset == null) return;
            MethodInfo loadMethod = typeof(MeshVR.PresetManager).GetMethod(
                "LoadPresetFromJSON",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new Type[] { typeof(JSONClass), typeof(bool) },
                null);
            if (loadMethod == null)
            {
                LogUtil.LogWarning("VpbImport: LoadPresetFromJSON method not found on PresetManager.");
                return;
            }
            Exception bridgeError = null;
            bool ok = PluginSignatureBridge.TryInvoke(
                loadMethod,
                presetManager,
                new object[] { preset, mergeLoad },
                out bridgeError,
                PluginSignatureBridge.DefaultFakeAssemblyName,
                PluginSignatureBridge.DefaultFakePluginHash);
            if (ok)
                LogUtil.Log($"[VpbImport] {appliedLabel} applied via bridge (mergeLoad={mergeLoad}).");
            else
                LogUtil.LogWarning($"VpbImport: Bridge invoke failed: {(bridgeError != null ? bridgeError.Message : "unknown error")}");
        }

        private sealed class ClothingSliceItem
        {
            public JSONClass Entry;
            public string InternalId;
            public List<JSONClass> ItemStorables;
            public string BoolKey;
            public JSONNode BoolVal;
        }

        private static void CollectClothingSliceItems(
            JSONClass source, bool wantCosmetic,
            List<ClothingSliceItem> items, List<JSONClass> uidMaterials, HashSet<string> seenUidMat,
            HashSet<string> onlyUids = null)
        {
            if (source == null || source["storables"] == null) return;
            JSONArray storables = source["storables"].AsArray;
            if (storables == null) return;

            JSONClass geometry = null;
            List<JSONClass> allStorables = new List<JSONClass>();
            Dictionary<int, JSONClass> positional = new Dictionary<int, JSONClass>();
            Dictionary<string, JSONClass> materialByUrl = new Dictionary<string, JSONClass>(StringComparer.OrdinalIgnoreCase);
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s == null) continue;
                string id = s["id"] != null ? s["id"].Value : "";
                if (string.IsNullOrEmpty(id)) continue;
                if (string.Equals(id, "geometry", StringComparison.OrdinalIgnoreCase)) { geometry = s; continue; }
                if (string.Equals(id, "ClothingPresets", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(id, "AppearancePresets", StringComparison.OrdinalIgnoreCase)) continue;
                allStorables.Add(s);

                int idx = ParseClothingItemIndex(id);
                if (idx >= 0)
                {
                    positional[idx] = s;
                    string murl = ExtractClothingUrlFromStorableJsonStatic(s);
                    if (!string.IsNullOrEmpty(murl) && !materialByUrl.ContainsKey(murl)) materialByUrl[murl] = s;
                    continue;
                }

                if (IsClothingRelatedStorableId(id))
                {
                    if (seenUidMat.Add(id)) uidMaterials.Add(s);
                }
            }

            if (geometry == null || geometry["clothing"] == null || geometry["clothing"].AsArray == null) return;
            JSONArray clothing = geometry["clothing"].AsArray;

            List<string> allWornNorm = new List<string>();
            for (int j = 0; j < clothing.Count; j++)
            {
                JSONClass e = clothing[j].AsObject;
                if (e == null) continue;
                if (e["enabled"] != null && string.Equals(e["enabled"].Value, "false", StringComparison.OrdinalIgnoreCase)) continue;
                string euid = e["id"] != null ? e["id"].Value : "";
                if (onlyUids != null && (string.IsNullOrEmpty(euid) || !onlyUids.Contains(euid))) continue;
                string eiid = e["internalId"] != null ? e["internalId"].Value : "";
                if (string.IsNullOrEmpty(eiid)) eiid = ClothingInternalIdFromUid(euid);
                string norm = NormalizeStorablePrefix(eiid);
                if (!string.IsNullOrEmpty(norm)) allWornNorm.Add(norm);
            }
            AddNormalizedItemIds(geometry, "hair", allWornNorm);

            for (int i = 0; i < clothing.Count; i++)
            {
                JSONClass entry = clothing[i].AsObject;
                if (entry == null) continue;

                if (entry["enabled"] != null
                    && string.Equals(entry["enabled"].Value, "false", StringComparison.OrdinalIgnoreCase))
                    continue;

                string uid = entry["id"] != null ? entry["id"].Value : "";
                if (onlyUids != null && (string.IsNullOrEmpty(uid) || !onlyUids.Contains(uid))) continue;

                // Accessories follow garment pass because outfit replacement keeps only face cosmetics from target.
                bool cosmetic = ClothingLoadingUtils.ClassifyClothingWearClass(uid) == ClothingLoadingUtils.ClothingWearClass.Cosmetic
                    || ClothingLoadingUtils.IsCosmeticClothingUidHeuristic(uid);
                bool faceCosmetic = cosmetic && !ClothingLoadingUtils.IsAccessoryClothingUidHeuristic(uid);
                if (faceCosmetic != wantCosmetic) continue;

                string internalId = entry["internalId"] != null ? entry["internalId"].Value : "";
                if (string.IsNullOrEmpty(internalId)) internalId = ClothingInternalIdFromUid(uid);

                ClothingSliceItem item = new ClothingSliceItem { Entry = entry, InternalId = internalId, ItemStorables = new List<JSONClass>() };
                string normInternal = NormalizeStorablePrefix(internalId);
                if (!string.IsNullOrEmpty(normInternal))
                {
                    foreach (JSONClass s in allStorables)
                    {
                        string sid = s["id"].Value;
                        if (StorableBelongsToItem(sid, normInternal, allWornNorm)) item.ItemStorables.Add(s);
                    }
                }
                if (item.ItemStorables.Count == 0)
                {
                    JSONClass mat = null;
                    if (!string.IsNullOrEmpty(uid)) materialByUrl.TryGetValue(uid, out mat);
                    if (mat == null && !string.IsNullOrEmpty(internalId)) materialByUrl.TryGetValue(internalId, out mat);
                    if (mat == null) positional.TryGetValue(i, out mat);
                    if (mat != null) item.ItemStorables.Add(mat);
                }

                if (!string.IsNullOrEmpty(uid))
                {
                    string boolKey = "clothing:" + uid;
                    if (geometry[boolKey] != null) { item.BoolKey = boolKey; item.BoolVal = geometry[boolKey]; }
                }
                items.Add(item);
            }
        }

        // Longest worn ID wins because shorter normalized IDs can prefix another item's storable ID.
        private static bool StorableBelongsToItem(string storableId, string normInternal, List<string> allWornNorm)
        {
            string normS = NormalizeStorablePrefix(storableId);
            if (normInternal.Length == 0 || normS.Length <= normInternal.Length) return false;
            if (!normS.StartsWith(normInternal, StringComparison.Ordinal)) return false;
            foreach (string other in allWornNorm)
                if (other.Length > normInternal.Length && normS.StartsWith(other, StringComparison.Ordinal)) return false;
            return true;
        }

        private static string NormalizeStorablePrefix(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) if (c != ' ' && c != '_') sb.Append(c);
            return sb.ToString();
        }

        // The other kind's ids join the longest-wins list so a shorter item id cannot claim a longer-named item's storables.
        private static void AddNormalizedItemIds(JSONClass geometry, string key, List<string> into)
        {
            JSONArray entries = geometry != null ? geometry[key] as JSONArray : null;
            for (int i = 0; entries != null && i < entries.Count; i++)
            {
                JSONClass entry = entries[i] as JSONClass;
                if (entry == null) continue;
                string internalId = entry["internalId"] != null ? entry["internalId"].Value : "";
                if (string.IsNullOrEmpty(internalId)) internalId = ClothingInternalIdFromUid(entry["id"] != null ? entry["id"].Value : "");
                string norm = NormalizeStorablePrefix(internalId);
                if (norm.Length > 0) into.Add(norm);
            }
        }

        private static string ClothingInternalIdFromUid(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return "";
            int slash = uid.LastIndexOfAny(new[] { '/', '\\' });
            string name = slash >= 0 ? uid.Substring(slash + 1) : uid;
            int dot = name.LastIndexOf('.');
            if (dot > 0) name = name.Substring(0, dot);
            return name;
        }

        // Parses the N from a "clothingItem#N" storable id (positional material storable). Returns -1 otherwise.
        private static int ParseClothingItemIndex(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            int hash = id.IndexOf("clothingItem#", StringComparison.OrdinalIgnoreCase);
            if (hash < 0) return -1;
            int p = hash + "clothingItem#".Length;
            int end = p;
            while (end < id.Length && char.IsDigit(id[end])) end++;
            if (end == p) return -1;
            int n;
            return int.TryParse(id.Substring(p, end - p), out n) ? n : -1;
        }

        public const string MergeOutfitSkinUid = "__vpb_merge_skin__";

        public static List<AppearanceOutfitPickItem> ListAppearanceOutfitItems(
            FileEntry sourceEntry, JSONClass presetJC = null, bool includeSkinAndHair = false)
        {
            List<AppearanceOutfitPickItem> result = new List<AppearanceOutfitPickItem>();
            JSONClass preset = ResolvePresetJson(sourceEntry, presetJC);
            if (preset == null || preset["storables"] == null) return result;

            JSONArray storables = preset["storables"].AsArray;
            if (storables == null) return result;

            JSONClass geometry = FindGeometryStorable(storables);
            if (geometry != null)
                AppendGeometryArrayPickItems(geometry, "clothing", AppearanceOutfitPickKind.Clothing, result);

            if (includeSkinAndHair)
            {
                if (geometry != null)
                    AppendGeometryArrayPickItems(geometry, "hair", AppearanceOutfitPickKind.Hair, result);
                result.Add(new AppearanceOutfitPickItem
                {
                    Uid = MergeOutfitSkinUid,
                    DisplayName = "Skin (from appearance)",
                    CategoryLabel = "Skin",
                    Kind = AppearanceOutfitPickKind.Skin
                });
            }
            return result;
        }

        public static void MergeAppearanceOutfitItems(
            FileEntry sourceEntry,
            Atom targetAtom,
            IEnumerable<string> selectedUids,
            JSONClass presetJC = null)
        {
            if (targetAtom == null)
            {
                LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: targetAtom is null; aborting.");
                return;
            }

            JSONClass preset = ResolvePresetJson(sourceEntry, presetJC);
            if (preset == null)
            {
                LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: preset empty; aborting.");
                return;
            }

            HashSet<string> onlyUids = null;
            if (selectedUids != null)
            {
                onlyUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string u in selectedUids)
                {
                    if (!string.IsNullOrEmpty(u)) onlyUids.Add(u);
                }
                if (onlyUids.Count == 0)
                {
                    LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: no items selected; aborting.");
                    return;
                }
            }

            bool wantSkin = onlyUids != null && onlyUids.Contains(MergeOutfitSkinUid);
            HashSet<string> clothingUids = null;
            HashSet<string> hairUids = null;
            if (onlyUids != null)
            {
                clothingUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                hairUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                JSONClass geometry = null;
                if (preset["storables"] != null)
                    geometry = FindGeometryStorable(preset["storables"].AsArray);
                HashSet<string> hairInPreset = CollectGeometryArrayUids(geometry, "hair");
                foreach (string u in onlyUids)
                {
                    if (string.Equals(u, MergeOutfitSkinUid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (hairInPreset.Contains(u)) hairUids.Add(u);
                    else clothingUids.Add(u);
                }
            }

            string sourcePath = sourceEntry != null ? sourceEntry.Uid : "";
            bool any = false;

            if (onlyUids == null || (clothingUids != null && clothingUids.Count > 0))
            {
                JSONClass clothingSlice = BuildSelectedClothingMergeSlice(preset, clothingUids);
                if (clothingSlice != null)
                {
                    any |= TryMergePresetSlice(targetAtom, "ClothingPresets", clothingSlice, sourcePath);
                }
                else if (onlyUids == null)
                {
                    LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: no clothing items to merge.");
                }
            }

            if (hairUids != null && hairUids.Count > 0)
            {
                JSONClass hairSlice = BuildSelectedHairMergeSlice(preset, hairUids);
                if (hairSlice != null)
                    any |= TryMergePresetSlice(targetAtom, "HairPresets", hairSlice, sourcePath);
            }

            if (wantSkin)
            {
                any |= TryMergePresetSlice(targetAtom, "SkinPresets", preset, sourcePath);
            }

            if (!any)
            {
                LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: nothing merged.");
                return;
            }

            if (targetAtom.type == "Person")
            {
                try { SceneLoadingUtils.SchedulePostPersonApplyFixup(targetAtom); }
                catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Post-apply fixup failed: {ex.Message}"); }
            }
        }

        private static JSONClass FindGeometryStorable(JSONArray storables)
        {
            if (storables == null) return null;
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s == null) continue;
                string id = s["id"] != null ? s["id"].Value : "";
                if (string.Equals(id, "geometry", StringComparison.OrdinalIgnoreCase))
                    return s;
            }
            return null;
        }

        private static void AppendGeometryArrayPickItems(
            JSONClass geometry, string arrayKey, AppearanceOutfitPickKind kind, List<AppearanceOutfitPickItem> result)
        {
            if (geometry == null || geometry[arrayKey] == null || geometry[arrayKey].AsArray == null) return;
            JSONArray arr = geometry[arrayKey].AsArray;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < arr.Count; i++)
            {
                JSONClass entry = arr[i].AsObject;
                if (entry == null) continue;
                if (entry["enabled"] != null
                    && string.Equals(entry["enabled"].Value, "false", StringComparison.OrdinalIgnoreCase))
                    continue;

                string uid = entry["id"] != null ? entry["id"].Value : "";
                if (string.IsNullOrEmpty(uid) || !seen.Add(uid)) continue;

                string internalId = entry["internalId"] != null ? entry["internalId"].Value : "";
                if (string.IsNullOrEmpty(internalId)) internalId = ClothingInternalIdFromUid(uid);

                string category = kind == AppearanceOutfitPickKind.Hair
                    ? "Hair"
                    : ClassifyOutfitPickCategory(uid);

                result.Add(new AppearanceOutfitPickItem
                {
                    Uid = uid,
                    DisplayName = !string.IsNullOrEmpty(internalId) ? internalId : uid,
                    CategoryLabel = category,
                    Kind = kind
                });
            }
        }

        private static HashSet<string> CollectGeometryArrayUids(JSONClass geometry, string arrayKey)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (geometry == null || geometry[arrayKey] == null || geometry[arrayKey].AsArray == null) return set;
            JSONArray arr = geometry[arrayKey].AsArray;
            for (int i = 0; i < arr.Count; i++)
            {
                JSONClass entry = arr[i].AsObject;
                if (entry == null || entry["id"] == null) continue;
                string uid = entry["id"].Value;
                if (!string.IsNullOrEmpty(uid)) set.Add(uid);
            }
            return set;
        }

        private static bool TryMergePresetSlice(Atom targetAtom, string storableName, JSONClass slice, string sourcePath)
        {
            if (targetAtom == null || slice == null || string.IsNullOrEmpty(storableName)) return false;
            JSONStorable storable = targetAtom.GetStorableByID(storableName);
            if (storable == null)
            {
                LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: " + storableName + " storable not found.");
                return false;
            }
            MeshVR.PresetManager pm = storable.GetComponentInChildren<MeshVR.PresetManager>();
            if (pm == null)
            {
                LogUtil.LogWarning("VpbImport.MergeAppearanceOutfitItems: " + storableName + " PresetManager not found.");
                return false;
            }

            PresetParamsSnapshot snap = CapturePresetParamsSnapshot(targetAtom, storableName);
            MaybeSetLastRestoredData(targetAtom, slice, updateLastRestoredData: true);
            try
            {
                if (!string.IsNullOrEmpty(sourcePath))
                    MVR.FileManagement.FileManager.PushLoadDirFromFilePath(UI.NormalizePath(sourcePath));
                InvokeLoadPresetFromJSON(pm, slice, mergeLoad: true);
                return true;
            }
            finally
            {
                if (!string.IsNullOrEmpty(sourcePath))
                    MVR.FileManagement.FileManager.PopLoadDir();
                RestorePresetParamsSnapshot(targetAtom, snap);
            }
        }

        // HairPresets merge slice: selected hair items only; keep existing hair when mergeLoad=true.
        private static JSONClass BuildSelectedHairMergeSlice(JSONClass preset, HashSet<string> onlyUids)
        {
            if (preset == null || preset["storables"] == null || onlyUids == null || onlyUids.Count == 0)
                return null;

            JSONClass geometry = FindGeometryStorable(preset["storables"].AsArray);
            if (geometry == null || geometry["hair"] == null || geometry["hair"].AsArray == null)
                return null;

            JSONArray hairSrc = geometry["hair"].AsArray;
            JSONClass geomSlice = new JSONClass();
            geomSlice["id"] = "geometry";
            JSONArray hairOut = new JSONArray();
            HashSet<string> emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> allNorm = new List<string>();
            List<string> pickedNorm = new List<string>();
            List<string> legacyUids = new List<string>();

            for (int i = 0; i < hairSrc.Count; i++)
            {
                JSONClass entry = hairSrc[i].AsObject;
                if (entry == null) continue;
                string norm = NormalizeStorablePrefix(entry["internalId"] != null ? entry["internalId"].Value : "");
                if (norm.Length > 0) allNorm.Add(norm);
                if (entry["enabled"] != null
                    && string.Equals(entry["enabled"].Value, "false", StringComparison.OrdinalIgnoreCase))
                    continue;
                string uid = entry["id"] != null ? entry["id"].Value : "";
                if (string.IsNullOrEmpty(uid) || !onlyUids.Contains(uid)) continue;
                hairOut.Add(entry);
                string boolKey = "hair:" + uid;
                if (geometry[boolKey] != null) geomSlice[boolKey] = geometry[boolKey];
                if (!emitted.Add(uid)) continue;
                if (norm.Length > 0) pickedNorm.Add(norm);
                else legacyUids.Add(uid);
            }
            if (emitted.Count == 0) return null;
            AddNormalizedItemIds(geometry, "clothing", allNorm);
            geomSlice["hair"] = hairOut;

            JSONArray storablesOut = new JSONArray();
            storablesOut.Add(geomSlice);
            JSONArray allStorables = preset["storables"].AsArray;
            HashSet<string> emittedIds = new HashSet<string>(StringComparer.Ordinal);
            emittedIds.Add("geometry");
            foreach (JSONNode node in allStorables)
            {
                JSONClass s = node as JSONClass;
                if (s == null || s["id"] == null) continue;
                string sid = s["id"].Value;
                if (string.IsNullOrEmpty(sid) || !emittedIds.Add(sid)) continue;
                bool match = false;
                for (int n = 0; !match && n < pickedNorm.Count; n++)
                    match = StorableBelongsToItem(sid, pickedNorm[n], allNorm);
                // An entry saved without an internal id can only be matched by file name, which is loose enough to need the "hair" guard.
                if (!match && sid.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    foreach (string uid in legacyUids)
                    {
                        string iid = ClothingInternalIdFromUid(uid);
                        if ((!string.IsNullOrEmpty(iid) && sid.IndexOf(iid, StringComparison.OrdinalIgnoreCase) >= 0)
                            || sid.IndexOf(uid, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            match = true;
                            break;
                        }
                    }
                }
                if (match) storablesOut.Add(CloneJsonClassStatic(s));
            }

            JSONClass slice = new JSONClass();
            slice["storables"] = storablesOut;
            slice["setUnlistedParamsToDefault"] = "false";
            return slice;
        }

        internal static JSONClass BuildOutfitComponentSlice(JSONClass preset, VpbResourceType type, HashSet<string> selected = null)
        {
            if (type == VpbResourceType.Skin)
                return selected != null && selected.Contains(MergeOutfitSkinUid) ? VpbImportSource.Slice(preset, type) : null;
            if (type == VpbResourceType.Clothing)
            {
                JSONClass clothing = BuildSelectedClothingMergeSlice(preset, selected);
                if (clothing != null) clothing["setUnlistedParamsToDefault"] = selected == null ? "true" : "false";
                return VpbImportSource.Clone(clothing);
            }
            JSONClass geometry = FindGeometryStorable(preset["storables"].AsArray);
            JSONClass hair = BuildSelectedHairMergeSlice(preset, selected ?? CollectGeometryArrayUids(geometry, "hair"));
            if (hair != null) hair["setUnlistedParamsToDefault"] = selected == null ? "true" : "false";
            return VpbImportSource.Clone(hair);
        }

        internal static JSONClass BuildRealClothingReplacement(JSONClass preset, Atom target)
        {
            JSONStorable geometry = target != null ? target.GetStorableByID("geometry") : null;
            if (geometry == null) throw new InvalidOperationException("Target has no clothing geometry");
            JSONClass keep = new JSONClass();
            JSONArray storables = new JSONArray();
            storables.Add(geometry.GetJSON());
            foreach (JSONClass storable in ClothingLoadingUtils.CaptureActiveClothingStorableSnapshots(target))
                storables.Add(storable);
            keep["storables"] = storables;
            return VpbImportSource.Clone(BuildClothingOnlyPresetSlice(preset, keep));
        }

        internal static JSONClass CapturePresetForUndo(Atom atom, string managerId)
        {
            JSONStorable control = atom != null ? atom.GetStorableByID(managerId) : null;
            MeshVR.PresetManager manager = control != null ? control.GetComponentInChildren<MeshVR.PresetManager>() : null;
            if (manager == null) return null;
            MethodInfo store = typeof(MeshVR.PresetManager).GetMethod("StoreStorables",
                BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(JSONClass), typeof(bool) }, null);
            if (store == null) return null;
            bool physical = manager.includePhysical, appearance = manager.includeAppearance, optional = manager.includeOptional;
            try
            {
                manager.includePhysical = manager.includeAppearance = manager.includeOptional = true;
                JSONClass snapshot = new JSONClass();
                store.Invoke(manager, new object[] { snapshot, true });
                snapshot["setUnlistedParamsToDefault"] = new JSONData(true);
                JSONClass options = FindPresetOptions(snapshot, managerId);
                if (options == null)
                {
                    options = new JSONClass();
                    options["id"] = managerId;
                    snapshot["storables"].AsArray.Add(options);
                }
                options["includePhysical"] = new JSONData(true);
                options["includeAppearance"] = new JSONData(true);
                options["includeOptional"] = new JSONData(true);
                return CloneJsonClassStatic(snapshot);
            }
            finally
            {
                manager.includePhysical = physical;
                manager.includeAppearance = appearance;
                manager.includeOptional = optional;
            }
        }

        private static JSONClass FindPresetOptions(JSONClass preset, string id)
        {
            JSONArray storables = preset != null ? preset["storables"] as JSONArray : null;
            if (storables == null) return null;
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s != null && s["id"].Value == id) return s;
            }
            return null;
        }

        private static JSONClass ResolvePresetJson(FileEntry sourceEntry, JSONClass presetJC)
        {
            if (presetJC != null) return presetJC;
            if (sourceEntry == null) return null;
            try
            {
                string presetJson = FileManager.ReadAllText(sourceEntry);
                return JSON.Parse(presetJson) as JSONClass;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning($"VpbImport: failed to load preset: {ex.Message}");
                return null;
            }
        }

        private static string ClassifyOutfitPickCategory(string uid)
        {
            if (ClothingLoadingUtils.IsAccessoryClothingUidHeuristic(uid))
                return "Accessory";
            bool cosmetic = ClothingLoadingUtils.ClassifyClothingWearClass(uid) == ClothingLoadingUtils.ClothingWearClass.Cosmetic
                || ClothingLoadingUtils.IsCosmeticClothingUidHeuristic(uid);
            return cosmetic ? "Cosmetic" : "Garment";
        }

        // ClothingPresets merge slice: only selected (or all) clothing from the appearance, additive.
        private static JSONClass BuildSelectedClothingMergeSlice(JSONClass preset, HashSet<string> onlyUids)
        {
            List<ClothingSliceItem> items = new List<ClothingSliceItem>();
            List<JSONClass> uidMaterials = new List<JSONClass>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            CollectClothingSliceItems(preset, false, items, uidMaterials, seen, onlyUids);
            CollectClothingSliceItems(preset, true, items, uidMaterials, seen, onlyUids);

            if (items.Count == 0) return null;
            return BuildClothingPresetSliceFromItems(items, uidMaterials, setUnlistedToDefault: false);
        }

        private static JSONClass BuildClothingOnlyPresetSlice(JSONClass preset, JSONClass keepCosmeticsSource)
        {
            List<ClothingSliceItem> items = new List<ClothingSliceItem>();
            List<JSONClass> uidMaterials = new List<JSONClass>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (keepCosmeticsSource != null)
                CollectClothingSliceItems(keepCosmeticsSource, true, items, uidMaterials, seen);
            CollectClothingSliceItems(preset, false, items, uidMaterials, seen);

            if (items.Count == 0) return null;
            return BuildClothingPresetSliceFromItems(items, uidMaterials, setUnlistedToDefault: true);
        }

        private static JSONClass BuildClothingPresetSliceFromItems(
            List<ClothingSliceItem> items, List<JSONClass> uidMaterials, bool setUnlistedToDefault)
        {
            JSONClass geomSlice = new JSONClass();
            geomSlice["id"] = "geometry";
            JSONArray clothingArr = new JSONArray();
            JSONArray storablesOut = new JSONArray();
            storablesOut.Add(geomSlice);

            HashSet<string> emitted = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                ClothingSliceItem it = items[i];
                clothingArr.Add(it.Entry);
                if (it.BoolKey != null) geomSlice[it.BoolKey] = it.BoolVal;
                if (it.ItemStorables == null) continue;
                foreach (JSONClass ms in it.ItemStorables)
                {
                    string mid = ms["id"] != null ? ms["id"].Value : null;
                    if (string.IsNullOrEmpty(mid) || !emitted.Add(mid)) continue;
                    storablesOut.Add(CloneJsonClassStatic(ms));
                }
            }
            geomSlice["clothing"] = clothingArr;

            foreach (JSONClass m in uidMaterials)
            {
                string mid = m["id"] != null ? m["id"].Value : null;
                if (string.IsNullOrEmpty(mid) || !emitted.Add(mid)) continue;
                storablesOut.Add(m);
            }

            JSONClass slice = new JSONClass();
            slice["storables"] = storablesOut;
            slice["setUnlistedParamsToDefault"] = setUnlistedToDefault ? "true" : "false";
            return slice;
        }

        private static void DumpOutfitOnlyDiag(JSONClass preset, JSONClass keepCosmetics, JSONClass slice)
        {
            if (!VPBLogger.Verbose && Settings.Instance?.LogVerboseUi?.Value != true) return;
            LogUtil.Log("[VPB OutfitDiag] ===== Outfit Only apply diagnostic =====");
            DumpOutfitOnlySource("PRESET(garments source)", preset);
            DumpOutfitOnlySource("KEEP(target cosmetics)", keepCosmetics);
            DumpOutfitOnlySource("SLICE(built ClothingPresets)", slice);
            LogUtil.Log("[VPB OutfitDiag] ===== end =====");
        }

        private static void DumpOutfitOnlySource(string label, JSONClass source)
        {
            if (source == null) { LogUtil.Log($"[VPB OutfitDiag] {label}: <null>"); return; }
            JSONArray storables = source["storables"] != null ? source["storables"].AsArray : null;
            if (storables == null) { LogUtil.Log($"[VPB OutfitDiag] {label}: no storables"); return; }

            JSONClass geometry = null;
            int matCount = 0;
            System.Text.StringBuilder allIds = new System.Text.StringBuilder();
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s == null) continue;
                string id = s["id"] != null ? s["id"].Value : "";
                if (allIds.Length < 1200) { if (allIds.Length > 0) allIds.Append(" | "); allIds.Append(id); }
                if (string.Equals(id, "ClothingPresets", StringComparison.OrdinalIgnoreCase))
                {
                    string pn = s["presetName"] != null ? s["presetName"].Value : "<none>";
                    LogUtil.Log($"[VPB OutfitDiag] {label} ClothingPresets presetName='{pn}'");
                }
                if (string.Equals(id, "geometry", StringComparison.OrdinalIgnoreCase)) { geometry = s; continue; }
                if (!IsClothingRelatedStorableId(id)) continue;

                string url = ExtractClothingUrlFromStorableJsonStatic(s);
                System.Text.StringBuilder keys = new System.Text.StringBuilder();
                foreach (string k in s.Keys)
                {
                    if (k == "id" || k == "url") continue;
                    if (keys.Length > 0) keys.Append(",");
                    keys.Append(k);
                    if (keys.Length > 300) { keys.Append("..."); break; }
                }
                matCount++;
                LogUtil.Log($"[VPB OutfitDiag] {label} MAT id='{id}' url='{url ?? "<none>"}' keys=[{keys}]");
            }

            if (geometry != null && geometry["clothing"] != null && geometry["clothing"].AsArray != null)
            {
                JSONArray clothing = geometry["clothing"].AsArray;
                for (int i = 0; i < clothing.Count; i++)
                {
                    JSONClass e = clothing[i].AsObject;
                    if (e == null) continue;
                    string uid = e["id"] != null ? e["id"].Value : "";
                    string internalId = e["internalId"] != null ? e["internalId"].Value : "";
                    if (string.IsNullOrEmpty(internalId)) internalId = ClothingInternalIdFromUid(uid);
                    string enabled = e["enabled"] != null ? e["enabled"].Value : "";
                    int itemStorables = 0;
                    string normInternal = NormalizeStorablePrefix(internalId);
                    if (!string.IsNullOrEmpty(normInternal))
                        foreach (JSONNode node in storables)
                        {
                            JSONClass s = node as JSONClass;
                            if (s == null || s["id"] == null) continue;
                            string sid = s["id"].Value;
                            if (StorableBelongsToItem(sid, normInternal, new List<string>())) itemStorables++;
                        }
                    LogUtil.Log($"[VPB OutfitDiag] {label} CLOTH[{i}] id='{uid}' internalId='{internalId}' enabled='{enabled}' itemStorables={itemStorables}");
                }
            }
            LogUtil.Log($"[VPB OutfitDiag] {label}: storables={storables.Count} clothingMaterials={matCount}");
            LogUtil.Log($"[VPB OutfitDiag] {label} ALLIDS=[{allIds}]");
        }

        // Filter a wrapped appearance slice to the source's non-real (Cosmetic) clothing only, for the only-suppress-real reinject.
        internal static JSONClass BuildNonRealClothingSlice(JSONClass preset)
        {
            JSONArray storables = preset != null ? preset["storables"] as JSONArray : null;
            JSONClass geometry = storables != null ? FindGeometryStorable(storables) : null;
            JSONArray clothing = geometry != null ? geometry["clothing"] as JSONArray : null;
            if (clothing == null) return null;
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (JSONNode item in clothing)
            {
                string uid = item["id"].Value;
                if (!string.IsNullOrEmpty(uid)
                    && ClothingLoadingUtils.ClassifyClothingWearClass(uid) == ClothingLoadingUtils.ClothingWearClass.Cosmetic)
                    selected.Add(uid);
            }
            return BuildOutfitComponentSlice(preset, VpbResourceType.Clothing, selected);
        }

        internal static void RemoveAppearanceClothing(JSONClass preset)
        {
            JSONArray storables = preset != null ? preset["storables"] as JSONArray : null;
            JSONClass geometry = storables != null ? FindGeometryStorable(storables) : null;
            if (geometry == null) return;
            var prefixes = new List<string>();
            JSONArray clothing = geometry["clothing"] as JSONArray;
            if (clothing != null)
                foreach (JSONNode item in clothing)
                {
                    string id = item["internalId"].Value;
                    if (string.IsNullOrEmpty(id)) id = ClothingInternalIdFromUid(item["id"].Value);
                    if (!string.IsNullOrEmpty(id)) prefixes.Add(NormalizeStorablePrefix(id));
                }
            for (int i = storables.Count - 1; i >= 0; i--)
            {
                string id = storables[i]["id"].Value;
                bool remove = IsClothingRelatedStorableId(id);
                foreach (string prefix in prefixes)
                    if (StorableBelongsToItem(id, prefix, prefixes)) { remove = true; break; }
                if (remove) storables.Remove(i);
            }
            geometry.Remove("clothing");
            var keys = new List<string>();
            foreach (KeyValuePair<string, JSONNode> pair in geometry)
                if (pair.Key.StartsWith("clothing:", StringComparison.OrdinalIgnoreCase)) keys.Add(pair.Key);
            foreach (string key in keys) geometry.Remove(key);
        }

        // PluginPresets subset: keep only selected plugin#N entries and their param storables.
        internal static JSONClass BuildSelectedPluginsSlice(JSONClass preset, ICollection<string> selectedPluginKeys, string sourceHostUid)
        {
            if (preset == null || preset["storables"] == null) return null;
            if (selectedPluginKeys == null || selectedPluginKeys.Count == 0) return null;
            JSONClass clone = CloneJsonClassStatic(preset);
            JSONArray storables = (clone != null && clone["storables"] != null) ? clone["storables"].AsArray : null;
            if (storables == null) return null;

            JSONArray kept = new JSONArray();
            bool anyPlugin = false;
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s == null) continue;
                string id = s["id"] != null ? s["id"].Value : "";
                if (string.IsNullOrEmpty(id)) continue;

                if (string.Equals(id, "PluginManager", StringComparison.Ordinal))
                {
                    JSONClass plugins = s["plugins"] != null ? s["plugins"].AsObject : null;
                    if (plugins == null) continue;
                    JSONClass filtered = new JSONClass();
                    foreach (string key in plugins.Keys)
                        if (selectedPluginKeys.Contains(key)) filtered[key] = plugins[key];
                    if (filtered.Count == 0) continue;
                    s["plugins"] = filtered;
                    kept.Add(s);
                    anyPlugin = true;
                }
                else if (IsSelectedPluginParamStorable(id, selectedPluginKeys))
                {
                    kept.Add(s);
                }
            }
            if (!anyPlugin) return null;
            clone["storables"] = kept;
            clone.Remove("setUnlistedParamsToDefault");
            JSONExtensions.ReplaceSelfPrefixWithPackageUidMutable(clone, sourceHostUid);
            return clone;
        }

        internal static JSONClass PreparePluginAppend(JSONClass slice, JSONClass targetPlugins, string targetAtomUid)
        {
            JSONClass manager = slice.GetStorable("PluginManager");
            JSONClass plugins = manager?["plugins"]?.AsObject;
            if (plugins == null || plugins.Count == 0) throw new InvalidOperationException("No plugin slots to append.");

            var oldKeys = new List<string>(plugins.Keys);
            oldKeys.Sort((a, b) => PluginSlotNumber(a).CompareTo(PluginSlotNumber(b)));
            int next = targetPlugins.Count;
            if (oldKeys.Count > 1000 - next) throw new InvalidOperationException("VaM supports 1000 plugin slots per atom.");
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var rebuilt = new JSONClass();
            foreach (string oldKey in oldKeys)
            {
                string newKey = "plugin#" + next++;
                map.Add(oldKey, newKey);
                rebuilt[newKey] = plugins[oldKey];
            }
            manager["plugins"] = rebuilt;

            List<string> changed = new List<string>();
            foreach (string ok in oldKeys)
                if (map[ok] != ok) changed.Add(ok);

            const string sentPrefix = "\u0000VPBPLG#";
            const string sentSuffix = "\u0000";
            for (int i = 0; i < changed.Count; i++)
                JSONExtensions.ReplacePluginKeyTokenWalk(slice, changed[i], sentPrefix + i + sentSuffix, targetAtomUid);
            for (int i = 0; i < changed.Count; i++)
                JSONExtensions.ReplacePluginKeyTokenWalk(slice, sentPrefix + i + sentSuffix, map[changed[i]], targetAtomUid);
            var managerOnly = new JSONClass();
            managerOnly["storables"] = new JSONArray();
            managerOnly["storables"].Add(manager);
            return managerOnly;
        }

        internal static int PluginSlotNumber(string key)
        {
            int h = key != null ? key.IndexOf('#') : -1;
            int n;
            return (h >= 0 && int.TryParse(key.Substring(h + 1), out n)) ? n : int.MaxValue;
        }

        private static bool IsSelectedPluginParamStorable(string id, ICollection<string> selectedPluginKeys)
        {
            foreach (string key in selectedPluginKeys)
                if (!string.IsNullOrEmpty(key) && id.StartsWith(key + "_", StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsClothingRelatedStorableId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (string.Equals(id, "ClothingPresets", StringComparison.OrdinalIgnoreCase)) return true;
            if (id.IndexOf("clothingItem#", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (id.StartsWith("clothingItem", StringComparison.OrdinalIgnoreCase)) return true;
            if (id.StartsWith("wearable", StringComparison.OrdinalIgnoreCase)) return true;
            if (IsClothingAssetPathInUidStatic(id)) return true;
            return false;
        }

        // Steal carries source plugins even though the slice is otherwise clothing-only.
        private static void TryApplyPluginsFromSource(MeshVR.PresetManager presetManager, JSONClass sourcePreset)
        {
            if (presetManager == null || sourcePreset == null || sourcePreset["storables"] == null) return;
            JSONArray storables = sourcePreset["storables"].AsArray;
            if (storables == null) return;
            JSONClass pluginNode = null;
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s != null && s["id"] != null && s["id"].Value == "PluginManager")
                {
                    pluginNode = s;
                    break;
                }
            }
            if (pluginNode == null) return;

            JSONClass pluginsOnly = new JSONClass();
            JSONArray pluginsArr = new JSONArray();
            pluginsArr.Add(pluginNode);
            pluginsOnly["storables"] = pluginsArr;

            try { InvokeLoadPresetFromJSON(presetManager, pluginsOnly, mergeLoad: false); }
            catch (Exception ex) { LogUtil.LogWarning($"VpbImport: Plugins sub-preset failed: {ex.Message}"); }
        }

        private static void ClearUnlockedClothingAndHair(Atom targetAtom)
        {
            if (targetAtom == null) return;
            DAZCharacterSelector dcs = targetAtom.GetStorableByID("geometry") as DAZCharacterSelector;
            if (dcs == null) return;

            foreach (DAZClothingItem item in dcs.clothingItems)
                if (item != null && item.active && !item.locked)
                    dcs.SetActiveClothingItem(item, false, false);

            if (dcs.clothingSelectorUI != null)
                dcs.clothingSelectorUI.ResyncUIIfActiveFilterOn();

            foreach (DAZHairGroup item in dcs.hairItems)
                if (item != null && item.active && !item.locked)
                    dcs.SetActiveHairItem(item, false, false);

            if (dcs.hairSelectorUI != null)
                dcs.hairSelectorUI.ResyncUIIfActiveFilterOn();
        }

        private static JSONClass CloneJsonClassStatic(JSONClass jc)
        {
            return VpbImportSource.Clone(jc);
        }

        private static bool IsClothingItemStorableIdStatic(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return false;
            return sid.IndexOf("clothingItem#", StringComparison.OrdinalIgnoreCase) >= 0
                || sid.StartsWith("clothingItem", StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractClothingUrlFromStorableJsonStatic(JSONClass jc)
        {
            if (jc == null) return null;
            try
            {
                if (jc["url"] != null && !string.IsNullOrEmpty(jc["url"].Value)) return jc["url"].Value;
            }
            catch { }
            return null;
        }

        private static bool IsClothingAssetPathInUidStatic(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return false;
            int colon = uid.IndexOf(':');
            string pathPart = colon >= 0 ? uid.Substring(colon + 1) : uid;
            if (pathPart.IndexOf("/custom/clothing/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (pathPart.IndexOf("\\custom\\clothing\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static JSONClass ExtractAtomFromSceneHelper(JSONClass sceneJSON, string atomType)
        {
            if (sceneJSON == null || sceneJSON["atoms"] == null) return null;

            JSONArray atoms = sceneJSON["atoms"].AsArray;
            if (atoms == null) return null;

            for (int i = 0; i < atoms.Count; i++)
            {
                JSONClass atom = atoms[i].AsObject;
                if (atom == null) continue;
                if (atom["type"] != null && atom["type"].Value == atomType)
                {
                    JSONClass extracted = new JSONClass();
                    extracted["storables"] = atom["storables"];
                    if (atom["setUnlistedParamsToDefault"] != null)
                        extracted["setUnlistedParamsToDefault"] = atom["setUnlistedParamsToDefault"];
                    return extracted;
                }
            }
            return null;
        }

        private static void CleanPresetsHelper(JSONClass preset)
        {
            if (preset == null) return;

            JSONArray storables = preset["storables"] != null ? preset["storables"].AsArray : null;
            if (storables != null)
            {
                for (int i = 0; i < storables.Count; i++)
                {
                    JSONClass s = storables[i].AsObject;
                    if (s == null) continue;

                    if (s["id"] != null && s["id"].Value == "control")
                    {
                        if (s.HasKey("position")) s.Remove("position");
                        if (s.HasKey("rotation")) s.Remove("rotation");
                    }

                    if ((s["id"] != null && (s["id"].Value == "PosePresets" || s["id"].Value == "control"))
                        && s["presets"] != null)
                    {
                        CleanPresetsArrayHelper(s["presets"].AsArray);
                    }
                }
            }
            else if (preset["presets"] != null)
            {
                CleanPresetsArrayHelper(preset["presets"].AsArray);
            }
        }

        // VaM omits default On states and merge-load preserves target state, so inject On only when primary-control state is absent.
        private static readonly string[] PrimaryPoseControlIds =
            { "hipControl", "chestControl", "headControl", "rHandControl", "lHandControl", "rFootControl", "lFootControl" };

        private static void EnsurePrimaryPoseControlStatesHelper(JSONClass preset)
        {
            if (preset == null) return;
            JSONArray storables = preset["storables"] != null ? preset["storables"].AsArray : null;
            if (storables == null) return;

            for (int i = 0; i < storables.Count; i++)
            {
                JSONClass s = storables[i].AsObject;
                if (s == null || s["id"] == null) continue;
                string id = s["id"].Value;

                bool isPrimary = false;
                for (int k = 0; k < PrimaryPoseControlIds.Length; k++)
                    if (PrimaryPoseControlIds[k] == id) { isPrimary = true; break; }
                if (!isPrimary) continue;

                if (!s.HasKey("positionState")) { s["positionState"] = "On"; }
                if (!s.HasKey("rotationState")) { s["rotationState"] = "On"; }
            }
        }

        private static void CleanPresetsArrayHelper(JSONArray presets)
        {
            if (presets == null) return;
            for (int j = 0; j < presets.Count; j++)
            {
                JSONClass p = presets[j].AsObject;
                if (p != null && p["id"] != null && p["id"].Value == "control")
                {
                    if (p.HasKey("position")) p.Remove("position");
                    if (p.HasKey("rotation")) p.Remove("rotation");
                }
            }
        }

        internal static JSONClass WrapAtomNodeAsPreset(JSONClass atomNode)
        {
            if (atomNode == null) return null;
            JSONClass preset = new JSONClass();
            if (atomNode["storables"] != null)
            {
                preset["storables"] = atomNode["storables"];
            }
            if (atomNode["setUnlistedParamsToDefault"] != null)
            {
                preset["setUnlistedParamsToDefault"] = atomNode["setUnlistedParamsToDefault"];
            }
            return preset;
        }

        static void MaybeSetLastRestoredData(Atom atom, JSONClass preset, bool updateLastRestoredData)
        {
            if (!updateLastRestoredData || atom == null || preset == null) return;
            try { atom.SetLastRestoredData(preset, true, true); } catch { }
        }

        // Native preset load mutates lock and selection state as a side effect.
        internal sealed class PresetParamsSnapshot
        {
            public string StorableName;
            public JSONClass LockStore;
            public bool LoadPresetOnSelect;
            public string PresetName = "";
        }

        internal static PresetParamsSnapshot CapturePresetParamsSnapshot(Atom atom, string storableName)
        {
            var snap = new PresetParamsSnapshot { StorableName = storableName };
            if (atom == null || string.IsNullOrEmpty(storableName)) return snap;

            try
            {
                JSONStorable st = atom.GetStorableByID(storableName);
                if (st == null) return snap;

                JSONClass full = st.GetJSON();
                if (full != null && full["storable"] != null)
                {
                    snap.LockStore = CloneJsonClassStatic(full["storable"].AsObject);
                }

                JSONStorableBool lpos = st.GetBoolJSONParam("loadPresetOnSelect");
                if (lpos != null) snap.LoadPresetOnSelect = lpos.val;

                JSONStorableString ps = st.GetStringJSONParam("presetName");
                if (ps != null) snap.PresetName = ps.val;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning($"[VpbImport] CapturePresetParamsSnapshot failed for {storableName}: {ex.Message}");
            }
            return snap;
        }

        internal static void RestorePresetParamsSnapshot(Atom atom, PresetParamsSnapshot snap)
        {
            if (atom == null || snap == null || string.IsNullOrEmpty(snap.StorableName)) return;

            try
            {
                JSONStorable st = atom.GetStorableByID(snap.StorableName);
                if (st == null) return;

                if (snap.LockStore != null)
                {
                    JSONClass full = st.GetJSON();
                    if (full != null)
                    {
                        full["storable"] = CloneJsonClassStatic(snap.LockStore);
                        st.RestoreFromJSON(full);
                    }
                }

                JSONStorableBool lpos = st.GetBoolJSONParam("loadPresetOnSelect");
                if (lpos != null) lpos.val = snap.LoadPresetOnSelect;

                JSONStorableString ps = st.GetStringJSONParam("presetName");
                if (ps != null) ps.val = snap.PresetName;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning($"[VpbImport] RestorePresetParamsSnapshot failed for {snap.StorableName}: {ex.Message}");
            }
        }
    }
}
