using System;
using System.Collections.Generic;
using UnityEngine;

namespace VPB
{
    public partial class GalleryPanel : MonoBehaviour
    {
        private void TboxAutoInstallSelectedPackages()
        {
            EnablePackageAutoLoad(selectedFiles);
        }

        private void EnablePackageAutoLoad(List<FileEntry> targets)
        {
            try
            {
                if (targets == null || targets.Count == 0)
                {
                    ShowTemporaryStatus("No selection.");
                    return;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int resolvedUids = 0;
                int installOk = 0;
                int loadOk = 0;
                int scanWlOk = 0;
                bool scanWlDirty = false;
                bool scanWlEnabled = ScanWhitelistManager.Instance.IsEnabled;

                try
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var f = targets[i];
                        if (f == null) continue;
                        if (!TryGetTboxResolvablePackageState(f, out string uid, out _, out _, out bool fiAi, out bool uidAl, out bool uidWl))
                            continue;
                        if (!seen.Add(uid)) continue;
                        resolvedUids++;
                        bool localScene = LocalSceneGallerySupport.TryResolveSavesSceneJson(f, out string absLocalJson, out _, false);
                        bool pendingScanWlChange = scanWlEnabled && !localScene && !uidWl;
                        if (fiAi && uidAl && !pendingScanWlChange) continue;

                        if (localScene)
                        {
                            if (!fiAi)
                            {
                                try
                                {
                                    f.SetAutoInstall(true);
                                    installOk++;
                                }
                                catch (Exception ex)
                                {
                                    LogUtil.LogError("[VPB] TboxAutoInstallSelectedPackages local scene " + uid + ": " + ex.Message);
                                }
                                try
                                {
                                    if (LocalSceneGallerySupport.InstallDependenciesForSceneJsonFile(absLocalJson))
                                    {
                                        try { FileManagerBridge.Refresh("tbox_autoinstall_local_scene", RefreshScope.Both); } catch { }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    LogUtil.LogError("[VPB] TboxAutoInstallSelectedPackages local scene deps " + uid + ": " + ex.Message);
                                }
                            }
                            continue;
                        }

                        AutoInstallStep step = SetPackageAutoInstall(uid, true);
                        if (step.ScanWhitelist) { scanWlOk++; scanWlDirty = true; }
                        if (step.Install) installOk++;
                        if (step.Load) loadOk++;
                    }
                }
                finally
                {
                    if (loadOk > 0)
                    {
                        try { AutoLoadPackagesManager.Instance.Save(); }
                        catch (Exception ex)
                        {
                            LogUtil.LogError("[VPB] TboxAutoInstallSelectedPackages SaveAutoLoad: " + ex.Message);
                        }
                    }
                }

                if (resolvedUids == 0)
                {
                    ShowTemporaryStatus("No packages or local scenes in selection.");
                    return;
                }
                if (scanWlDirty)
                {
                    try { ScanWhitelistManager.Instance.Save(); } catch { }
                    try { BeginScanWlBadgePulseFromFiles(targets); } catch { }
                }

                if (installOk == 0 && loadOk == 0 && scanWlOk == 0)
                {
                    ShowTemporaryStatus("Nothing to enable for current selection.", 2f);
                    return;
                }

                // SetAutoInstall no longer moves .var files here; refresh grid so AI badges match the updated lookup.
                try { if (recyclingGrid != null) recyclingGrid.Refresh(); } catch { }
                try { RefreshTboxConditionalActionButtons(); } catch { }
                try { DetailStripRefreshBadgesForSelection(); } catch { }
                ShowTemporaryStatus($"Autoinstall: {installOk}, auto-load: {loadOk}, scan-whitelist: {scanWlOk} (install at next launch).", 2.5f);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] TboxAutoInstallSelectedPackages error: " + ex);
                ShowTemporaryStatus("Autoinstall failed. See log.", 2f);
            }
        }

        private void TboxHideSelectedPackages()
        {
            TboxHideSelectedPackages(IsCtrlHeld());
        }

