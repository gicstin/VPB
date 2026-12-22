using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;
using SimpleJSON;
using UnityEngine;
using UnityEngine.UI;
using VPB.src.util;

namespace VPB
{
    // A preset card taken from a Person atom inside a packaged scene, for which no packaged .vap of the same kind exists.
    internal sealed class SceneExtractFileEntry : FileEntry
    {
        public readonly string Kind;
        public readonly string Fp;
        public readonly string PkgUid;
        public readonly string ScenePath;
        public readonly string AtomId;
        public readonly string Creator;
        public readonly int Gender;
        public readonly string VarPathLower;
        public readonly DateTime PackageCreationTime;

        public SceneExtractFileEntry(string kind, SceneExtractCardRow row, VarPackage pkg)
        {
            Kind = kind;
            Fp = row.Fp;
            PkgUid = row.PkgUid;
            ScenePath = row.ScenePath;
            AtomId = row.AtomId;
            int dot = row.PkgUid.IndexOf('.');
            Creator = dot > 0 ? row.PkgUid.Substring(0, dot) : row.PkgUid;
            Gender = row.Gender;
            VarPathLower = pkg != null && pkg.Path != null ? pkg.Path.Replace('\\', '/').ToLowerInvariant() : "";
            Uid = "sceneextract:" + kind + ":" + row.Fp;
            string atom = PathSafe(row.AtomId);
            string scenePath = PathSafe(row.ScenePath);
            Path = row.PkgUid + ":/" + scenePath + "#" + atom;
            string scene = System.IO.Path.GetFileNameWithoutExtension(scenePath);
            Name = atom + " \u00B7 " + scene + (row.UseCount > 1 ? " (x" + row.UseCount + ")" : "");
            Exists = true;
            // Dates come from the owning package so date sorts interleave these cards with ordinary presets.
            LastWriteTime = pkg != null ? pkg.LastWriteTime : new DateTime(2000, 1, 1);
            PackageCreationTime = pkg != null ? pkg.CreationTime : LastWriteTime;
        }

        // Cached once; Path.GetInvalidPathChars allocates a fresh array per call on Mono.
        private static readonly char[] s_invalidPathChars = System.IO.Path.GetInvalidPathChars();

        // Atom ids and zip entry names are free text, while Name and Path are handed to System.IO.Path by gallery code shared with real files, which throws on these characters.
        private static string PathSafe(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.IndexOfAny(s_invalidPathChars) < 0 ? s : string.Join("_", s.Split(s_invalidPathChars));
        }

        public string ThumbKey { get { return Kind + "_" + Fp; } }

        public override FileEntryStream OpenStream() { return null; }
        public override FileEntryStreamReader OpenStreamReader() { return null; }
    }

    public partial class GalleryPanel
    {
        private enum SceneExtractMode { Hide = 0, Show = 1, Only = 2 }

        private const string SceneExtractThumbDir = "Saves/PluginData/VPB/SceneExtracts";

        private static readonly Dictionary<string, List<SceneExtractFileEntry>> s_sceneExtractCards = new Dictionary<string, List<SceneExtractFileEntry>>();
        private static readonly Dictionary<string, int> s_sceneExtractCardsGeneration = new Dictionary<string, int>();
        private static Dictionary<string, string> s_sceneExtractCustomThumbs;
        private static readonly Dictionary<string, string> s_sceneExtractSceneThumbs = new Dictionary<string, string>();

        private SceneExtractMode _sceneExtractMode = SceneExtractMode.Show;
        private int _sceneExtractCountsGeneration = -1;
        private readonly List<SceneExtractFileEntry> _sceneExtractScratch = new List<SceneExtractFileEntry>();

