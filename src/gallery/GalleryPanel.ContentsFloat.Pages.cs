using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;
using SimpleJSON;
using UnityEngine;
using UnityEngine.UI;
using VPB.src.util;

namespace VPB
{
    public partial class GalleryPanel
    {
        private const long ContentsMaxSceneBytes = 256L * 1024 * 1024;
        private const int ContentsMaxPresetBytes = 16 * 1024 * 1024;
        private const int ContentsMaxHintPresets = 60;
        private const int ContentsMaxHintPayloads = 300;

        private int _contentsRequestId;
        private JSONClass _contentsSourceView;
        private VpbResourceType? _contentsSourceOwnType;
        // False while a page loads: the empty interim list must not overwrite the scroll position Back is about to restore.
        private bool _contentsPageReady;
        private ContentsRow _contentsPickedTexture;
        private string _contentsSlotTarget;
        private string _contentsSlotType;
        private string _contentsSlotReason;
        private Color _contentsSlotIdle;
        private bool _contentsSlotIdleKnown;
        // Slots picked by hand this session, by texture; they win over every suggestion.
        private readonly Dictionary<string, SlotChoice> _contentsManualSlots = new Dictionary<string, SlotChoice>(StringComparer.Ordinal);

        private struct ContentsSection
        {
            public ContentKind Kind;
            public string Title;
            public bool Listed;
            public ContentsSection(ContentKind kind, string title, bool listed) { Kind = kind; Title = title; Listed = listed; }
        }

        private static readonly ContentsSection[] ContentsPackageSections =
        {
            new ContentsSection(ContentKind.Scene, "Scenes", true),
            new ContentsSection(ContentKind.AppearancePreset, "Appearance presets", true),
            new ContentsSection(ContentKind.ClothingPreset, "Clothing presets", true),
            new ContentsSection(ContentKind.HairPreset, "Hair presets", true),
            new ContentsSection(ContentKind.SkinPreset, "Skin presets", true),
            new ContentsSection(ContentKind.MorphPreset, "Morph presets", true),
            new ContentsSection(ContentKind.PosePreset, "Pose presets", true),
            new ContentsSection(ContentKind.BreastPreset, "Breast physics presets", true),
            new ContentsSection(ContentKind.GlutePreset, "Glute physics presets", true),
            new ContentsSection(ContentKind.PluginPreset, "Plugin presets", true),
            new ContentsSection(ContentKind.GeneralPreset, "General presets", true),
            new ContentsSection(ContentKind.ClothingItem, "Clothing items", true),
            new ContentsSection(ContentKind.ClothingItemPreset, "Clothing item presets", true),
            new ContentsSection(ContentKind.HairItem, "Hair items", true),
            new ContentsSection(ContentKind.HairItemPreset, "Hair item presets", true),
            new ContentsSection(ContentKind.Texture, "Textures", false),
            new ContentsSection(ContentKind.MorphFile, "Morph files", false),
            new ContentsSection(ContentKind.Asset, "Assets", false),
            new ContentsSection(ContentKind.Script, "Scripts", false),
            new ContentsSection(ContentKind.OtherPreset, "Other presets", false)
        };

