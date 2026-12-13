using System;
using System.Collections;
using System.Collections.Generic;
using MVR.FileManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VPB
{
    public partial class GalleryPanel
    {
        private GameObject _pluginsFloatDestHost;
        private RectTransform _pluginsFloatDestContentRT;
        private GameObject _pluginsFloatSessionDestBtn;
        private Image _pluginsFloatSessionDestBg;
        private readonly List<GameObject> _pluginsFloatAtomDestPool = new List<GameObject>(8);
        private readonly List<string> _pluginsFloatAtomDestUids = new List<string>(8);
        private UIDraggableItem _pluginsFloatDropBridge;
        private PluginsFloatDestKind _pluginsFloatDropHoverKind = PluginsFloatDestKind.None;
        private string _pluginsFloatDropHoverAtomUid;

        private enum PluginsFloatDestKind
        {
            None = 0,
            Session = 1,
            Atom = 2
        }

        private void BuildPluginsFloatDestBar(GameObject titleBar, float s, int font, float chromeSz)
        {
            if (titleBar == null) return;
            _pluginsFloatDestHost = UI.CreateChildRT(titleBar, "DestHost", AnchorPresets.middleCenter,
                new Vector2(120f * s, chromeSz), Vector2.zero);
            UI.AddLE(_pluginsFloatDestHost, flexibleWidth: 1.4f, minWidth: 100f * s,
                minHeight: chromeSz, preferredHeight: chromeSz, flexibleHeight: 0f);

            ScrollRect sr = _pluginsFloatDestHost.AddComponent<ScrollRect>();
            sr.horizontal = true;
            sr.vertical = false;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = VpbScrollTuning.Sensitivity(20f, 1f);
            sr.horizontalScrollbar = null;
            sr.verticalScrollbar = null;

            GameObject vp = UI.CreateChildRT(_pluginsFloatDestHost, "Viewport", AnchorPresets.stretchAll);
            RectTransform vpRt = vp.GetComponent<RectTransform>();
            float rimPad = GalleryUiDesignTokens.ControlRimGutterRef * s;
            if (vpRt != null)
            {
                vpRt.offsetMin = new Vector2(-rimPad, -rimPad);
                vpRt.offsetMax = new Vector2(rimPad, rimPad);
            }
            if (vp.GetComponent<RectMask2D>() == null)
                vp.AddComponent<RectMask2D>();
            sr.viewport = vpRt;

            GameObject content = new GameObject("Content");
            content.transform.SetParent(vp.transform, false);
            _pluginsFloatDestContentRT = content.AddComponent<RectTransform>();
            _pluginsFloatDestContentRT.anchorMin = new Vector2(0f, 0.5f);
            _pluginsFloatDestContentRT.anchorMax = new Vector2(0f, 0.5f);
            _pluginsFloatDestContentRT.pivot = new Vector2(0f, 0.5f);
            _pluginsFloatDestContentRT.anchoredPosition = new Vector2(rimPad, 0f);
            _pluginsFloatDestContentRT.sizeDelta = new Vector2(0f, chromeSz);
            HorizontalLayoutGroup hlg = content.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f * s;
            int rimPx = Mathf.Max(1, Mathf.RoundToInt(rimPad));
            hlg.padding = new RectOffset(rimPx, rimPx, 0, 0);
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;
            ContentSizeFitter csf = content.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            sr.content = _pluginsFloatDestContentRT;

            _pluginsFloatSessionDestBtn = CreatePluginsFloatDestChip(
                content.transform, s, font, chromeSz,
                VPBTranslation.T("gallery.plugins.dest_session", "Session"),
                "Session",
                GalleryUiColorTokens.ActiveOn,
                OpenPluginsFloatSessionUi);
            if (_pluginsFloatSessionDestBtn != null)
            {
                _pluginsFloatSessionDestBg = _pluginsFloatSessionDestBtn.GetComponent<Image>();
                AddTooltip(_pluginsFloatSessionDestBtn, "gallery.tooltip.plugins_dest_session",
                    "Click: open VaM Session Plugins. Drop: load as session plugin (also void).");
            }
        }

        private GameObject CreatePluginsFloatDestChip(
            Transform parent, float s, int font, float height,
            string label, string name, Color bgColor, UnityEngine.Events.UnityAction onClick)
        {
            if (parent == null) return null;
            float minW = 64f * s;
            GameObject go = UI.CreateChromeLayoutButton(
                parent, minW, height, label, font, bgColor, onClick);
            if (go == null) return null;
            go.name = name;
            LayoutElement le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.minWidth = minW;
            le.preferredWidth = minW;
            le.flexibleWidth = 0f;
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleHeight = 0f;
            Image bg = go.GetComponent<Image>();
            if (bg != null) bg.color = bgColor;
            Text t = go.GetComponentInChildren<Text>(true);
            if (t != null)
            {
                GalleryUiMetrics.ApplyFont(t, GalleryUiDesignTokens.FontCaptionRef, s, GalleryUiDesignTokens.FontMinRef);
                t.horizontalOverflow = HorizontalWrapMode.Overflow;
                t.verticalOverflow = VerticalWrapMode.Truncate;
                t.alignment = TextAnchor.MiddleCenter;
                float prefer = Mathf.Clamp(EstimatePluginsFloatChipWidth(label, s), minW, 120f * s);
                le.preferredWidth = prefer;
                le.minWidth = Mathf.Min(minW, prefer);
            }
            GameObject badgeGO = new GameObject("GenderBadge");
            badgeGO.transform.SetParent(go.transform, false);
            RectTransform badgeRT = badgeGO.AddComponent<RectTransform>();
            badgeRT.anchorMin = new Vector2(0f, 0.5f);
            badgeRT.anchorMax = new Vector2(0f, 0.5f);
            badgeRT.pivot = new Vector2(0f, 0.5f);
            Image badge = badgeGO.AddComponent<Image>();
            badge.raycastTarget = false;
            badge.preserveAspect = true;
            badgeGO.SetActive(false);

            var meta = go.AddComponent<PluginsFloatDestChipMeta>();
            meta.background = bg;
            meta.label = t;
            meta.labelRT = t != null ? t.GetComponent<RectTransform>() : null;
            meta.genderBadge = badge;
            meta.genderBadgeRT = badgeRT;
            return go;
        }

        private static float ApplyPluginsFloatChipGender(
            PluginsFloatDestChipMeta meta, VPB.src.util.LooseVapGenderProbe.Gender gender, float s)
        {
            if (meta == null || meta.genderBadge == null) return 0f;

            Sprite spr = UI.LoadGenderIconSprite(gender);
            float pad = GalleryUiDesignTokens.FloatChromeIconPadRef * s;
            float size = Mathf.Max(0f, GalleryUiDesignTokens.PersonGenderBadgeRef * s - pad * 2f);

            if (spr == null)
            {
                if (meta.genderBadge.gameObject.activeSelf) meta.genderBadge.gameObject.SetActive(false);
                if (meta.labelRT != null) meta.labelRT.offsetMin = new Vector2(0f, meta.labelRT.offsetMin.y);
                return 0f;
            }

            UI.SetIconSprite(meta.genderBadge, spr);
            if (!meta.genderBadge.gameObject.activeSelf) meta.genderBadge.gameObject.SetActive(true);
            if (meta.genderBadgeRT != null)
            {
                meta.genderBadgeRT.sizeDelta = new Vector2(size, size);
                meta.genderBadgeRT.anchoredPosition = new Vector2(pad, 0f);
            }
            if (meta.labelRT != null)
                meta.labelRT.offsetMin = new Vector2(pad + size + pad, meta.labelRT.offsetMin.y);
            return size + pad * 2f;
        }

        private static float EstimatePluginsFloatChipWidth(string label, float s)
        {
            int n = string.IsNullOrEmpty(label) ? 0 : label.Length;
            return (18f + n * 7.2f) * s;
        }

        private void DestroyPluginsFloatDestBar()
        {
            _pluginsFloatDestHost = null;
            _pluginsFloatDestContentRT = null;
            _pluginsFloatSessionDestBtn = null;
            _pluginsFloatSessionDestBg = null;
            _pluginsFloatAtomDestPool.Clear();
            _pluginsFloatAtomDestUids.Clear();
            _pluginsFloatDropBridge = null;
            _pluginsFloatDropHoverKind = PluginsFloatDestKind.None;
            _pluginsFloatDropHoverAtomUid = null;
        }

        private void RefreshPluginsFloatDestButtons()
        {
            if (_pluginsFloatDestContentRT == null) return;
            float s = _pluginsFloatChromeScale > 0f ? _pluginsFloatChromeScale : ChromeScale;
            if (s <= 0.01f) s = 1f;
            float chromeSz = GalleryUiDesignTokens.ButtonSizeRef * s;
            GalleryModalTypography type = new GalleryModalTypography(s);
            int font = type.Caption > 0 ? type.Caption : type.Body;

            var atoms = new List<Atom>(8);
            try
            {
                if (SuperController.singleton != null)
                {
                    foreach (Atom a in SuperController.singleton.GetAtoms())
                    {
                        if (a == null) continue;
                        if (!UIDraggableItem.CanHostPlugin(a)) continue;
                        atoms.Add(a);
                    }
                }
            }
            catch { }

            // Stable order by uid for muscle memory.
            atoms.Sort((x, y) =>
            {
                string xu = "";
                string yu = "";
                try { xu = x.uid ?? ""; } catch { }
                try { yu = y.uid ?? ""; } catch { }
                return string.Compare(xu, yu, StringComparison.OrdinalIgnoreCase);
            });

            EnsurePluginsFloatAtomDestPool(atoms.Count, s, font, chromeSz);

            _pluginsFloatAtomDestUids.Clear();
            for (int i = 0; i < _pluginsFloatAtomDestPool.Count; i++)
            {
                GameObject go = _pluginsFloatAtomDestPool[i];
                if (go == null) continue;
                if (i >= atoms.Count)
                {
                    go.SetActive(false);
                    continue;
                }

                Atom atom = atoms[i];
                string uid = null;
                string display = null;
                try { uid = atom.uid; } catch { uid = null; }
                try { display = atom.name; } catch { display = null; }
                if (string.IsNullOrEmpty(display)) display = uid ?? "Atom";
                _pluginsFloatAtomDestUids.Add(uid ?? "");

                go.SetActive(true);
                PluginsFloatDestChipMeta meta = go.GetComponent<PluginsFloatDestChipMeta>();
                if (meta != null)
                {
                    meta.atomUid = uid;
                    if (meta.label != null) meta.label.text = display;
                    float badgeW = ApplyPluginsFloatChipGender(
                        meta, SceneUtils.IsPersonLikeAtom(atom) ? VPB.src.util.AtomGenderUtils.ClassifyForBadge(atom) : VPB.src.util.LooseVapGenderProbe.Gender.Unknown, s);
                    LayoutElement le = go.GetComponent<LayoutElement>();
                    if (le != null)
                    {
                        float prefer = Mathf.Clamp(EstimatePluginsFloatChipWidth(display, s), 64f * s, 120f * s) + badgeW;
                        le.preferredWidth = prefer;
                        le.minWidth = 56f * s + badgeW;
                        le.minHeight = le.preferredHeight = chromeSz;
                        le.flexibleHeight = 0f;
                    }
                }

                Button btn = go.GetComponent<Button>();
                if (btn != null)
                {
                    string captureUid = uid;
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(() => OpenPluginsFloatAtomUi(captureUid));
                }
                AddTooltipPlain(go,
                    VPBTranslation.T("gallery.tooltip.plugins_dest_atom", "Click: open Plugins. Drop: load onto this atom.")
                    + "\n" + display);
            }

            ApplyPluginsFloatDestHoverVisuals();
        }

        private void EnsurePluginsFloatAtomDestPool(int needed, float s, int font, float height)
        {
            if (_pluginsFloatDestContentRT == null) return;
            while (_pluginsFloatAtomDestPool.Count < needed)
            {
                GameObject go = CreatePluginsFloatDestChip(
                    _pluginsFloatDestContentRT, s, font, height, "Atom", "AtomDest",
                    GalleryUiColorTokens.SurfaceMid, null);
                if (go == null) break;
                _pluginsFloatAtomDestPool.Add(go);
            }
        }

        /// <summary>VaM Plugins UI / selection links need Edit mode; Play blocks the path.</summary>
        private void EnsurePluginsFloatEditMode()
        {
            try
            {
                SuperController sc = SuperController.singleton;
                if (sc == null) return;
                if (sc.gameMode != SuperController.GameMode.Edit)
                    sc.gameMode = SuperController.GameMode.Edit;
            }
            catch { }
        }

        private void ShowPluginsFloatVamMainHud()
        {
            SuperController sc = SuperController.singleton;
            if (sc == null) return;
            try { sc.ShowMainHUDAuto(); }
            catch
            {
                try
                {
                    bool forceMonitor = false;
                    try { forceMonitor = sc.IsMonitorOnly || sc.IsMonitorRigActive; } catch { }
                    sc.ShowMainHUD(true, forceMonitor);
                }
                catch { }
            }
        }

        private void OpenPluginsFloatSessionUi()
        {
            try
            {
                if (SuperController.singleton == null) return;
                EnsurePluginsFloatEditMode();
                ShowPluginsFloatVamMainHud();
                SuperController.singleton.activeUI = SuperController.ActiveUI.MainMenu;
                if (SuperController.singleton.mainMenuTabSelector != null)
                    SuperController.singleton.mainMenuTabSelector.SetActiveTab("TabSessionPlugins");
                else
                {
                    try { SuperController.singleton.SetMainMenuTab("TabSessionPlugins"); }
                    catch { }
                }
                ShowTemporaryStatus(
                    VPBTranslation.T("gallery.plugins.opened_session_ui", "Opened Session Plugins"),
                    1.4f);
            }
            catch (Exception ex)
            {
                try { LogUtil.LogWarning("[VPB.PluginsFloat] open session UI failed: " + ex.Message); } catch { }
            }
        }

        private void OpenPluginsFloatAtomUi(string atomUid)
        {
            if (string.IsNullOrEmpty(atomUid)) return;
            try
            {
                if (SuperController.singleton == null) return;
                Atom atom = SuperController.singleton.GetAtomByUid(atomUid);
                if (!UIDraggableItem.CanHostPlugin(atom))
                {
                    ShowTemporaryStatus(
                        VPBTranslation.T("gallery.plugins.atom_missing", "Plugin target unavailable."),
                        1.8f);
                    RefreshPluginsFloatDestButtons();
                    return;
                }
                EnsurePluginsFloatEditMode();
                if (atom.mainController != null)
                    SuperController.singleton.SelectController(atom.mainController, false, false, true);
                ShowPluginsFloatVamMainHud();
                StartCoroutine(PluginsFloatWaitOpenAtomPluginsTab(atom));
            }
            catch (Exception ex)
            {
                try { LogUtil.LogWarning("[VPB.PluginsFloat] open person UI failed: " + ex.Message); } catch { }
            }
        }

        private IEnumerator PluginsFloatWaitOpenAtomPluginsTab(Atom atom)
        {
            float deadline = Time.unscaledTime + 1f;
            while (Time.unscaledTime < deadline && atom != null)
            {
                yield return null;
                UITabSelector selector = null;
                try { selector = atom.gameObject.GetComponentInChildren<UITabSelector>(true); }
                catch { selector = null; }
                if (selector == null) continue;
                try { selector.SetActiveTab("Plugins"); } catch { }
                try
                {
                    ShowTemporaryStatus(
                        string.Format(
                            VPBTranslation.T("gallery.plugins.opened_person_ui", "Opened Plugins · {0}"),
                            atom.name ?? atom.uid),
                        1.4f);
                }
                catch { }
                yield break;
            }
        }

        private PluginsFloatDestKind ProbePluginsFloatDest(
            PointerEventData eventData, out string atomUid, out string atomLabel)
        {
            atomUid = null;
            atomLabel = null;
            if (!IsPluginsFloatOpen() || eventData == null)
                return PluginsFloatDestKind.None;

            Camera cam = eventData.pressEventCamera;
            if (cam == null) cam = eventData.enterEventCamera;
            Vector2 screen = eventData.position;
            if (_pluginsFloatDestContentRT == null || !RectTransformUtility.RectangleContainsScreenPoint(
                _pluginsFloatDestContentRT.parent as RectTransform, screen, cam)) return PluginsFloatDestKind.None;

            for (int i = 0; i < _pluginsFloatAtomDestPool.Count; i++)
            {
                GameObject go = _pluginsFloatAtomDestPool[i];
                if (go == null || !go.activeInHierarchy) continue;
                RectTransform rt = go.transform as RectTransform;
                if (rt == null) continue;
                if (!RectTransformUtility.RectangleContainsScreenPoint(rt, screen, cam))
                    continue;
                PluginsFloatDestChipMeta meta = go.GetComponent<PluginsFloatDestChipMeta>();
                if (meta == null || string.IsNullOrEmpty(meta.atomUid)) continue;
                atomUid = meta.atomUid;
                atomLabel = meta.label != null ? meta.label.text : meta.atomUid;
                return PluginsFloatDestKind.Atom;
            }

            if (_pluginsFloatSessionDestBtn != null)
            {
                RectTransform rt = _pluginsFloatSessionDestBtn.transform as RectTransform;
                if (rt != null && RectTransformUtility.RectangleContainsScreenPoint(rt, screen, cam))
                    return PluginsFloatDestKind.Session;
            }

            return PluginsFloatDestKind.None;
        }

        internal string DescribePluginsFloatSessionDrop(PointerEventData eventData, string pluginName)
        {
            bool replaceUnused;
            return DescribePluginsFloatSessionDrop(eventData, pluginName, out replaceUnused);
        }

        internal string DescribePluginsFloatSessionDrop(
            PointerEventData eventData, string pluginName, out bool isAtomChip)
        {
            isAtomChip = false;
            string atomUid;
            string atomLabel;
            PluginsFloatDestKind kind = ProbePluginsFloatDest(eventData, out atomUid, out atomLabel);
            if (kind == PluginsFloatDestKind.Session)
                return "Add " + pluginName + " · session";
            if (kind == PluginsFloatDestKind.Atom)
            {
                isAtomChip = true;
                string who = !string.IsNullOrEmpty(atomLabel) ? atomLabel : atomUid;
                return "Adding " + pluginName + " to " + who;
            }
            return null;
        }

        internal void SetPluginsFloatSessionDropHover(PointerEventData eventData)
        {
            string atomUid;
            string atomLabel;
            PluginsFloatDestKind kind = ProbePluginsFloatDest(eventData, out atomUid, out atomLabel);
            if (kind == _pluginsFloatDropHoverKind
                && string.Equals(_pluginsFloatDropHoverAtomUid, atomUid, StringComparison.OrdinalIgnoreCase))
                return;
            _pluginsFloatDropHoverKind = kind;
            _pluginsFloatDropHoverAtomUid = atomUid;
            ApplyPluginsFloatDestHoverVisuals();
        }

        internal void ClearPluginsFloatSessionDropHover()
        {
            if (_pluginsFloatDropHoverKind == PluginsFloatDestKind.None
                && string.IsNullOrEmpty(_pluginsFloatDropHoverAtomUid))
                return;
            _pluginsFloatDropHoverKind = PluginsFloatDestKind.None;
            _pluginsFloatDropHoverAtomUid = null;
            ApplyPluginsFloatDestHoverVisuals();
        }

        private void ApplyPluginsFloatDestHoverVisuals()
        {
            if (_pluginsFloatSessionDestBg != null)
            {
                bool hot = _pluginsFloatDropHoverKind == PluginsFloatDestKind.Session;
                _pluginsFloatSessionDestBg.color = hot
                    ? Color.Lerp(GalleryUiColorTokens.ActiveOn, Color.white, 0.28f)
                    : GalleryUiColorTokens.ActiveOn;
            }

            for (int i = 0; i < _pluginsFloatAtomDestPool.Count; i++)
            {
                GameObject go = _pluginsFloatAtomDestPool[i];
                if (go == null || !go.activeSelf) continue;
                PluginsFloatDestChipMeta meta = go.GetComponent<PluginsFloatDestChipMeta>();
                if (meta == null || meta.background == null) continue;
                bool hot = _pluginsFloatDropHoverKind == PluginsFloatDestKind.Atom
                    && !string.IsNullOrEmpty(_pluginsFloatDropHoverAtomUid)
                    && string.Equals(meta.atomUid, _pluginsFloatDropHoverAtomUid, StringComparison.OrdinalIgnoreCase);
                meta.background.color = hot
                    ? Color.Lerp(GalleryUiColorTokens.AccentSelected, Color.white, 0.2f)
                    : GalleryUiColorTokens.SurfaceMid;
            }
        }

        internal bool TryConsumePluginsFloatSessionDrop(PointerEventData eventData, FileEntry entry)
        {
            if (entry == null || eventData == null) return false;
            string atomUid;
            string atomLabel;
            PluginsFloatDestKind kind = ProbePluginsFloatDest(eventData, out atomUid, out atomLabel);
            ClearPluginsFloatSessionDropHover();
            if (kind == PluginsFloatDestKind.None) return false;

            UIDraggableItem bridge = GetOrCreatePluginsFloatDropBridge();
            if (bridge == null) return false;
            bridge.FileEntry = entry;
            bridge.Panel = this;

            if (kind == PluginsFloatDestKind.Session)
            {
                bridge.LoadPluginsAsSession();
                return true;
            }

            if (kind == PluginsFloatDestKind.Atom && !string.IsNullOrEmpty(atomUid))
            {
                Atom atom = null;
                try { atom = SuperController.singleton.GetAtomByUid(atomUid); } catch { atom = null; }
                if (!UIDraggableItem.CanHostPlugin(atom))
                {
                    ShowTemporaryStatus(
                        VPBTranslation.T("gallery.plugins.atom_missing", "Plugin target unavailable."),
                        1.8f);
                    RefreshPluginsFloatDestButtons();
                    return true;
                }
                bridge.LoadPlugins(atom);
                return true;
            }

            return false;
        }

        internal void NotifyPluginsFloatSceneTargetsChanged()
        {
            if (!IsPluginsFloatOpen()) return;
            try { RefreshPluginsFloatDestButtons(); } catch { }
        }

        /// <summary>After session-plugin load; dest strip may need a pass.</summary>
        internal void NotifyPluginsFloatSessionPluginsChanged()
        {
            NotifyPluginsFloatSceneTargetsChanged();
        }

        private UIDraggableItem GetOrCreatePluginsFloatDropBridge()
        {
            if (_pluginsFloatDropBridge != null) return _pluginsFloatDropBridge;
            if (_pluginsFloatRoot == null) return null;
            GameObject host = new GameObject("PluginsFloatDropBridge");
            host.transform.SetParent(_pluginsFloatRoot.transform, false);
            host.SetActive(false);
            _pluginsFloatDropBridge = host.AddComponent<UIDraggableItem>();
            _pluginsFloatDropBridge.Panel = this;
            return _pluginsFloatDropBridge;
        }
    }

    internal sealed class PluginsFloatDestChipMeta : MonoBehaviour
    {
        public string atomUid;
        public Image background;
        public Text label;
        public RectTransform labelRT;
        public Image genderBadge;
        public RectTransform genderBadgeRT;
    }
}