        private static readonly string[] SkinKinds = { PresetFingerprint.Skin };
        private static readonly string[] ClothingKinds = { PresetFingerprint.Clothing };
        private static readonly string[] HairKinds = { PresetFingerprint.Hair };
        private static readonly string[] PoseKinds = { PresetFingerprint.Pose };
        private static readonly string[] AppearanceKinds = { PresetFingerprint.Appearance };
        private static readonly string[] MorphKinds = { PresetFingerprint.Morphs };
        private static readonly string[] PhysicsKinds = { PresetFingerprint.Breast, PresetFingerprint.Glute };

        private static string[] SceneExtractKindsForCategory(string categoryTitle)
        {
            switch (categoryTitle ?? "")
            {
                case "Skin": return SkinKinds;
                case "Clothing": return ClothingKinds;
                case "Hair": return HairKinds;
                case "Pose": return PoseKinds;
                case "Appearance": return AppearanceKinds;
                case "Morphs": return MorphKinds;
                case "Body Physics": return PhysicsKinds;
                default: return null;
            }
        }

        private string[] CurrentSceneExtractKinds()
        {
            return SceneExtractKindsForCategory(currentCategoryTitle);
        }

        private static VpbResourceType ResourceTypeForSceneExtractKind(string kind)
        {
            switch (kind)
            {
                case PresetFingerprint.Skin: return VpbResourceType.Skin;
                case PresetFingerprint.Clothing: return VpbResourceType.Clothing;
                case PresetFingerprint.Hair: return VpbResourceType.Hair;
                case PresetFingerprint.Pose: return VpbResourceType.Pose;
                case PresetFingerprint.Morphs: return VpbResourceType.Morphs;
                case PresetFingerprint.Breast: return VpbResourceType.BreastPhysics;
                case PresetFingerprint.Glute: return VpbResourceType.Glute;
                default: return VpbResourceType.Appearance;
            }
        }

        // Cards are presets with a known body gender and a single person, which is what the subfilter chips test.
        private bool SceneExtractPassesSubfilters(SceneExtractFileEntry c)
        {
            switch (c.Kind)
            {
                case PresetFingerprint.Clothing:
                {
                    ClothingSubfilter f = clothingSubfilter;
                    const ClothingSubfilter notPresets = ClothingSubfilter.Items | ClothingSubfilter.RealClothing | ClothingSubfilter.Decals
                        | ClothingSubfilter.Custom | ClothingSubfilter.CustomPreset;
                    if ((f & notPresets) != 0) return false;
                    return PassesBodyGender(c.Gender, (f & ClothingSubfilter.Male) != 0, (f & ClothingSubfilter.Female) != 0);
                }
                case PresetFingerprint.Hair:
                {
                    HairSubfilter f = hairSubfilter;
                    if ((f & (HairSubfilter.Items | HairSubfilter.Custom | HairSubfilter.CustomPreset)) != 0) return false;
                    return PassesBodyGender(c.Gender, (f & HairSubfilter.Male) != 0, (f & HairSubfilter.Female) != 0);
                }
                case PresetFingerprint.Appearance:
                {
                    if ((appearanceSubfilter & AppearanceSubfilter.Custom) != 0 && (appearanceSubfilter & AppearanceSubfilter.Presets) == 0) return false;
                    AppearanceGender g = c.Gender > 0 ? (AppearanceGender)c.Gender : AppearanceGender.Unknown;
                    return AppearanceGenderClassifier.PassesAppearanceGenderSubfilter(g, appearanceSubfilter);
                }
                case PresetFingerprint.Pose:
                    return posePeopleFilter != PosePeopleFilter.Dual;
                default:
                    return true;
            }
        }

        // Futa bodies wear female-mesh clothing and hair.
        private static bool PassesBodyGender(int gender, bool wantsMale, bool wantsFemale)
        {
            if (!wantsMale && !wantsFemale) return true;
            bool male = gender == (int)LooseVapGenderProbe.Gender.Male;
            bool female = gender == (int)LooseVapGenderProbe.Gender.Female || gender == (int)LooseVapGenderProbe.Gender.Futa;
            return (wantsMale && male) || (wantsFemale && female);
        }