        internal void OpenContentsFor(FileEntry file)
        {
            if (file == null) return;
            var card = file as SceneExtractFileEntry;
            string uid = card != null ? card.PkgUid : PackageHidePrefs.TryGetPackageUidForEntry(file);
            if (string.IsNullOrEmpty(uid))
            {
                LogUtil.LogWarning("[VPB.Contents] No package behind " + (file.Path ?? file.Uid) + "; nothing to show.");
                ShowTemporaryStatus(VPBTranslation.T("gallery.contents.no_package", "View contents works on items inside a package."), 3f);
                return;
            }

            SaveContentsScrollToPage();
            ShowContentsFloat();
            ContentsPage root = _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Package, PkgUid = uid, Title = uid });
            if (card != null)
            {
                _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Scene, PkgUid = uid, InternalPath = card.ScenePath, Title = VpbContentCatalog.StemOf(card.ScenePath) });
                _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Source, PkgUid = uid, InternalPath = card.ScenePath, AtomId = card.AtomId, Title = card.AtomId });
            }
            else
            {
                var vfe = file as VarFileEntry;
                string ip = vfe != null && !(file is PackageListEntry) ? (vfe.InternalPath ?? "").Replace('\\', '/') : "";
                ContentKind kind = ip.Length > 0 ? VpbContentCatalog.Classify(ip, null) : ContentKind.Other;
                if (kind == ContentKind.Scene)
                    _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Scene, PkgUid = uid, InternalPath = ip, Title = VpbContentCatalog.StemOf(ip) });
                else if (ContentsKindOpensAsSource(kind))
                    _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Source, PkgUid = uid, InternalPath = ip, Title = VpbContentCatalog.StemOf(ip) });
                else if (ContentsKindIsItemFile(kind))
                    root.HighlightPath = ip;
            }
            ShowCurrentContentsPage();
        }

        // Item files and the presets stored beside them apply the way their own cards do.
        private static bool ContentsKindIsItemFile(ContentKind kind)
        {
            return kind == ContentKind.ClothingItem || kind == ContentKind.HairItem
                || kind == ContentKind.ClothingItemPreset || kind == ContentKind.HairItemPreset;
        }

        private static bool ContentsKindOpensAsSource(ContentKind kind)
        {
            return kind >= ContentKind.AppearancePreset && kind <= ContentKind.GlutePreset;
        }

        private static VarPackage ResolveContentsPackage(string uid)
        {
            try { return FileManager.GetPackage(uid, ensureInstalled: false); }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.Contents] package lookup failed for " + uid + ": " + ex.Message);
                return null;
            }
        }

        private void ShowCurrentContentsPage()
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null) return;
            int req = ++_contentsRequestId;
            _contentsPageReady = false;
            _contentsAllRows.Clear();
            _contentsSourceView = null;
            _contentsSourceOwnType = null;
            _contentsPickedTexture = null;
            _contentsFloatLastFirstIdx = -1;
            ContentThumbs.CancelPending();
            SetContentsSlotBarVisible(page.Kind == ContentsPageKind.Textures);
            if (page.Kind == ContentsPageKind.Textures) RefreshContentsSlotBar();

            if (_contentsFloatTitle != null) _contentsFloatTitle.text = page.PkgUid;
            if (_contentsFloatCrumb != null)
            {
                var sb = new StringBuilder(96);
                for (int i = _contentsNav.Count - 1, shown = 0; i >= 0 && shown < 3; i--, shown++)
                {
                    ContentsPage p = _contentsNav[i];
                    if (!string.Equals(p.PkgUid, page.PkgUid, StringComparison.OrdinalIgnoreCase)) break;
                    sb.Insert(0, (p.Kind == ContentsPageKind.Package ? "Package" : p.Title) + (shown > 0 ? "  >  " : ""));
                    if (p.Kind == ContentsPageKind.Package) break;
                }
                _contentsFloatCrumb.text = sb.ToString();
            }
            if (_contentsFloatFilter != null)
            {
                _contentsFloatSuppressEvents = true;
                try { _contentsFloatFilter.text = page.FilterText ?? ""; }
                finally { _contentsFloatSuppressEvents = false; }
            }
            SetContentsStatus(VPBTranslation.T("gallery.contents.loading", "Loading\u2026"));
            RebuildContentsView();

            VarPackage pkg = ResolveContentsPackage(page.PkgUid);
            if (pkg == null || string.IsNullOrEmpty(pkg.Path))
            {
                SetContentsStatus("Package " + page.PkgUid + " is not in the library.");
                return;
            }
            if (page.Kind == ContentsPageKind.Package) StartCoroutine(ContentsLoadPackage(page, pkg, req));
            else if (page.Kind == ContentsPageKind.Scene) StartCoroutine(ContentsLoadScene(page, pkg, req));
            else if (page.Kind == ContentsPageKind.Textures) StartCoroutine(ContentsLoadTextures(page, pkg, req));
            else StartCoroutine(ContentsLoadSource(page, pkg, req));
        }

        private static string ContentsFormatSize(long bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / (1024f * 1024f)).ToString("0.0") + " MB";
            return Math.Max(1, bytes / 1024) + " KB";
        }

        private IEnumerator ContentsLoadPackage(ContentsPage page, VarPackage pkg, int req)
        {
            string uid = page.PkgUid, varPath = pkg.Path;
            int codePage = pkg.ZipNameCodePage;
            List<ContentEntry> entries = null;
            string error = null;
            var done = new int[1];
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { entries = VpbContentCatalog.Get(uid, varPath, codePage); }
                catch (Exception ex) { error = ex.Message; }
                finally { done[0] = 1; }
            });
            while (done[0] == 0) yield return null;
            if (req != _contentsRequestId) yield break;
            if (entries == null)
            {
                LogUtil.LogWarning("[VPB.Contents] could not list " + uid + " (" + varPath + "): " + (error ?? "file missing"));
                SetContentsStatus("Could not read " + uid + ".");
                yield break;
            }

            var thumbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Kind != ContentKind.Thumbnail) continue;
                string tp = entries[i].InternalPath;
                thumbs[tp.Substring(0, tp.Length - VpbContentCatalog.ExtensionOf(tp).Length)] = tp;
            }

            int listed = 0, textureCount = 0;
            for (int si = 0; si < ContentsPackageSections.Length; si++)
            {
                ContentsSection section = ContentsPackageSections[si];
                int headerIndex = _contentsAllRows.Count;
                int count = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    ContentEntry e = entries[i];
                    if (e.Kind != section.Kind) continue;
                    count++;
                    if (!section.Listed) continue;
                    int lastSlash = e.InternalPath.LastIndexOf('/');
                    string folder = lastSlash > 0 ? VpbContentCatalog.LeafOf(e.InternalPath.Substring(0, lastSlash)) : "";
                    var row = new ContentsRow
                    {
                        Section = section.Title,
                        Label = VpbContentCatalog.LeafOf(e.InternalPath),
                        Detail = (ContentsKindIsItemFile(section.Kind) ? folder + "  " : "") + ContentsFormatSize(e.Size),
                        Key = e.InternalPath,
                        Entry = e,
                        CanOpen = e.Kind == ContentKind.Scene || ContentsKindOpensAsSource(e.Kind),
                        CanApply = ContentsKindOpensAsSource(e.Kind) || ContentsKindIsItemFile(e.Kind)
                    };
                    string thumbPath;
                    if (thumbs.TryGetValue(e.InternalPath.Substring(0, e.InternalPath.Length - VpbContentCatalog.ExtensionOf(e.InternalPath).Length), out thumbPath))
                        ContentsSetRowThumb(row, uid, varPath, codePage, thumbPath);
                    _contentsAllRows.Add(row);
                }
                if (count == 0) continue;
                listed += section.Listed ? count : 0;
                bool opensTextures = section.Kind == ContentKind.Texture;
                if (opensTextures) textureCount = count;
                _contentsAllRows.Insert(headerIndex, new ContentsRow
                {
                    IsHeader = true,
                    OpensTextures = opensTextures,
                    CanOpen = opensTextures,
                    Section = section.Title,
                    Label = section.Title + " (" + count + ")",
                    Detail = section.Listed || opensTextures ? "" : "not listed yet"
                });
            }

            if (listed == 0 && textureCount > 0)
            {
                // Nothing but textures to act on, so the package page would only be a detour: this page becomes the texture list.
                page.Kind = ContentsPageKind.Textures;
                page.Title = "Textures";
                if (_contentsNav.Count >= 2 && _contentsNav[_contentsNav.Count - 2].SameTarget(page)) _contentsNav.Pop();
                ShowCurrentContentsPage();
                yield break;
            }

            if (!string.IsNullOrEmpty(page.HighlightPath))
            {
                for (int i = 0; i < _contentsAllRows.Count; i++)
                {
                    if (!string.Equals(_contentsAllRows[i].Key, page.HighlightPath, StringComparison.OrdinalIgnoreCase)) continue;
                    page.ScrollY = Mathf_Max0((i - 2) * ContentsRowStride());
                    break;
                }
                page.HighlightPath = null;
            }
            SetContentsStatus(entries.Count + " files, " + listed + " listed. Target: " + ContentsTargetLabel());
            RebuildContentsView();
            _contentsPageReady = true;
        }

        private static float Mathf_Max0(float v) { return v < 0f ? 0f : v; }

        private static void ContentsSetRowThumb(ContentsRow row, string pkgUid, string varPath, int codePage, string internalPath)
        {
            row.ThumbKey = pkgUid + ":/" + internalPath;
            row.ThumbVarPath = varPath;
            row.ThumbCodePage = codePage;
            row.ThumbInternalPath = internalPath;
        }

        private static JSONClass ContentsParsePreset(byte[] buf, int length)
        {
            int offset = length >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF ? 3 : 0;
            return JSON.Parse(Encoding.UTF8.GetString(buf, offset, length - offset)) as JSONClass;
        }

        private string ContentsTargetLabel()
        {
            Atom target = GetBestTargetAtom();
            return target != null && target.type == "Person" ? target.uid : "no Person selected";
        }

        private IEnumerator ContentsLoadScene(ContentsPage page, VarPackage pkg, int req)
        {
            string uid = page.PkgUid, scenePath = page.InternalPath, varPath = pkg.Path;
            int codePage = pkg.ZipNameCodePage;
            var atoms = new List<SceneExtractCardRow>();
            string error = null;
            var done = new int[1];
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    VpbLocalDatabase.TryReadSceneAtoms(uid, scenePath, atoms);
                    if (atoms.Count == 0) ContentsExtractSceneAtoms(uid, varPath, codePage, scenePath, atoms);
                }
                catch (Exception ex) { error = ex.Message; }
                finally { done[0] = 1; }
            });
            while (done[0] == 0) yield return null;
            if (req != _contentsRequestId) yield break;
            if (error != null) LogUtil.LogWarning("[VPB.Contents] scene read failed for " + uid + ":/" + scenePath + ": " + error);

            if (atoms.Count > 0)
                _contentsAllRows.Add(new ContentsRow { IsHeader = true, Section = "Person atoms", Label = "Person atoms (" + atoms.Count + ")" });
            for (int i = 0; i < atoms.Count; i++)
            {
                SceneExtractCardRow a = atoms[i];
                LooseVapGenderProbe.Gender g = a.Gender > 0 ? (LooseVapGenderProbe.Gender)a.Gender : LooseVapGenderProbe.Gender.Unknown;
                _contentsAllRows.Add(new ContentsRow
                {
                    Section = "Person atoms",
                    Label = a.AtomId,
                    Detail = a.Fp ?? "",
                    GenderIcon = g,
                    Key = a.AtomId,
                    Atom = a,
                    CanOpen = true
                });
            }
            SetContentsStatus(atoms.Count > 0 ? atoms.Count + " Person atoms." : (error != null ? "Could not read this scene." : "No Person atoms in this scene."));
            RebuildContentsView();
            _contentsPageReady = true;
        }

        // Worker thread: used when the scene-extract scan has no rows for this scene yet.
        private static void ContentsExtractSceneAtoms(string uid, string varPath, int codePage, string scenePath, List<SceneExtractCardRow> into)
        {
            byte[] buf;
            int length;
            if (!ContentsReadEntry(varPath, codePage, scenePath, ContentsMaxSceneBytes, out buf, out length)) return;
            var found = new List<SceneAtomExtractor.AtomRecord>();
            SceneAtomExtractor.Extract(buf, length, uid, found);
            for (int i = 0; i < found.Count; i++)
            {
                into.Add(new SceneExtractCardRow
                {
                    PkgUid = uid,
                    ScenePath = scenePath,
                    AtomId = found[i].AtomId,
                    Fp = found[i].Character,
                    Gender = (int)LooseVapGenderProbe.Resolve(found[i].Character, false)
                });
            }
        }

        private static bool ContentsReadEntry(string varPath, int codePage, string internalPath, long maxBytes, out byte[] buf, out int length)
        {
            buf = null;
            length = 0;
            using (ZipFile zip = VarPackage.OpenZipFileForRead(varPath, codePage))
            {
                ZipEntry entry = zip.GetEntry(internalPath);
                if (entry == null || entry.Size > maxBytes) return false;
                buf = new byte[Math.Max(entry.Size, 4096)];
                using (Stream s = zip.GetInputStream(entry))
                {
                    int n;
                    while (length < buf.Length && (n = s.Read(buf, length, buf.Length - length)) > 0) length += n;
                }
                return true;
            }
        }

        private IEnumerator ContentsLoadSource(ContentsPage page, VarPackage pkg, int req)
        {
            string uid = page.PkgUid, path = page.InternalPath, atomId = page.AtomId, varPath = pkg.Path;
            int codePage = pkg.ZipNameCodePage;
            JSONClass atom = null, preset = null;
            string error = null;
            var done = new int[1];
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (atomId != null)
                    {
                        int start, end;
                        if (!VpbLocalDatabase.TryReadSceneAtomRange(uid, path, atomId, out start, out end)) start = end = -1;
                        atom = ReadSceneAtom(varPath, path, atomId, start, end);
                    }
                    else
                    {
                        byte[] buf;
                        int length;
                        if (ContentsReadEntry(varPath, codePage, path, ContentsMaxPresetBytes, out buf, out length))
                            preset = ContentsParsePreset(buf, length);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                finally { done[0] = 1; }
            });
            while (done[0] == 0) yield return null;
            if (req != _contentsRequestId) yield break;

            JSONClass view = atom != null ? VpbImport.WrapAtomNodeAsPreset(atom) : preset;
            if (view == null)
            {
                LogUtil.LogWarning("[VPB.Contents] could not read " + uid + ":/" + path + (atomId != null ? "#" + atomId : "") + ": " + (error ?? "not found or too large"));
                SetContentsStatus("Could not read this " + (atomId != null ? "atom" : "preset") + ".");
                yield break;
            }
            // SELF: paths are pinned to the package here: an item that finishes loading after the apply would otherwise resolve them with no package in scope and fail.
            JSONExtensions.ReplaceSelfPrefixWithPackageUidMutable(view, uid);
            _contentsSourceView = view;

            _contentsSourceOwnType = atomId != null ? (VpbResourceType?)null : VpbContentCatalog.OwnTypeOf(VpbContentCatalog.Classify(path, null));
            List<ContentPart> parts = VpbContentParts.Project(view, uid, _contentsSourceOwnType);
            ContentsAddPartSection(parts, ContentPartKind.WholeType, "Apply whole", uid);
            ContentsAddPartSection(parts, ContentPartKind.ClothingItem, "Clothing items", uid);
            ContentsAddPartSection(parts, ContentPartKind.HairItem, "Hair items", uid);
            ContentsAddPartSection(parts, ContentPartKind.SkinSlot, "Textures in use", uid);
            ContentsAddPartSection(parts, ContentPartKind.Material, "Materials", uid);
            ContentsAddPartSection(parts, ContentPartKind.Morph, "Morphs", uid);
            SetContentsStatus((parts.Count == 0 ? "Nothing to apply here. " : "") + "Target: " + ContentsTargetLabel());
            RebuildContentsView();
            _contentsPageReady = true;
        }

        private void ContentsAddPartSection(List<ContentPart> parts, ContentPartKind kind, string title, string selfUid)
        {
            int headerIndex = _contentsAllRows.Count;
            int count = 0;
            bool whole = kind == ContentPartKind.WholeType;
            bool isSlot = kind == ContentPartKind.SkinSlot;
            for (int i = 0; i < parts.Count; i++)
            {
                ContentPart part = parts[i];
                if (part.Kind != kind) continue;
                count++;
                bool packaged = !whole && !string.IsNullOrEmpty(part.PackageUid);
                VarPackage owner = packaged ? ResolveContentsPackage(part.PackageUid) : null;
                bool missing = packaged && owner == null;
                string other = !packaged || part.PackageUid == selfUid ? "" : "  " + part.PackageUid;
                string detail;
                if (missing) detail = "missing: " + part.PackageUid;
                else if (isSlot) detail = VpbContentCatalog.LeafOf(part.Detail) + other;
                else if (kind == ContentPartKind.Material)
                    detail = part.Count + (part.Count == 1 ? " setting" : " settings") + (string.IsNullOrEmpty(part.Detail) ? "" : ", " + part.Detail);
                else if (whole) detail = part.Count > 1 ? part.Count + " items" : "";
                else detail = (part.Detail ?? "") + other;
                var row = new ContentsRow
                {
                    Section = title,
                    Label = part.DisplayName,
                    Detail = detail,
                    Key = kind + ":" + (part.StorableId != null ? part.StorableId + "." : "") + (part.ItemUid ?? part.DisplayName),
                    Part = part,
                    CanApply = !missing,
                    CanSelect = !whole && !missing
                };
                int sep = isSlot && owner != null ? part.Detail.IndexOf(":/", StringComparison.Ordinal) : -1;
                if (sep > 0) ContentsSetRowThumb(row, part.PackageUid, owner.Path, owner.ZipNameCodePage, part.Detail.Substring(sep + 2));
                _contentsAllRows.Add(row);
            }
            if (count > 0)
                _contentsAllRows.Insert(headerIndex, new ContentsRow { IsHeader = true, Section = title, Label = title + (whole ? "" : " (" + count + ")") });
        }

        private void ContentsOpenRow(ContentsRow row)
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null) return;
            SaveContentsScrollToPage();
            if (row.OpensTextures)
                _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Textures, PkgUid = page.PkgUid, Title = "Textures" });
            else if (row.Atom != null)
                _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Source, PkgUid = page.PkgUid, InternalPath = row.Atom.ScenePath, AtomId = row.Atom.AtomId, Title = row.Atom.AtomId });
            else if (row.Entry != null && row.Entry.Kind == ContentKind.Scene)
                _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Scene, PkgUid = page.PkgUid, InternalPath = row.Entry.InternalPath, Title = VpbContentCatalog.StemOf(row.Entry.InternalPath) });
            else if (row.Entry != null)
                _contentsNav.Push(new ContentsPage { Kind = ContentsPageKind.Source, PkgUid = page.PkgUid, InternalPath = row.Entry.InternalPath, Title = VpbContentCatalog.StemOf(row.Entry.InternalPath) });
            else return;
            ShowCurrentContentsPage();
        }

        private Atom ContentsRequireTarget()
        {
            Atom target = GetBestTargetAtom();
            if (target != null && target.type == "Person") return target;
            SetContentsStatus("Select a Person atom first.");
            LogUtil.LogWarning("[VPB.Contents] Apply skipped: no Person atom selected.");
            return null;
        }

        private void ContentsApplyRow(ContentsRow row)
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null) return;
            if (row.Entry != null) ContentsApplyEntry(page, row.Entry);
            else if (row.Part != null && row.Part.Kind == ContentPartKind.WholeType) ContentsApplyWhole(page, row.Part.Type);
            else if (row.Part != null) ContentsApplyParts(page, row.Part.Kind, new List<ContentPart> { row.Part });
        }

        private bool ContentsApplyParts(ContentsPage page, ContentPartKind kind, List<ContentPart> parts)
        {
            switch (kind)
            {
                case ContentPartKind.SkinSlot: return ContentsApplySkinSlots(page, parts);
                case ContentPartKind.Material: return ContentsApplyMaterials(page, parts);
                case ContentPartKind.Morph: return ContentsApplyMorphs(page, parts);
                default: return ContentsApplyItems(page, parts);
            }
        }

        private void ContentsApplySelected()
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null || ContentsRequireTarget() == null) return;
            var groups = new Dictionary<ContentPartKind, List<ContentPart>>();
            var keys = new Dictionary<ContentPartKind, List<string>>();
            for (int i = 0; i < _contentsAllRows.Count; i++)
            {
                ContentsRow row = _contentsAllRows[i];
                if (!row.CanSelect || row.Part == null || !page.Selected.Contains(row.Key)) continue;
                // Clothing and hair items go through one merge together.
                ContentPartKind group = row.Part.Kind == ContentPartKind.HairItem ? ContentPartKind.ClothingItem : row.Part.Kind;
                if (!groups.ContainsKey(group))
                {
                    groups[group] = new List<ContentPart>();
                    keys[group] = new List<string>();
                }
                groups[group].Add(row.Part);
                keys[group].Add(row.Key);
            }
            int steps = 0, applied = 0;
            foreach (KeyValuePair<ContentPartKind, List<ContentPart>> g in groups)
            {
                // Only what was applied leaves the selection, so a failed group can be tried again.
                if (!ContentsApplyParts(page, g.Key, g.Value)) continue;
                page.Selected.ExceptWith(keys[g.Key]);
                steps++;
                applied += g.Value.Count;
            }
            if (steps > 1) SetContentsStatus("Applied " + applied + " parts in " + steps + " steps. Undo takes them back one step at a time.");
            if (steps > 0) RebuildContentsView();
        }

        private FileEntry ContentsSourceEntry(ContentsPage page, string internalPath)
        {
            try { return FileManager.GetFileEntry(page.PkgUid + ":/" + internalPath); }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.Contents] file lookup failed for " + page.PkgUid + ":/" + internalPath + ": " + ex.Message);
                return null;
            }
        }

        // Item files route by their path; preset files apply their own folder's type, so the gallery's current tab plays no part.
        private void ContentsApplyEntry(ContentsPage page, ContentEntry entry)
        {
            if (ContentsKindOpensAsSource(entry.Kind))
            {
                StartCoroutine(ContentsApplyPresetFile(page, entry));
                return;
            }
            FileEntry file = ContentsSourceEntry(page, entry.InternalPath);
            if (file == null)
            {
                SetContentsStatus("Could not open " + VpbContentCatalog.LeafOf(entry.InternalPath) + ".");
                LogUtil.LogWarning("[VPB.Contents] Apply skipped, file not resolvable: " + page.PkgUid + ":/" + entry.InternalPath);
                return;
            }
            var sw = Stopwatch.StartNew();
            bool ok = ContentsExecuteItemFile(file);
            LogUtil.Log("[VPB.Contents] apply item file " + file.Uid + " result=" + ok + " ms=" + sw.ElapsedMilliseconds);
            SetContentsStatus(ok ? "Applied " + VpbContentCatalog.LeafOf(entry.InternalPath) + "." : "Nothing was applied; see the log.");
        }

        // Clothing and hair applied from this window follow its own Merge toggle instead of the gallery's Add/Replace mode.
        private bool ContentsExecuteItemFile(FileEntry file)
        {
            bool? previous = _dragDropReplaceModeOverride;
            _dragDropReplaceModeOverride = !ContentsMergeClothing;
            try { return ExecuteAutoActionForFile(file); }
            finally { _dragDropReplaceModeOverride = previous; }
        }

        private IEnumerator ContentsApplyPresetFile(ContentsPage page, ContentEntry entry)
        {
            Atom target = ContentsRequireTarget();
            VarPackage pkg = ResolveContentsPackage(page.PkgUid);
            VpbResourceType? ownType = VpbContentCatalog.OwnTypeOf(entry.Kind);
            if (target == null || pkg == null || ownType == null) yield break;
            string varPath = pkg.Path, path = entry.InternalPath;
            int codePage = pkg.ZipNameCodePage;
            JSONClass preset = null;
            string error = null;
            var done = new int[1];
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    byte[] buf;
                    int length;
                    if (ContentsReadEntry(varPath, codePage, path, ContentsMaxPresetBytes, out buf, out length))
                        preset = ContentsParsePreset(buf, length);
                }
                catch (Exception ex) { error = ex.Message; }
                finally { done[0] = 1; }
            });
            while (done[0] == 0) yield return null;
            if (preset == null)
            {
                LogUtil.LogWarning("[VPB.Contents] could not read preset " + page.PkgUid + ":/" + path + ": " + (error ?? "not found or too large"));
                SetContentsStatus("Could not read " + VpbContentCatalog.LeafOf(path) + ".");
                yield break;
            }
            ContentsApplySlice(page.PkgUid, path, null, preset, ownType.Value, target);
        }

        private void ContentsPushUndo(Atom target)
        {
            Action undo = CaptureAtomSnapshotAction(target);
            if (undo != null) PushUndo(undo, DescribeUndoTargetAtom("Contents", target));
            else LogUtil.LogWarning("[VPB.Contents] no undo snapshot for " + target.uid + "; this apply cannot be undone.");
        }

        private void ContentsApplyWhole(ContentsPage page, VpbResourceType type)
        {
            Atom target = ContentsRequireTarget();
            if (target == null || _contentsSourceView == null) return;
            ContentsApplySlice(page.PkgUid, page.InternalPath, page.AtomId, _contentsSourceView, type, target);
        }

        private void ContentsApplySlice(string pkgUid, string internalPath, string atomId, JSONClass view, VpbResourceType type, Atom target)
        {
            JSONClass slice = VpbImportSource.Slice(view, type);
            if (slice == null)
            {
                SetContentsStatus("This source has no " + VpbContentParts.WholeTypeLabel(type).ToLowerInvariant() + ".");
                return;
            }
            JSONExtensions.ReplaceSelfPrefixWithPackageUidMutable(slice, pkgUid);
            ClothingApplyMode mode = ClothingApplyMode.Replace;
            if (type == VpbResourceType.Appearance) mode = ResolveAppearanceClothingApplyModeFromConfig();
            else if (type == VpbResourceType.Clothing || type == VpbResourceType.Hair || type == VpbResourceType.Morphs) mode = ContentsMergeClothing ? ClothingApplyMode.Merge : ClothingApplyMode.Replace;

            FileEntry source = null;
            try { source = FileManager.GetFileEntry(pkgUid + ":/" + internalPath); }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] source lookup failed for " + pkgUid + ":/" + internalPath + ": " + ex.Message); }

            var sw = Stopwatch.StartNew();
            ContentsPushUndo(target);
            ApplySliceFromPackage(source, pkgUid, target, type, mode, slice);
            LogUtil.Log("[VPB.Contents] apply " + type + " mode=" + mode + " source=" + pkgUid + ":/" + internalPath
                + (atomId != null ? "#" + atomId : "") + " target=" + target.uid + " ms=" + sw.ElapsedMilliseconds);
            SetContentsStatus("Applied " + VpbContentParts.WholeTypeLabel(type).ToLowerInvariant() + " to " + target.uid + ".");
        }

        // The merge itself loads nothing; the picked items' own packages are registered first, and only those.
        private void ContentsPrepareItemPackages(string pkgUid, Atom target, List<ContentPart> picked)
        {
            var clothing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hair = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < picked.Count; i++)
                (picked[i].Kind == ContentPartKind.HairItem ? hair : clothing).Add(picked[i].ItemUid);
            var root = new JSONClass();
            if (clothing.Count > 0) root["clothing"] = VpbImport.BuildOutfitComponentSlice(_contentsSourceView, VpbResourceType.Clothing, clothing);
            if (hair.Count > 0) root["hair"] = VpbImport.BuildOutfitComponentSlice(_contentsSourceView, VpbResourceType.Hair, hair);
            SceneLoadingUtils.PrewarmAndEnsureForPresetSlice(JsonSerializationUtil.Serialize(root, 8192), pkgUid);
            VamOnDemandLoader.ForceRunPendingCoalescedVamRefresh("vpb_contents_items_prewarm_flush");
            RefreshTargetClothingAndHairCatalog(target, clothing.Count > 0, hair.Count > 0);
        }

        private bool ContentsApplyItems(ContentsPage page, List<ContentPart> picked)
        {
            Atom target = ContentsRequireTarget();
            if (target == null || _contentsSourceView == null) return false;
            var uids = new List<string>(picked.Count);
            for (int i = 0; i < picked.Count; i++) uids.Add(picked[i].ItemUid);

            var sw = Stopwatch.StartNew();
            bool replace = !ContentsMergeClothing;
            Action undo = CaptureAtomSnapshotAction(target);
            int undoDepth = undoStack.Count;
            ContentsPrepareItemPackages(page.PkgUid, target, picked);
            if (replace) ContentsReplaceWithItemFiles(page.PkgUid, picked);
            VpbImport.MergeAppearanceOutfitItems(ContentsSourceEntry(page, page.InternalPath), target, uids, _contentsSourceView);
            if (undo != null)
            {
                // Each replaced item pushed an undo step of its own; one step back to the state before all of it takes their place.
                while (undoStack.Count > undoDepth)
                {
                    undoStack.Pop();
                    if (undoLabelStack != null && undoLabelStack.Count > 0) undoLabelStack.Pop();
                }
                PushUndo(undo, DescribeUndoTargetAtom("Contents", target));
            }
            else LogUtil.LogWarning("[VPB.Contents] no undo snapshot for " + target.uid + "; this apply cannot be undone in one step.");
            LogUtil.Log("[VPB.Contents] apply items=" + uids.Count + " replace=" + (replace ? 1 : 0) + " source=" + page.PkgUid + ":/" + page.InternalPath
                + (page.AtomId != null ? "#" + page.AtomId : "") + " target=" + target.uid + " ms=" + sw.ElapsedMilliseconds);
            SetContentsStatus((replace ? "Replaced with " : "Added ") + uids.Count + (uids.Count == 1 ? " item on " : " items on ") + target.uid + ".");
            return true;
        }

        // Replace mode: each picked item first goes the way its own card would, which takes off what it displaces; the merge then sets its materials.
        private void ContentsReplaceWithItemFiles(string pkgUid, List<ContentPart> picked)
        {
            for (int i = 0; i < picked.Count; i++)
            {
                string uid = picked[i].ItemUid ?? "";
                if (uid.StartsWith("SELF:/", StringComparison.Ordinal)) uid = pkgUid + uid.Substring(4);
                bool applied = false;
                try
                {
                    FileEntry entry = FileManager.GetVarFileEntry(uid);
                    applied = entry != null && ContentsExecuteItemFile(entry);
                }
                catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] replace pass failed for " + uid + ": " + ex.Message); }
                if (!applied) LogUtil.LogWarning("[VPB.Contents] no item file found for " + uid + "; it was added without taking anything off.");
            }
        }

        private IEnumerator ContentsLoadTextures(ContentsPage page, VarPackage pkg, int req)
        {
            string uid = page.PkgUid, varPath = pkg.Path;
            int codePage = pkg.ZipNameCodePage;
            List<ContentEntry> textures = null;
            var hints = new Dictionary<string, SlotChoice>(StringComparer.Ordinal);
            string error = null;
            var done = new int[1];
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    List<ContentEntry> entries = VpbContentCatalog.Get(uid, varPath, codePage);
                    if (entries == null) return;
                    var found = new List<ContentEntry>();
                    for (int i = 0; i < entries.Count; i++)
                        if (entries[i].Kind == ContentKind.Texture) found.Add(entries[i]);
                    found.Sort((a, b) => string.Compare(a.InternalPath, b.InternalPath, StringComparison.OrdinalIgnoreCase));
                    if (found.Count > 0) ContentsCollectSlotHints(uid, varPath, codePage, entries, hints);
                    textures = found;
                }
                catch (Exception ex) { error = ex.Message; }
                finally { done[0] = 1; }
            });
            while (done[0] == 0) yield return null;
            if (req != _contentsRequestId) yield break;
            if (textures == null)
            {
                LogUtil.LogWarning("[VPB.Contents] could not list textures of " + uid + " (" + varPath + "): " + (error ?? "file missing"));
                SetContentsStatus("Could not read " + uid + ".");
                yield break;
            }

            string folder = null;
            int known = 0;
            for (int i = 0; i < textures.Count; i++)
            {
                ContentEntry e = textures[i];
                int slash = e.InternalPath.LastIndexOf('/');
                string f = slash > 0 ? e.InternalPath.Substring(0, slash) : "";
                if (f != folder)
                {
                    folder = f;
                    _contentsAllRows.Add(new ContentsRow { IsHeader = true, Section = f, Label = f.Length > 0 ? f : "(package root)" });
                }
                SlotChoice slot;
                string key = TextureSlots.KeyFor(uid, e.InternalPath);
                if (!_contentsManualSlots.TryGetValue(key, out slot) && !hints.TryGetValue(key, out slot)) slot = TextureSlots.FromName(e.InternalPath);
                if (slot.IsComplete) known++;
                var row = new ContentsRow
                {
                    Section = f,
                    Label = VpbContentCatalog.LeafOf(e.InternalPath),
                    Key = e.InternalPath,
                    Entry = e,
                    IsTexture = true,
                    Slot = slot,
                    TextureUrl = uid + ":/" + e.InternalPath
                };
                row.Detail = ContentsTextureDetail(row);
                ContentsSetRowThumb(row, uid, varPath, codePage, e.InternalPath);
                _contentsAllRows.Add(row);
            }
            SetContentsStatus(textures.Count + " textures, slot known for " + known + ". Target: " + ContentsTargetLabel());
            RefreshContentsSlotBar();
            RebuildContentsView();
            _contentsPageReady = true;
        }

        private static string ContentsTextureDetail(ContentsRow row)
        {
            SlotChoice slot = row.Slot;
            string where = slot.IsComplete ? TextureSlots.Label(slot.Target, slot.Type) + " (" + slot.Reason + ")"
                : !string.IsNullOrEmpty(slot.Target) ? TextureSlots.Label(slot.Target, null) + ", kind unknown"
                : !string.IsNullOrEmpty(slot.Type) ? slot.Type + ", place unknown"
                : "no slot guess";
            return where + "\n" + ContentsFormatSize(row.Entry.Size);
        }

        // Worker thread, strongest hint first: a preset in this package that uses the file, then a scene skin anywhere in the library that does.
        private static void ContentsCollectSlotHints(string uid, string varPath, int codePage, List<ContentEntry> entries, Dictionary<string, SlotChoice> into)
        {
            int read = 0;
            for (int i = 0; i < entries.Count && read < ContentsMaxHintPresets; i++)
            {
                ContentEntry e = entries[i];
                if (e.Kind != ContentKind.AppearancePreset && e.Kind != ContentKind.SkinPreset) continue;
                read++;
                try
                {
                    byte[] buf;
                    int length;
                    if (!ContentsReadEntry(varPath, codePage, e.InternalPath, ContentsMaxPresetBytes, out buf, out length)) continue;
                    TextureSlots.CollectReferences(ContentsParsePreset(buf, length), uid, "used by " + VpbContentCatalog.LeafOf(e.InternalPath), into);
                }
                catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] slot hints skipped " + uid + ":/" + e.InternalPath + ": " + ex.Message); }
            }

            var payloads = new List<KeyValuePair<string, string>>();
            VpbLocalDatabase.TryReadSkinPayloadsMentioning(uid, payloads, ContentsMaxHintPayloads);
            for (int i = 0; i < payloads.Count; i++)
            {
                try { TextureSlots.CollectReferences(JSON.Parse(payloads[i].Value), payloads[i].Key, "used by a scene in " + payloads[i].Key, into); }
                catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] slot hints skipped a scene skin of " + payloads[i].Key + ": " + ex.Message); }
            }
        }

        private void ContentsPickTexture(ContentsRow row)
        {
            _contentsPickedTexture = row;
            // A missing half of the guess keeps the last choice, so a pack of unnamed tattoos needs the slot picked once.
            if (!string.IsNullOrEmpty(row.Slot.Target)) _contentsSlotTarget = row.Slot.Target;
            if (!string.IsNullOrEmpty(row.Slot.Type)) _contentsSlotType = row.Slot.Type;
            bool chosen = !string.IsNullOrEmpty(_contentsSlotTarget) && !string.IsNullOrEmpty(_contentsSlotType);
            _contentsSlotReason = row.Slot.IsComplete ? row.Slot.Reason : (chosen ? "kept from the last texture, check it" : null);
            RefreshContentsSlotBar();
            UpdateContentsVisibleRows(true);
        }

        private void ContentsPickSlotTarget(string target)
        {
            _contentsSlotTarget = target;
            ContentsRememberManualSlot();
        }

        private void ContentsPickSlotType(string type)
        {
            _contentsSlotType = type;
            ContentsRememberManualSlot();
        }

        private void ContentsRememberManualSlot()
        {
            ContentsPage page = _contentsNav.Current;
            ContentsRow row = _contentsPickedTexture;
            _contentsSlotReason = null;
            if (page != null && row != null && !string.IsNullOrEmpty(_contentsSlotTarget) && !string.IsNullOrEmpty(_contentsSlotType))
            {
                row.Slot = new SlotChoice { Target = _contentsSlotTarget, Type = _contentsSlotType, Reason = "picked by you" };
                row.Detail = ContentsTextureDetail(row);
                _contentsManualSlots[TextureSlots.KeyFor(page.PkgUid, row.Key)] = row.Slot;
                _contentsSlotReason = row.Slot.Reason;
                UpdateContentsVisibleRows(true);
            }
            RefreshContentsSlotBar();
        }

        private void RefreshContentsSlotBar()
        {
            if (_contentsSlotBarTitle == null) return;
            foreach (KeyValuePair<string, Image> kv in _contentsSlotTargetButtons) ContentsTintSlotButton(kv.Value, kv.Key == _contentsSlotTarget);
            foreach (KeyValuePair<string, Image> kv in _contentsSlotTypeButtons) ContentsTintSlotButton(kv.Value, kv.Key == _contentsSlotType);
            if (_contentsPickedTexture == null)
            {
                _contentsSlotBarTitle.text = "Click a texture, then pick where it goes.";
                return;
            }
            string slot = !string.IsNullOrEmpty(_contentsSlotTarget) ? TextureSlots.Label(_contentsSlotTarget, _contentsSlotType)
                : !string.IsNullOrEmpty(_contentsSlotType) ? "? " + _contentsSlotType : "pick a slot";
            _contentsSlotBarTitle.text = _contentsPickedTexture.Label + "  >  " + slot + (string.IsNullOrEmpty(_contentsSlotReason) ? "" : "  (" + _contentsSlotReason + ")");
        }

        private void ContentsTintSlotButton(Image img, bool on)
        {
            if (img == null) return;
            if (!_contentsSlotIdleKnown)
            {
                _contentsSlotIdle = img.color;
                _contentsSlotIdleKnown = true;
            }
            img.color = on ? ContentsSlotOn : _contentsSlotIdle;
        }

        // Null with a status line when the picked target and kind do not name a slot.
        private string ContentsPickedSlotParam()
        {
            string param = TextureSlots.ParamFor(_contentsSlotTarget, _contentsSlotType);
            if (param != null) return param;
            SetContentsStatus(string.IsNullOrEmpty(_contentsSlotTarget) || string.IsNullOrEmpty(_contentsSlotType)
                ? "Pick where it goes and what kind it is."
                : TextureSlots.Label(_contentsSlotTarget, null) + " has no " + _contentsSlotType + " slot.");
            return null;
        }

        private static string ContentsStorableFor(Atom target, string slotTarget)
        {
            string[] ids = TextureSlots.StorableIdsFor(slotTarget);
            if (ids.Length == 1) return ids[0];
            DAZCharacterSelector selector = VpbSkinRegionMap.FindSelector(target);
            return ids[selector != null && selector.gender == DAZCharacterSelector.Gender.Male ? 1 : 0];
        }

        private static string ContentsGenitalBlendNote(Atom target, string slotTarget, string slotType)
        {
            if (slotTarget != "torso" && slotTarget != "genitals") return "";
            JSONStorable textures = target.GetStorableByID("textures");
            JSONStorableBool blend = textures != null ? textures.GetBoolJSONParam("autoBlendGenitalTextures") : null;
            if (blend == null || !blend.val) return "";
            if (slotTarget == "torso") return " Genitals are blended from the torso automatically.";
            return slotType == "Diffuse" ? " Auto-blend genitals is on, so VaM ignores this slot until you turn it off." : "";
        }

        private struct ContentsUrlWrite
        {
            public string StorableId;
            public string Param;
            public string Url;
        }

        private void ContentsApplyPickedTexture()
        {
            ContentsPage page = _contentsNav.Current;
            ContentsRow row = _contentsPickedTexture;
            if (page == null || row == null)
            {
                SetContentsStatus("Click a texture first.");
                return;
            }
            string param = ContentsPickedSlotParam();
            Atom target = param != null ? ContentsRequireTarget() : null;
            if (target == null) return;
            var writes = new List<ContentsUrlWrite> { new ContentsUrlWrite { StorableId = ContentsStorableFor(target, _contentsSlotTarget), Param = param, Url = row.TextureUrl } };
            if (!ContentsMergeUrlParams(target, page.PkgUid, writes, "texture " + row.TextureUrl)) return;
            SetContentsStatus("Applied " + row.Label + " to " + TextureSlots.Label(_contentsSlotTarget, _contentsSlotType) + " on " + target.uid + "."
                + ContentsGenitalBlendNote(target, _contentsSlotTarget, _contentsSlotType));
        }

        private void ContentsClearPickedSlot()
        {
            ContentsPage page = _contentsNav.Current;
            string param = page != null ? ContentsPickedSlotParam() : null;
            Atom target = param != null ? ContentsRequireTarget() : null;
            if (target == null) return;
            var writes = new List<ContentsUrlWrite> { new ContentsUrlWrite { StorableId = ContentsStorableFor(target, _contentsSlotTarget), Param = param, Url = "" } };
            if (!ContentsMergeUrlParams(target, page.PkgUid, writes, "clear slot")) return;
            SetContentsStatus("Cleared " + TextureSlots.Label(_contentsSlotTarget, _contentsSlotType) + " on " + target.uid + ".");
        }

        private bool ContentsApplySkinSlots(ContentsPage page, List<ContentPart> parts)
        {
            Atom target = ContentsRequireTarget();
            if (target == null) return false;
            var writes = new List<ContentsUrlWrite>(parts.Count);
            for (int i = 0; i < parts.Count; i++)
            {
                string url = parts[i].Detail ?? "";
                if (url.StartsWith("SELF:/", StringComparison.Ordinal)) url = page.PkgUid + url.Substring(4);
                // The source's eyelash storable is named for its own body; the target's body decides which one is written.
                string slotTarget, slotType;
                string storableId = TextureSlots.TryFromParam(parts[i].StorableId, parts[i].ItemUid, out slotTarget, out slotType)
                    ? ContentsStorableFor(target, slotTarget) : parts[i].StorableId;
                writes.Add(new ContentsUrlWrite { StorableId = storableId, Param = parts[i].ItemUid, Url = url });
            }
            string from = page.PkgUid + ":/" + page.InternalPath + (page.AtomId != null ? "#" + page.AtomId : "");
            if (!ContentsMergeUrlParams(target, page.PkgUid, writes, "textures from " + from)) return false;
            SetContentsStatus("Applied " + writes.Count + (writes.Count == 1 ? " texture to " : " textures to ") + target.uid + ".");
            return true;
        }

        private static bool ContentsSameUrl(string actual, string wanted)
        {
            actual = (actual ?? "").Replace('\\', '/');
            wanted = (wanted ?? "").Replace('\\', '/');
            int a = actual.IndexOf(":/", StringComparison.Ordinal), w = wanted.IndexOf(":/", StringComparison.Ordinal);
            return string.Equals(a >= 0 ? actual.Substring(a + 2) : actual, w >= 0 ? wanted.Substring(w + 2) : wanted, StringComparison.OrdinalIgnoreCase);
        }

        // Sets texture slots as small presets, merge-loaded so every other value on the target stays as it is, with one undo step for all of them.
        private bool ContentsMergeUrlParams(Atom target, string pkgUid, List<ContentsUrlWrite> writes, string what)
        {
            var slots = new List<JSONStorableUrl>(writes.Count);
            var before = new List<string>(writes.Count);
            var wanted = new List<string>(writes.Count);
            var byStorable = new Dictionary<string, JSONClass>(StringComparer.Ordinal);
            for (int i = 0; i < writes.Count; i++)
            {
                ContentsUrlWrite w = writes[i];
                JSONStorable storable = string.IsNullOrEmpty(w.StorableId) ? null : target.GetStorableByID(w.StorableId);
                JSONStorableUrl slot = storable != null ? storable.GetUrlJSONParam(w.Param) : null;
                if (slot == null)
                {
                    LogUtil.LogWarning("[VPB.Contents] " + target.uid + " has no slot " + w.StorableId + "." + w.Param + "; skipped.");
                    continue;
                }
                JSONClass st;
                if (!byStorable.TryGetValue(w.StorableId, out st))
                {
                    st = new JSONClass();
                    st["id"] = w.StorableId;
                    byStorable[w.StorableId] = st;
                }
                st[w.Param] = w.Url;
                slots.Add(slot);
                before.Add(slot.val);
                wanted.Add(w.Url);
            }
            if (slots.Count == 0)
            {
                LogUtil.LogWarning("[VPB.Contents] " + what + " skipped: " + target.uid + " has none of the texture slots asked for.");
                SetContentsStatus(target.uid + " has no such texture slot.");
                return false;
            }

            PushUndo(() =>
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    try { slots[i].val = before[i]; }
                    catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] texture undo failed for " + slots[i].name + ": " + ex.Message); }
                }
            }, DescribeUndoTargetAtom("Contents texture", target));

            var sw = Stopwatch.StartNew();
            ContentsLoadStorablesMerged(target, pkgUid, new List<JSONClass>(byStorable.Values));

            // A slot the preset load left unchanged is set directly, and the count is logged so the route that worked is on record.
            int direct = 0;
            for (int i = 0; i < slots.Count; i++)
            {
                if (ContentsSameUrl(slots[i].val, wanted[i])) continue;
                slots[i].val = wanted[i];
                direct++;
            }
            LogUtil.Log("[VPB.Contents] apply " + what + " slots=" + slots.Count + " storables=" + byStorable.Count + " directWrites=" + direct
                + " target=" + target.uid + " ms=" + sw.ElapsedMilliseconds);
            return true;
        }

        // Teeth, tongue and mouth belong to the skin preset manager; the eye materials only to the appearance one.
        private static string ContentsManagerFor(string storableId)
        {
            return storableId == "textures" || storableId == "skin" || storableId == "teeth" || storableId == "tongue" || storableId == "mouth"
                ? "SkinPresets" : "AppearancePresets";
        }

        private void ContentsLoadStorablesMerged(Atom target, string pkgUid, List<JSONClass> storables)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                string manager = pass == 0 ? "SkinPresets" : "AppearancePresets";
                var group = new JSONArray();
                for (int i = 0; i < storables.Count; i++)
                    if (ContentsManagerFor(storables[i]["id"].Value) == manager) group.Add(storables[i]);
                if (group.Count == 0) continue;
                var preset = new JSONClass();
                preset["storables"] = group;
                ApplySliceFromPackage(null, pkgUid, target, VpbResourceType.General, ClothingApplyMode.Merge, preset, manager);
            }
        }

        // Every parameter of a material storable, default or current, in the form a preset stores it.
        private static JSONClass ContentsMaterialValues(JSONStorable storable, bool defaults)
        {
            var jc = new JSONClass();
            CultureInfo inv = CultureInfo.InvariantCulture;
            List<string> names = storable.GetFloatParamNames() ?? new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                JSONStorableFloat p = storable.GetFloatJSONParam(names[i]);
                if (p != null) jc[names[i]] = (defaults ? p.defaultVal : p.val).ToString("R", inv);
            }
            names = storable.GetBoolParamNames() ?? new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                JSONStorableBool p = storable.GetBoolJSONParam(names[i]);
                if (p != null) jc[names[i]] = (defaults ? p.defaultVal : p.val) ? "true" : "false";
            }
            names = storable.GetStringParamNames() ?? new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                JSONStorableString p = storable.GetStringJSONParam(names[i]);
                if (p != null) jc[names[i]] = (defaults ? p.defaultVal : p.val) ?? "";
            }
            names = storable.GetStringChooserParamNames() ?? new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                JSONStorableStringChooser p = storable.GetStringChooserJSONParam(names[i]);
                if (p != null) jc[names[i]] = (defaults ? p.defaultVal : p.val) ?? "";
            }
            names = storable.GetUrlParamNames() ?? new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                JSONStorableUrl p = storable.GetUrlJSONParam(names[i]);
                if (p != null) jc[names[i]] = (defaults ? p.defaultVal : p.val) ?? "";
            }
            names = storable.GetColorParamNames() ?? new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                JSONStorableColor p = storable.GetColorJSONParam(names[i]);
                if (p == null) continue;
                HSVColor c = defaults ? p.defaultVal : p.val;
                var hsv = new JSONClass();
                hsv["h"] = c.H.ToString("R", inv);
                hsv["s"] = c.S.ToString("R", inv);
                hsv["v"] = c.V.ToString("R", inv);
                jc[names[i]] = hsv;
            }
            return jc;
        }

        // A material's defaults come from the Person's base character, so settings the source left at default follow the target's character when the two differ.
        private string ContentsCharacterNote(Atom target)
        {
            string source = "";
            JSONArray storables = _contentsSourceView != null ? _contentsSourceView["storables"] as JSONArray : null;
            for (int i = 0; storables != null && i < storables.Count; i++)
                if (storables[i]["id"].Value == "geometry") source = storables[i]["character"].Value;
            DAZCharacterSelector selector = VpbSkinRegionMap.FindSelector(target);
            string mine = selector != null && selector.selectedCharacter != null ? selector.selectedCharacter.displayName ?? "" : "";
            if (source.Length == 0 || mine.Length == 0 || string.Equals(source, mine, StringComparison.OrdinalIgnoreCase)) return "";
            return " Base characters differ (" + source + " and " + mine + "), so settings the source left at default use " + mine + "'s defaults.";
        }

        private bool ContentsApplyMaterials(ContentsPage page, List<ContentPart> parts)
        {
            Atom target = ContentsRequireTarget();
            JSONArray source = _contentsSourceView != null ? _contentsSourceView["storables"] as JSONArray : null;
            if (target == null || source == null) return false;
            var wanted = new List<JSONClass>();
            var before = new List<JSONClass>();
            var live = new List<JSONStorable>();
            for (int i = 0; i < parts.Count; i++)
            {
                string sourceId = parts[i].StorableId;
                // The source's eyelash storable is named for its own body; the target's body decides which one is written.
                string targetId = sourceId == "FemaleEyelashes" || sourceId == "MaleEyelashes" ? ContentsStorableFor(target, "lashes") : sourceId;
                JSONStorable storable = target.GetStorableByID(targetId);
                JSONClass from = null;
                for (int s = 0; s < source.Count && from == null; s++)
                    if (source[s]["id"].Value == sourceId) from = source[s] as JSONClass;
                if (storable == null || from == null)
                {
                    LogUtil.LogWarning("[VPB.Contents] material " + sourceId + " skipped: "
                        + (storable == null ? target.uid + " has no " + targetId : "it is not in the source") + ".");
                    continue;
                }
                wanted.Add(VpbMaterialCopy.Overlay(targetId, ContentsMaterialValues(storable, true), from));
                before.Add(VpbMaterialCopy.Overlay(targetId, ContentsMaterialValues(storable, false), null));
                live.Add(storable);
            }
            if (wanted.Count == 0)
            {
                SetContentsStatus(target.uid + " has none of these materials.");
                return false;
            }

            string pkgUid = page.PkgUid;
            PushUndo(() =>
            {
                try { ContentsLoadStorablesMerged(target, pkgUid, before); }
                catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] material undo failed: " + ex.Message); }
            }, DescribeUndoTargetAtom("Contents material", target));

            var sw = Stopwatch.StartNew();
            ContentsLoadStorablesMerged(target, pkgUid, wanted);

            int differing = 0;
            var names = new List<string>();
            for (int i = 0; i < wanted.Count; i++)
                differing += VpbMaterialCopy.CountDifferences(wanted[i], ContentsMaterialValues(live[i], false), names);
            LogUtil.Log("[VPB.Contents] apply materials=" + wanted.Count + " differing=" + differing
                + (names.Count > 0 ? " first=" + string.Join(",", names.ToArray()) : "")
                + " source=" + pkgUid + ":/" + page.InternalPath + (page.AtomId != null ? "#" + page.AtomId : "")
                + " target=" + target.uid + " ms=" + sw.ElapsedMilliseconds);
            bool hidden = false;
            for (int i = 0; i < wanted.Count; i++) hidden |= wanted[i]["hideMaterial"].Value == "true";
            SetContentsStatus("Applied " + wanted.Count + (wanted.Count == 1 ? " material to " : " materials to ") + target.uid + "."
                + (differing > 0 ? " " + differing + " settings did not take, see the log." : "")
                + (hidden ? " It is hidden in the source, so it is hidden here too." : "") + ContentsCharacterNote(target));
            return true;
        }

        private static DAZMorph ContentsFindMorph(Atom target, JSONClass entry)
        {
            DAZCharacterSelector selector = VpbSkinRegionMap.FindSelector(target);
            GenerateDAZMorphsControlUI ui = selector != null ? selector.morphsControlUI : null;
            if (ui == null) return null;
            string uid = entry["uid"].Value, name = entry["name"].Value;
            // Same order as VaM's own restore: the normalised uid first, then the display name.
            DAZMorph morph = uid.Length > 0 ? ui.GetMorphByUid(MVR.FileManagement.FileManager.NormalizeID(uid)) : null;
            return morph ?? (name.Length > 0 ? ui.GetMorphByDisplayName(name) : null);
        }

        private void ContentsLoadMorphsMerged(Atom target, string pkgUid, JSONArray morphs)
        {
            var geometry = new JSONClass();
            geometry["id"] = "geometry";
            geometry["morphs"] = morphs;
            var storables = new JSONArray();
            storables.Add(geometry);
            var preset = new JSONClass();
            preset["storables"] = storables;
            ApplySliceFromPackage(null, pkgUid, target, VpbResourceType.Morphs, ClothingApplyMode.Merge, preset);
        }

        private bool ContentsApplyMorphs(ContentsPage page, List<ContentPart> parts)
        {
            Atom target = ContentsRequireTarget();
            JSONArray storables = _contentsSourceView != null ? _contentsSourceView["storables"] as JSONArray : null;
            if (target == null || storables == null) return false;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < parts.Count; i++) keys.Add(parts[i].ItemUid);
            var picked = new JSONArray();
            for (int i = 0; i < storables.Count; i++)
            {
                JSONClass st = storables[i] as JSONClass;
                JSONArray morphs = st != null && st["id"].Value == "geometry" ? st["morphs"] as JSONArray : null;
                for (int m = 0; morphs != null && m < morphs.Count; m++)
                {
                    JSONClass entry = morphs[m] as JSONClass;
                    if (entry != null && keys.Contains(VpbContentParts.MorphKey(entry))) picked.Add(entry);
                }
            }
            if (picked.Count == 0)
            {
                SetContentsStatus("These morphs are not in the source.");
                return false;
            }

            // Values are read by uid before and after, and no morph object is kept: the load can rebuild the morph bank.
            var before = new Dictionary<string, float>(StringComparer.Ordinal);
            for (int i = 0; i < picked.Count; i++)
            {
                DAZMorph m = ContentsFindMorph(target, picked[i] as JSONClass);
                if (m != null) before[VpbContentParts.MorphKey(picked[i] as JSONClass)] = m.morphValue;
            }

            string pkgUid = page.PkgUid;
            PushUndo(() =>
            {
                try { ContentsUndoMorphs(target, pkgUid, picked, before); }
                catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] morph undo failed: " + ex.Message); }
            }, DescribeUndoTargetAtom("Contents morphs", target));

            var sw = Stopwatch.StartNew();
            ContentsLoadMorphsMerged(target, pkgUid, picked);

            int set = 0;
            var missing = new List<string>();
            var differing = new List<string>();
            for (int i = 0; i < picked.Count; i++)
            {
                JSONClass entry = picked[i] as JSONClass;
                string label = entry["name"].Value.Length > 0 ? entry["name"].Value : entry["uid"].Value;
                DAZMorph m = ContentsFindMorph(target, entry);
                float want;
                if (m == null) missing.Add(label);
                else if (float.TryParse(entry["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out want) && Mathf.Abs(m.morphValue - want) > 0.0005f)
                    differing.Add(label);
                else set++;
            }
            string from = pkgUid + ":/" + page.InternalPath + (page.AtomId != null ? "#" + page.AtomId : "");
            LogUtil.Log("[VPB.Contents] apply morphs=" + picked.Count + " set=" + set + " differing=" + differing.Count + " missing=" + missing.Count
                + " source=" + from + " target=" + target.uid + " ms=" + sw.ElapsedMilliseconds);
            if (missing.Count > 0)
                LogUtil.LogWarning("[VPB.Contents] morphs not found on " + target.uid + " after the load: " + string.Join(", ", missing.ToArray()));
            if (differing.Count > 0)
                LogUtil.LogWarning("[VPB.Contents] morphs that did not take the source value on " + target.uid + ": " + string.Join(", ", differing.ToArray()));
            SetContentsStatus(missing.Count == 0 && differing.Count == 0
                ? "Applied " + set + (set == 1 ? " morph to " : " morphs to ") + target.uid + "."
                : "Applied " + set + " of " + picked.Count + " morphs."
                    + (missing.Count > 0 ? " Not found: " + string.Join(", ", missing.ToArray()) + "." : "")
                    + (differing.Count > 0 ? " Did not take: " + string.Join(", ", differing.ToArray()) + "." : ""));
            return set > 0;
        }

        private void ContentsUndoMorphs(Atom target, string pkgUid, JSONArray picked, Dictionary<string, float> before)
        {
            var restore = new JSONArray();
            for (int i = 0; i < picked.Count; i++)
            {
                JSONClass entry = picked[i] as JSONClass;
                DAZMorph m = ContentsFindMorph(target, entry);
                if (m == null) continue;
                // A morph the Person did not have before the apply goes back to its own default.
                float value;
                if (!before.TryGetValue(VpbContentParts.MorphKey(entry), out value)) value = m.startValue;
                var copy = new JSONClass();
                foreach (KeyValuePair<string, JSONNode> kv in entry) copy[kv.Key] = kv.Value.Value;
                copy["value"] = value.ToString("R", CultureInfo.InvariantCulture);
                restore.Add(copy);
            }
            if (restore.Count > 0) ContentsLoadMorphsMerged(target, pkgUid, restore);
        }
    }
}