        private void TboxHideSelectedPackages(bool escalateToPackage)
        {
            try
            {
                if (selectedFiles == null || selectedFiles.Count == 0)
                {
                    ShowTemporaryStatus("No selection.");
                    return;
                }

                var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int resolvableTargets = 0;
                int ok = 0;
                int failed = 0;

                using (var hideMarkers = new VpbLocalDatabase.HideMarkerWriteSession())
                {
                    for (int i = 0; i < selectedFiles.Count; i++)
                    {
                        var f = selectedFiles[i];
                        if (f == null) continue;
                        if (!TryGetTboxHideTarget(f, escalateToPackage, out TboxHideTargetKind kind, out string key, out bool hidden))
                            continue;
                        if (!seenTargets.Add(key)) continue;
                        resolvableTargets++;
                        if (hidden) continue;

                        try
                        {
                            bool hid;
                            switch (kind)
                            {
                                case TboxHideTargetKind.LocalSceneJson:
                                    hid = PackageHidePrefs.TryEnsureLocalSceneJsonHidden(f);
                                    break;
                                case TboxHideTargetKind.LocalPreset:
                                    f.SetHidden(true);
                                    hid = f.IsHidden();
                                    break;
                                case TboxHideTargetKind.VarItem:
                                    hid = PackageHidePrefs.SetVarItemHidden(f, true, hideMarkers);
                                    break;
                                default:
                                    hid = PackageHidePrefs.SetPackageHiddenForEntry(f, true, hideMarkers);
                                    break;
                            }
                            if (hid) ok++;
                            else failed++;
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            LogUtil.LogError("[VPB] TboxHideSelectedPackages " + key + ": " + ex.Message);
                        }
                    }
                }

                if (resolvableTargets == 0)
                {
                    ShowTemporaryStatus("No packages, local scenes, or local presets in selection.");
                    return;
                }

                if (ok > 0)
                {
                    try { RemoveCurrentGalleryEntriesMatchingHideFilter(); } catch { }
                    try { if (recyclingGrid != null) recyclingGrid.Refresh(); } catch { }
                    try { RefreshSelectionVisuals(); } catch { }
                }
                try { RefreshTboxConditionalActionButtons(); } catch { }

                if (ok == 0)
                    ShowTemporaryStatus(failed > 0 ? "Hide failed (see log)." : "Nothing to hide.", 2f);
                else
                    ShowTemporaryStatus($"Hidden {ok}" + (escalateToPackage ? " package(s)" : "") + (failed > 0 ? $", {failed} skipped." : "."), 2f);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] TboxHideSelectedPackages error: " + ex);
                ShowTemporaryStatus("Hide failed. See log.", 2f);
            }
        }

        private void RemoveCurrentGalleryEntriesMatchingHideFilter()
        {
            if (currentFilteredFiles == null || currentFilteredFiles.Count == 0) return;

            var removedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = currentFilteredFiles.Count - 1; i >= 0; i--)
            {
                var fe = currentFilteredFiles[i];
                if (fe == null) continue;
                if (!PackageHidePrefs.IsExcludedByGalleryHideFilter(fe)) continue;
                try
                {
                    if (!string.IsNullOrEmpty(fe.Path)) removedPaths.Add(fe.Path);
                }
                catch { }
                currentFilteredFiles.RemoveAt(i);
            }

            if (lastFilteredFiles != null && removedPaths.Count > 0)
            {
                try
                {
                    lastFilteredFiles.RemoveAll(f => f != null && !string.IsNullOrEmpty(f.Path) && removedPaths.Contains(f.Path));
                    InvalidateGalleryPreHideFileListSnapshot();
                }
                catch { }
            }

            if (removedPaths.Count == 0) return;

            if (selectedFiles != null)
            {
                try
                {
                    selectedFiles.RemoveAll(f => f != null && removedPaths.Contains(f.Path));
                }
                catch { }
            }

            if (selectedFilePaths != null)
            {
                foreach (var p in removedPaths)
                    selectedFilePaths.Remove(p);
            }

            if (!string.IsNullOrEmpty(selectedPath) && removedPaths.Contains(selectedPath))
            {
                if (selectedFiles != null && selectedFiles.Count > 0)
                {
                    selectedPath = selectedFiles[0].Path;
                    try { SetHoverPath(selectedFiles[0]); } catch { }
                }
                else
                {
                    selectedPath = null;
                    try { SetHoverPath(""); } catch { }
                }
            }

            try
            {
                if (recyclingGrid != null)
                {
                    recyclingGrid.SetItemCount(DisplayedFiles.Count);
                    recyclingGrid.Refresh();
                }
            }
            catch { }
            try { UpdatePaginationText(); } catch { }
            try { RefreshSelectionVisuals(); } catch { }
        }

        private void TboxUnhideSelectedPackages()
        {
            TboxUnhideSelectedPackages(IsCtrlHeld());
        }

        private void TboxUnhideSelectedPackages(bool escalateToPackage)
        {
            try
            {
                if (selectedFiles == null || selectedFiles.Count == 0)
                {
                    ShowTemporaryStatus("No selection.");
                    return;
                }

                var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int resolvableTargets = 0;
                int ok = 0;
                int failed = 0;

                using (var hideMarkers = new VpbLocalDatabase.HideMarkerWriteSession())
                {
                    for (int i = 0; i < selectedFiles.Count; i++)
                    {
                        var f = selectedFiles[i];
                        if (f == null) continue;
                        if (!TryGetTboxHideTarget(f, escalateToPackage, out TboxHideTargetKind kind, out string key, out bool hidden))
                            continue;
                        if (!seenTargets.Add(key)) continue;
                        resolvableTargets++;
                        if (!hidden) continue;

                        try
                        {
                            bool unhid;
                            switch (kind)
                            {
                                case TboxHideTargetKind.LocalSceneJson:
                                    unhid = PackageHidePrefs.TryRemoveLocalSceneJsonHide(f);
                                    break;
                                case TboxHideTargetKind.LocalPreset:
                                    f.SetHidden(false);
                                    unhid = !f.IsHidden();
                                    break;
                                case TboxHideTargetKind.VarItem:
                                    unhid = false;
                                    if (PackageHidePrefs.IsVarItemHidden(f))
                                        unhid |= PackageHidePrefs.SetVarItemHidden(f, false, hideMarkers);
                                    if (PackageHidePrefs.IsPackageVarHidden(f))
                                        unhid |= PackageHidePrefs.SetPackageHiddenForEntry(f, false, hideMarkers);
                                    break;
                                default:
                                    unhid = PackageHidePrefs.SetPackageHiddenForEntry(f, false, hideMarkers);
                                    break;
                            }
                            if (unhid) ok++;
                            else failed++;
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            LogUtil.LogError("[VPB] TboxUnhideSelectedPackages " + key + ": " + ex.Message);
                        }
                    }
                }

                if (resolvableTargets == 0)
                {
                    ShowTemporaryStatus("No packages, local scenes, or local presets in selection.");
                    return;
                }

                if (ok > 0)
                {
                    try { if (recyclingGrid != null) recyclingGrid.Refresh(); } catch { }
                    try { RefreshSelectionVisuals(); } catch { }
                }
                try { RefreshTboxConditionalActionButtons(); } catch { }

                if (ok == 0)
                    ShowTemporaryStatus(failed > 0 ? "Unhide failed (see log)." : "Nothing hidden in selection.", 2f);
                else
                    ShowTemporaryStatus($"Unhid {ok}" + (failed > 0 ? $", {failed} failed." : "."), 2f);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] TboxUnhideSelectedPackages error: " + ex);
                ShowTemporaryStatus("Unhide failed. See log.", 2f);
            }
        }

        /// <summary>Which of VPB's lists one auto-install change wrote.</summary>
        internal struct AutoInstallStep
        {
            public bool ScanWhitelist;
            public bool Install;
            public bool Load;
            public bool Any { get { return ScanWhitelist || Install || Load; } }
        }

        /// <summary>
        /// Turns auto-install on or off for one package the way the toolbox does: the scan whitelist override
        /// (when the whitelist is on), VPB's AutoInstall list and its auto-load list. The caller saves the
        /// scan whitelist and the auto-load list once (both are written with save off). Takes effect at the
        /// next VaM start (VamHookPlugin.TryAutoInstall).
        /// </summary>
        internal static AutoInstallStep SetPackageAutoInstall(string uid, bool on)
        {
            var step = new AutoInstallStep();
            string caller = on ? "TboxAutoInstallSelectedPackages" : "TboxDisableAutoInstallSelectedPackages";
            try
            {
                if (ScanWhitelistManager.Instance.IsEnabled)
                    step.ScanWhitelist = on
                        ? ScanWhitelistManager.Instance.AddUidOverride(uid)
                        : ScanWhitelistManager.Instance.RemoveUidOverride(uid);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] " + caller + " ScanWhitelist " + uid + ": " + ex.Message);
            }

            string path = ResolveVarPathForUid(uid);
            if (string.IsNullOrEmpty(path)) return step;

            try
            {
                var fe = FileManager.GetFileEntry(path, true);
                if (fe is VarFileEntry vfe && vfe.IsAutoInstall() != on)
                {
                    vfe.SetAutoInstall(on);
                    step.Install = true;
                }
                else if (fe is SystemFileEntry sfe && sfe.isVar && sfe.IsAutoInstall() != on)
                {
                    sfe.SetAutoInstall(on);
                    step.Install = true;
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] " + caller + " SetAutoInstall " + uid + ": " + ex.Message);
            }

            try
            {
                if (AutoLoadPackagesManager.Instance != null && AutoLoadPackagesManager.Instance.IsAutoLoad(uid) != on)
                {
                    AutoLoadPackagesManager.Instance.SetAutoLoad(uid, on, save: false);
                    step.Load = true;
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] " + caller + " SetAutoLoad " + uid + ": " + ex.Message);
            }
            return step;
        }

        private void TboxDisableAutoInstallSelectedPackages()
        {
            DisablePackageAutoLoad(selectedFiles);
        }

        private void DisablePackageAutoLoad(List<FileEntry> targets)
        {
            try
            {
                if (targets == null || targets.Count == 0)
                {
                    ShowTemporaryStatus("No selection.");
                    return;
                }

                var seenUid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int resolvableUids = 0;
                int installOk = 0;
                int loadOk = 0;
                int scanWlOk = 0;
                bool scanWlDirty = false;
                bool scanWlEnabled = ScanWhitelistManager.Instance.IsEnabled;

                try
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var f = targets[i];
                        if (f == null) continue;
                        if (!TryGetTboxResolvablePackageState(f, out string uid, out _, out _, out bool fiAi, out bool uidAl, out bool uidWl))
                            continue;
                        if (!seenUid.Add(uid)) continue;
                        resolvableUids++;
                        bool localScene = LocalSceneGallerySupport.TryResolveSavesSceneJson(f, out _, out _, false);
                        bool pendingScanWlChange = scanWlEnabled && !localScene && uidWl;
                        if (!fiAi && !uidAl && !pendingScanWlChange) continue;

                        if (localScene)
                        {
                            if (fiAi)
                            {
                                try
                                {
                                    f.SetAutoInstall(false);
                                    installOk++;
                                }
                                catch (Exception ex)
                                {
                                    LogUtil.LogError("[VPB] TboxDisableAutoInstallSelectedPackages local scene " + uid + ": " + ex.Message);
                                }
                            }
                            continue;
                        }

                        AutoInstallStep step = SetPackageAutoInstall(uid, false);
                        if (step.ScanWhitelist) { scanWlOk++; scanWlDirty = true; }
                        if (step.Install) installOk++;
                        if (step.Load) loadOk++;
                    }
                }
                finally
                {
                    if (loadOk > 0)
                    {
                        try { AutoLoadPackagesManager.Instance.Save(); }
                        catch (Exception ex)
                        {
                            LogUtil.LogError("[VPB] TboxDisableAutoInstallSelectedPackages SaveAutoLoad: " + ex.Message);
                        }
                    }
                }

                if (resolvableUids == 0)
                {
                    ShowTemporaryStatus("No packages or local scenes in selection.");
                    return;
                }

                if (scanWlDirty)
                {
                    try { ScanWhitelistManager.Instance.Save(); } catch { }
                    try { BeginScanWlBadgePulseFromFiles(targets); } catch { }
                }

                try { if (recyclingGrid != null) recyclingGrid.Refresh(); } catch { }
                try { RefreshTboxConditionalActionButtons(); } catch { }
                try { DetailStripRefreshBadgesForSelection(); } catch { }

                if (installOk == 0 && loadOk == 0 && scanWlOk == 0)
                    ShowTemporaryStatus("No auto-install or auto-load flags to clear for selection.", 2f);
                else
                    ShowTemporaryStatus($"Cleared autoinstall: {installOk}, auto-load: {loadOk}, scan-whitelist: {scanWlOk}.", 2.5f);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] TboxDisableAutoInstallSelectedPackages error: " + ex);
                ShowTemporaryStatus("Clear autoinstall failed. See log.", 2f);
            }
        }

        private void TboxScanWhitelistTemporaryForSelection()
        {
            try
            {
                if (!ScanWhitelistManager.Instance.IsEnabled)
                {
                    ShowTemporaryStatus("Scan whitelist is disabled. Enable it in VPB settings first.", 2.5f);
                    return;
                }
                if (selectedFiles == null || selectedFiles.Count == 0)
                {
                    ShowTemporaryStatus("No selection.", 1.5f);
                    return;
                }

                var seenUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var addUids = new List<string>();
                var selectedRootUids = new List<string>();

                for (int i = 0; i < selectedFiles.Count; i++)
                {
                    var f = selectedFiles[i];
                    if (f == null) continue;
                    if (!TryGetTboxResolvablePackageState(f, out string uid, out _, out _, out _, out _, out _)) continue;
                    if (!seenUids.Add(uid)) continue;
                    if (LocalSceneGallerySupport.TryResolveSavesSceneJson(f, out _, out _, false)) continue;
                    selectedRootUids.Add(uid);
                    if (ScanWhitelistManager.Instance.IsUidOverrideIncluded(uid)) continue;
                    addUids.Add(uid);
                }

                // Include full dependency trees for selected packages (session-only; not persisted).
                var depCandidateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < selectedRootUids.Count; i++)
                {
                    string uid = selectedRootUids[i];
                    if (string.IsNullOrEmpty(uid)) continue;
                    try
                    {
                        var deps = FileManager.GetDependenciesDeep(uid, 2);
                        if (deps == null || deps.Count == 0) continue;
                        foreach (var depId in deps)
                        {
                            if (string.IsNullOrEmpty(depId)) continue;
                            depCandidateIds.Add(depId);
                        }
                    }
                    catch { }
                }
                foreach (var depId in depCandidateIds)
                {
                    if (string.IsNullOrEmpty(depId)) continue;
                    if (ScanWhitelistManager.Instance.IsUidOverrideIncluded(depId)) continue;
                    if (!seenUids.Add(depId)) continue;
                    addUids.Add(depId);
                }

                if (addUids.Count == 0)
                {
                    ShowTemporaryStatus("Nothing new to temporarily whitelist for this session.", 2f);
                    return;
                }

                List<string> added = ScanWhitelistManager.Instance.AddTemporaryUidOverrides(addUids);
                int addedCount = added != null ? added.Count : 0;
                if (addedCount <= 0)
                {
                    ShowTemporaryStatus("Nothing new to temporarily whitelist for this session.", 2f);
                    return;
                }

                try { BeginScanWlBadgePulse(added ?? addUids); } catch { }
                try { RefreshVisibleGridVisualsOnly(); } catch { }
                try { RefreshTboxConditionalActionButtons(); } catch { }
                try { DetailStripRefreshBadgesForSelection(); } catch { }
                ShowTemporaryStatus($"Temporarily whitelisted {addedCount} package(s) for this VaM session.", 2.5f);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("[VPB] TboxScanWhitelistTemporaryForSelection error: " + ex);
                ShowTemporaryStatus("Temporary whitelist failed. See log.", 2f);
            }
        }
    }
}