        private static List<SceneExtractFileEntry> GetSceneExtractCards(string kind)
        {
            int gen = SceneExtractScanner.Generation;
            List<SceneExtractFileEntry> cards;
            int cachedGen;
            if (s_sceneExtractCards.TryGetValue(kind, out cards) && s_sceneExtractCardsGeneration.TryGetValue(kind, out cachedGen) && cachedGen == gen)
                return cards;

            var rows = new List<SceneExtractCardRow>();
            if (!VpbLocalDatabase.TryReadSceneExtractCards(kind, rows)) return cards ?? new List<SceneExtractFileEntry>();
            cards = new List<SceneExtractFileEntry>(rows.Count);
            lock (FileManager.packagesLock)
            {
                var byUid = FileManager.PackagesByUid;
                for (int i = 0; i < rows.Count; i++)
                {
                    VarPackage pkg = null;
                    if (byUid != null) byUid.TryGetValue(rows[i].PkgUid, out pkg);
                    cards.Add(new SceneExtractFileEntry(kind, rows[i], pkg));
                }
            }
            s_sceneExtractCards[kind] = cards;
            s_sceneExtractCardsGeneration[kind] = gen;
            return cards;
        }

        // The one predicate behind the grid, the tab count and the filter row count, so the three can never disagree.
        private void CollectVisibleSceneExtracts(string[] kinds, List<SceneExtractFileEntry> into)
        {
            into.Clear();
            if (kinds == null) return;
            if (currentGlobalSourceFilter == VPBConfig.GlobalSourceFilterValue.Local) return;
            if (SceneExtractsBlockedByPackageOnlyFilters()) return;

            string pathPrefix = null;
            if (!string.IsNullOrEmpty(currentPackagePathFilter))
            {
                string norm = currentPackagePathFilter.Replace('\\', '/').Trim().Trim('/');
                if (norm.Length > 0) pathPrefix = norm.ToLowerInvariant() + "/";
            }
            HashSet<string> creators = null;
            string creatorFilter = GetCreatorFilterForQueries();
            if (!string.IsNullOrEmpty(creatorFilter))
            {
                creators = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AddCreatorFilterPartsToSet(creatorFilter, creators);
            }
            for (int k = 0; k < kinds.Length; k++)
            {
                List<SceneExtractFileEntry> cards = GetSceneExtractCards(kinds[k]);
                for (int i = 0; i < cards.Count; i++)
                {
                    SceneExtractFileEntry c = cards[i];
                    if (creators != null && !creators.Contains(c.Creator)) continue;
                    if (pathPrefix != null && !c.VarPathLower.StartsWith(pathPrefix, StringComparison.Ordinal)) continue;
                    if (!SceneExtractPassesSubfilters(c)) continue;
                    into.Add(c);
                }
            }
        }

        // Filters that only package-backed rows can satisfy (tags, license, load state, hidden/old-only); cards never match them.
        private bool SceneExtractsBlockedByPackageOnlyFilters()
        {
            if (nameFilterQuery != null && !nameFilterQuery.IsEmpty && nameFilterQuery.RequiresSqlRefresh) return true;
            if (activeTags != null && activeTags.Count > 0) return true;
            if (_userTagAvailMode == UserTagAvailMode.FilterTaggedOnly) return true;
            if (_userTagAvailMode == UserTagAvailMode.FilterByTags && activeUserTags.Count > 0) return true;
            if (HasLicenseFilter()) return true;
            if (_browseLoadedMode != BrowseLoadedMode.Off) return true;
            return _browseHiddenCycle == BrowseFilterCycle.Only
                || _browseOldVersionsCycle == BrowseFilterCycle.Only
                || _browseAlwaysLoadedCycle == BrowseFilterCycle.Only
                || _browseUnusedCycle == BrowseFilterCycle.Only;
        }

        private int AppendSceneExtractCards(List<FileEntry> files)
        {
            // Tab counts were computed against older scan results; have the side tabs rebuild them.
            if (_sceneExtractCountsGeneration != SceneExtractScanner.Generation) categoriesCached = false;
            string[] kinds = CurrentSceneExtractKinds();
            if (files == null || kinds == null || _sceneExtractMode == SceneExtractMode.Hide) return 0;
            CollectVisibleSceneExtracts(kinds, _sceneExtractScratch);
            if (_sceneExtractMode == SceneExtractMode.Only) files.Clear();
            for (int i = 0; i < _sceneExtractScratch.Count; i++) files.Add(_sceneExtractScratch[i]);
            int added = _sceneExtractScratch.Count;
            _sceneExtractScratch.Clear();
            return added;
        }

        // Category tab counts come from SQL over real files; extracted cards are applied on top with the grid's own predicate.
        private void AddSceneExtractCountsToCategories(Dictionary<string, int> counts)
        {
            _sceneExtractCountsGeneration = SceneExtractScanner.Generation;
            if (counts == null || _sceneExtractMode == SceneExtractMode.Hide) return;
            var keys = new List<string>(counts.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                string[] kinds = SceneExtractKindsForCategory(keys[i]);
                if (kinds == null) continue;
                CollectVisibleSceneExtracts(kinds, _sceneExtractScratch);
                int n = _sceneExtractScratch.Count;
                _sceneExtractScratch.Clear();
                counts[keys[i]] = _sceneExtractMode == SceneExtractMode.Only ? n : counts[keys[i]] + n;
            }
        }

        private int CountVisibleSceneExtractsForCurrentCategory()
        {
            string[] kinds = CurrentSceneExtractKinds();
            if (kinds == null) return 0;
            CollectVisibleSceneExtracts(kinds, _sceneExtractScratch);
            int n = _sceneExtractScratch.Count;
            _sceneExtractScratch.Clear();
            return n;
        }

        private void AddSceneExtractFilterRow()
        {
            if (CurrentSceneExtractKinds() == null) return;
            int visible = CountVisibleSceneExtractsForCurrentCategory();
            AddBrowseFilterLabeledRow(
                VPBTranslation.T("gallery.filter.scene_extracts", "Extracted from scenes"),
                "stack-2",
                _sceneExtractMode != SceneExtractMode.Show,
                new string[]
                {
                    VPBTranslation.T("gallery.filter.seg_hide", "Hide"),
                    VPBTranslation.T("gallery.filter.seg_show", "Show"),
                    VPBTranslation.T("gallery.filter.seg_only", "Only") + " (" + visible + ")"
                },
                (int)_sceneExtractMode,
                i => SetSceneExtractMode((SceneExtractMode)i),
                "gallery.filter.tip.scene_extracts",
                "Presets from atoms in scenes that are not separate .vap presets.");
        }

        private void SetSceneExtractMode(SceneExtractMode mode)
        {
            if (_sceneExtractMode == mode) return;
            _sceneExtractMode = mode;
            categoriesCached = false;
            AfterBrowseFilterCycleChanged(fullRefresh: true);
        }

        internal bool TryApplySceneExtract(FileEntry file, Atom target = null)
        {
            var card = file as SceneExtractFileEntry;
            if (card == null) return false;

            if (target == null) target = GetBestTargetAtom();
            if (target == null || target.type != "Person")
            {
                LogUtil.LogWarning("[VPB.SceneExtract] Select a Person atom to apply " + card.Name + ".");
                return true;
            }
            if (card.Kind != PresetFingerprint.Skin)
            {
                StartCoroutine(ApplySceneExtractFromSceneRoutine(card, target));
                return true;
            }

            string json = VpbLocalDatabase.TryReadSceneExtractPayload(card.PkgUid, card.ScenePath, card.AtomId, card.Kind);
            JSONClass preset = null;
            try { preset = string.IsNullOrEmpty(json) ? null : JSON.Parse(json) as JSONClass; }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] preset parse failed for " + card.Path + ": " + ex.Message); }
            if (preset == null)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] No stored skin for " + card.Path + "; a rescan may be needed.");
                return true;
            }

            FileEntry source = null;
            try { source = FileManager.GetFileEntry(card.PkgUid + ":/" + card.ScenePath); }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] source scene lookup failed for " + card.Path + ": " + ex.Message); }
            if (source == null)
                LogUtil.LogWarning("[VPB.SceneExtract] source scene not registered, dependency prewarm skipped: " + card.PkgUid + ":/" + card.ScenePath);

            ApplySliceFromPackage(source, card.PkgUid, target, VpbResourceType.Skin, ClothingApplyMode.Replace, preset);
            return true;
        }

        // Prepares only the packages the slice references, because handing LoadPreset the scene file would read and scan the whole scene on the main thread.
        private void ApplySliceFromPackage(FileEntry source, string pkgUid, Atom target, VpbResourceType type, ClothingApplyMode mode, JSONClass slice, string managerOverride = null)
        {
            string storableOverride = managerOverride ?? ResolveStorableOverrideForType(type);
            VpbResourceType dispatch = storableOverride != null ? VpbResourceType.General : type;
            SceneLoadingUtils.PrewarmAndEnsureForPresetSlice(JsonSerializationUtil.Serialize(slice, 8192), pkgUid);
            VamOnDemandLoader.ForceRunPendingCoalescedVamRefresh("vpb_slice_prewarm_flush");
            bool clothing = type == VpbResourceType.Clothing || type == VpbResourceType.Appearance;
            bool hair = type == VpbResourceType.Hair || type == VpbResourceType.Appearance;
            if (clothing || hair) RefreshTargetClothingAndHairCatalog(target, clothing, hair);
            if (source != null) VarPresetPathFixups.Apply(slice, UI.NormalizePath(source.Uid));
            VpbImport.LoadPreset(source, target, dispatch, mode, presetJC: slice, storableNameOverride: storableOverride,
                skipDependencyPrewarm: true, sourcePrepared: true);
        }

        // Non-skin kinds are not stored; the atom is re-read from the scene off the main thread, inflating only up to the atom's end.
        private IEnumerator ApplySceneExtractFromSceneRoutine(SceneExtractFileEntry card, Atom target)
        {
            VarPackage pkg = null;
            lock (FileManager.packagesLock)
            {
                var byUid = FileManager.PackagesByUid;
                if (byUid != null) byUid.TryGetValue(card.PkgUid, out pkg);
            }
            int start, end;
            if (pkg == null || string.IsNullOrEmpty(pkg.Path)
                || !VpbLocalDatabase.TryReadSceneAtomRange(card.PkgUid, card.ScenePath, card.AtomId, out start, out end))
            {
                LogUtil.LogWarning("[VPB.SceneExtract] Package or atom range unavailable for " + card.Path + "; a rescan may be needed.");
                yield break;
            }

            string varPath = pkg.Path;
            JSONClass atom = null;
            string error = null;
            var done = new int[1];
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { atom = ReadSceneAtom(varPath, card.ScenePath, card.AtomId, start, end); }
                catch (Exception ex) { error = ex.Message; }
                finally { done[0] = 1; }
            });
            while (done[0] == 0) yield return null;

            if (atom == null)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] Could not read atom " + card.Path + ": " + (error ?? "not found"));
                yield break;
            }
            if (target == null)
                yield break;

            VpbResourceType type = ResourceTypeForSceneExtractKind(card.Kind);
            JSONClass slice = VpbImportSource.Slice(VpbImport.WrapAtomNodeAsPreset(atom), type);
            if (slice == null)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] Nothing to apply for " + card.Kind + " from " + card.Path);
                yield break;
            }
            JSONExtensions.ReplaceSelfPrefixWithPackageUidMutable(slice, card.PkgUid);

            FileEntry source = null;
            try { source = FileManager.GetFileEntry(card.PkgUid + ":/" + card.ScenePath); }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] source scene lookup failed for " + card.Path + ": " + ex.Message); }

            ClothingApplyMode mode = type == VpbResourceType.Appearance ? ResolveAppearanceClothingApplyModeFromConfig() : ClothingApplyMode.Replace;
            ApplySliceFromPackage(source, card.PkgUid, target, type, mode, slice);
        }

        // Worker thread: JSON.Parse keeps no shared state, unlike SimpleJSON's string ToString().
        internal static JSONClass ReadSceneAtom(string varPath, string scenePath, string atomId, int start, int end)
        {
            using (FileStream fs = File.Open(varPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Write | FileShare.Delete))
            using (var zip = new ZipFile(fs))
            {
                ZipEntry entry = zip.GetEntry(scenePath);
                if (entry == null) return null;
                int limit = start >= 0 && end > start ? end : (int)Math.Max(entry.Size, 0);
                byte[] buf = new byte[Math.Max(limit, 64 * 1024)];
                int total = 0, n;
                using (Stream s = zip.GetInputStream(entry))
                {
                    while (total < buf.Length && (n = s.Read(buf, total, buf.Length - total)) > 0)
                    {
                        total += n;
                        if (start >= 0 && total >= end) break;
                        if (total == buf.Length && start < 0) Array.Resize(ref buf, buf.Length * 2);
                    }
                }
                if (start >= 0 && total >= end)
                {
                    JSONClass atom = SceneAtomExtractor.ParseAtomWithoutPlayback(buf, start, end);
                    if (atom != null && atom["id"].Value == atomId) return atom;
                }
                if (start >= 0) return ReadSceneAtom(varPath, scenePath, atomId, -1, -1);
                // Malformed scenes carry no range; fall back to VaM's lenient parse of the whole file.
                int offset = total >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF ? 3 : 0;
                JSONArray atoms = JSON.Parse(System.Text.Encoding.UTF8.GetString(buf, offset, total - offset))["atoms"] as JSONArray;
                if (atoms == null) return null;
                for (int i = 0; i < atoms.Count; i++)
                {
                    JSONClass a = atoms[i] as JSONClass;
                    if (a == null || a["type"].Value != "Person" || a["id"].Value != atomId) continue;
                    JSONArray storables = a["storables"] as JSONArray;
                    for (int k = storables != null ? storables.Count - 1 : -1; k >= 0; k--)
                        if (SceneAtomExtractor.IsPlaybackStorable(storables[k]["id"].Value)) storables.Remove(k);
                    return a;
                }
                return null;
            }
        }

        private static string ResolveSceneExtractThumbnailPath(SceneExtractFileEntry card)
        {
            EnsureSceneExtractCustomThumbsLoaded();
            string custom;
            if (s_sceneExtractCustomThumbs.TryGetValue(card.ThumbKey, out custom)) return custom;

            string sceneKey = card.PkgUid + ":/" + card.ScenePath;
            string cached;
            if (s_sceneExtractSceneThumbs.TryGetValue(sceneKey, out cached)) return cached;

            string resolved = "";
            try
            {
                VarPackage pkg = FileManager.GetPackage(card.PkgUid, ensureInstalled: false);
                string jpgInternal = System.IO.Path.ChangeExtension(card.ScenePath, ".jpg").Replace('\\', '/');
                if (pkg != null && !string.IsNullOrEmpty(pkg.Path))
                {
                    string candidate = pkg.Path + ":/" + jpgInternal;
                    if (FileManager.FileExists(candidate)) resolved = candidate;
                }
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] scene thumbnail lookup failed for " + sceneKey + ": " + ex.Message); }
            s_sceneExtractSceneThumbs[sceneKey] = resolved;
            return resolved;
        }

        // Newest screenshot per card; names are "<kind>_<fp>.<ticks>.jpg" so a re-shot never collides with a cached decode.
        private static void EnsureSceneExtractCustomThumbsLoaded()
        {
            if (s_sceneExtractCustomThumbs != null) return;
            s_sceneExtractCustomThumbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(SceneExtractThumbDir)) return;
                string[] files = Directory.GetFiles(SceneExtractThumbDir, "*.jpg");
                Array.Sort(files, StringComparer.Ordinal);
                for (int i = 0; i < files.Length; i++)
                {
                    string name = System.IO.Path.GetFileName(files[i]);
                    int dot = name.IndexOf('.');
                    if (dot <= 0) continue;
                    s_sceneExtractCustomThumbs[name.Substring(0, dot)] = SceneExtractThumbDir + "/" + name;
                }
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] thumbnail folder read failed: " + ex.Message); }
        }

        private void BeginSceneExtractThumbnailCapture(SceneExtractFileEntry card)
        {
            if (card == null || SuperController.singleton == null) return;
            try
            {
                Directory.CreateDirectory(SceneExtractThumbDir);
                // VaM swaps .json for .jpg when it writes the shot.
                string saveName = SceneExtractThumbDir + "/" + card.ThumbKey + "." + DateTime.UtcNow.Ticks + ".json";
                string key = card.ThumbKey;
                SuperController.singleton.DoSaveScreenshot(saveName, imgPath =>
                {
                    EnsureSceneExtractCustomThumbsLoaded();
                    s_sceneExtractCustomThumbs[key] = (imgPath ?? "").Replace('\\', '/');
                    LogUtil.Log("[VPB.SceneExtract] thumbnail saved " + s_sceneExtractCustomThumbs[key]);
                    try { RefreshFiles(keepScroll: true, refreshDebugSource: "SceneExtractThumb"); }
                    catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] refresh after thumbnail failed: " + ex.Message); }
                });
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] screenshot start failed: " + ex.Message); }
        }

        // A scene atom named "Person#2" says nothing about its body; a male skin on a female body does not fit, so the card shows the source gender.
        private void ApplySceneExtractGenderBadge(GameObject btnGO, FileEntry file)
        {
            if (btnGO == null) return;
            var card = file as SceneExtractFileEntry;
            Transform tr = btnGO.transform.Find("SceneGenderBadge");
            Sprite spr = card != null ? UI.LoadGenderIconSprite((LooseVapGenderProbe.Gender)card.Gender) : null;
            if (spr == null)
            {
                if (tr != null && tr.gameObject.activeSelf) tr.gameObject.SetActive(false);
                return;
            }
            Image icon;
            if (tr == null)
            {
                GameObject go = new GameObject("SceneGenderBadge");
                go.transform.SetParent(btnGO.transform, false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.sizeDelta = new Vector2(32f, 32f);
                rt.anchoredPosition = new Vector2(6f, -6f);
                AddGalleryBadgeBackground(go);
                GameObject iconGO = new GameObject("Icon");
                iconGO.transform.SetParent(go.transform, false);
                icon = iconGO.AddComponent<Image>();
                icon.raycastTarget = false;
                icon.preserveAspect = true;
                RectTransform irt = icon.rectTransform;
                irt.anchorMin = new Vector2(0.18f, 0.18f);
                irt.anchorMax = new Vector2(0.82f, 0.82f);
                irt.offsetMin = Vector2.zero;
                irt.offsetMax = Vector2.zero;
                tr = go.transform;
            }
            else
            {
                Transform iconTr = tr.Find("Icon");
                icon = iconTr != null ? iconTr.GetComponent<Image>() : null;
            }
            if (icon != null && icon.sprite != spr) icon.sprite = spr;
            tr.SetAsLastSibling();
            if (!tr.gameObject.activeSelf) tr.gameObject.SetActive(true);
        }

        private void GridCtxAddSceneExtractActions(FileEntry file)
        {
            var card = file as SceneExtractFileEntry;
            if (card == null) return;
            GridCtxAddAction(
                VPBTranslation.T("gallery.gridctx.sceneskin_thumb", "Set Thumbnail (Screenshot)"),
                KeyCode.T, "T",
                GridCtxIcon("camera"),
                () =>
                {
                    CloseGridContextMenu();
                    BeginSceneExtractThumbnailCapture(card);
                });
        }
    }
}
