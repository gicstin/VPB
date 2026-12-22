using System;
using System.Collections.Generic;
using SimpleJSON;
using UnityEngine;
using UnityEngine.UI;
using VPB.src.util;

namespace VPB
{
    // A floating window over the VAR behind a card: it keeps its own page history and never calls RefreshFiles, which would clear the gallery's filter stack.
    public partial class GalleryPanel
    {
        private sealed class ContentsRow
        {
            public bool IsHeader;
            public bool OpensTextures;
            public string Section;
            public string Label;
            public string Detail;
            public string Key;
            public string OpenLabel;
            public ContentEntry Entry;
            public SceneExtractCardRow Atom;
            public ContentPart Part;
            public bool CanOpen;
            public bool CanApply;
            public bool CanSelect;
            public bool IsTexture;
            public SlotChoice Slot;
            public string TextureUrl;
            public LooseVapGenderProbe.Gender GenderIcon;
            public string ThumbKey;
            public string ThumbVarPath;
            public string ThumbInternalPath;
            public int ThumbCodePage;
        }

        private const float ContentsTextureRowHeightRef = 128f;
        private const float ContentsMinWidthRef = 420f;
        private const float ContentsMinHeightRef = 300f;
        private const float ContentsMaxWidthRef = 1500f;
        private const float ContentsMaxHeightRef = 1300f;
        private static readonly Color ContentsSelectedBg = new Color(0.16f, 0.32f, 0.5f, 1f);
        private static readonly Color ContentsSlotOn = new Color(0.2f, 0.45f, 0.75f, 1f);

        private GameObject _contentsFloatRoot;
        private RectTransform _contentsFloatPanelRT;
        private RectTransform _contentsFloatScrollHostRT;
        private ScrollRect _contentsFloatScroll;
        private RectTransform _contentsFloatContentRT;
        private Text _contentsFloatTitle;
        private Text _contentsFloatCrumb;
        private Text _contentsFloatStatus;
        private InputField _contentsFloatFilter;
        private GameObject _contentsFloatApplySelected;
        private GameObject _contentsMergeToggle;
        private GameObject _contentsSlotBar;
        private Text _contentsSlotBarTitle;
        private readonly Dictionary<string, Image> _contentsSlotTargetButtons = new Dictionary<string, Image>(StringComparer.Ordinal);
        private readonly Dictionary<string, Image> _contentsSlotTypeButtons = new Dictionary<string, Image>(StringComparer.Ordinal);
        private float _contentsFloatScale = 1f;
        private float _contentsFloatFooterH;
        private float _contentsSlotBarH;
        private bool _contentsFloatSuppressEvents;
        private int _contentsFloatLastFirstIdx = -1;

        private readonly ContentsNav _contentsNav = new ContentsNav();
        private readonly List<ContentsRow> _contentsAllRows = new List<ContentsRow>(256);
        private readonly List<ContentsRow> _contentsView = new List<ContentsRow>(256);
        private readonly List<GameObject> _contentsPool = new List<GameObject>(32);

        internal bool IsContentsFloatOpen()
        {
            return _contentsFloatRoot != null && _contentsFloatRoot.activeSelf;
        }

        private float ContentsRowHeight()
        {
            ContentsPage page = _contentsNav.Current;
            float rowRef = page != null && page.Kind == ContentsPageKind.Textures
                ? ContentsTextureRowHeightRef
                : GalleryUiDesignTokens.PluginsFloatRowHeightRef;
            return rowRef * _contentsFloatScale;
        }

        private float ContentsRowStride()
        {
            return ContentsRowHeight() + 2f * _contentsFloatScale;
        }

        private void ShowContentsFloat()
        {
            if (_contentsFloatRoot == null) BuildContentsFloat();
            if (_contentsFloatRoot == null) return;
            _contentsFloatRoot.SetActive(true);
            _contentsFloatRoot.transform.SetAsLastSibling();
        }

        private void HideContentsFloat()
        {
            if (_contentsFloatRoot == null) return;
            SaveContentsScrollToPage();
            PersistContentsFloatGeometry();
            ContentThumbs.CancelPending();
            _contentsFloatRoot.SetActive(false);
        }

        private void TickContentsFloat()
        {
            if (_contentsFloatRoot == null || !_contentsFloatRoot.activeSelf) return;
            if (ContentThumbs.Pump(3) > 0) RefreshContentsRowThumbs();
        }

        private void PersistContentsFloatGeometry()
        {
            if (_contentsFloatPanelRT == null || VPBConfig.Instance == null) return;
            try
            {
                float s = _contentsFloatScale > 0f ? _contentsFloatScale : 1f;
                FloatGeometrySlot slot = VPBConfig.Instance.GalleryContentsFloatGeometry.Current;
                slot.StorePos(FloatPanelCoords.TopLeftToCenter(_contentsFloatPanelRT.anchoredPosition, _contentsFloatPanelRT.sizeDelta));
                slot.StoreSize(new Vector2(
                    Mathf.Clamp(_contentsFloatPanelRT.sizeDelta.x / s, ContentsMinWidthRef, ContentsMaxWidthRef),
                    Mathf.Clamp(_contentsFloatPanelRT.sizeDelta.y / s, ContentsMinHeightRef, ContentsMaxHeightRef)));
                ScheduleQuickFiltersConfigSave();
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] could not save window position: " + ex.Message); }
        }

        private void DestroyContentsFloatChrome()
        {
            if (_contentsFloatRoot != null) UnityEngine.Object.Destroy(_contentsFloatRoot);
            _contentsFloatRoot = null;
            _contentsFloatPanelRT = null;
            _contentsFloatScrollHostRT = null;
            _contentsFloatScroll = null;
            _contentsFloatContentRT = null;
            _contentsFloatTitle = null;
            _contentsFloatCrumb = null;
            _contentsFloatStatus = null;
            _contentsFloatFilter = null;
            _contentsFloatApplySelected = null;
            _contentsMergeToggle = null;
            _contentsSlotBar = null;
            _contentsSlotBarTitle = null;
            _contentsSlotTargetButtons.Clear();
            _contentsSlotTypeButtons.Clear();
            _contentsPool.Clear();
            _contentsFloatLastFirstIdx = -1;
        }

        // Row and chrome sizes are baked in at build time, so a scale change rebuilds the window on the same page.
        private void RescaleContentsFloatIfOpen()
        {
            if (_contentsFloatRoot == null) return;
            bool wasOpen = _contentsFloatRoot.activeSelf;
            if (wasOpen)
            {
                SaveContentsScrollToPage();
                PersistContentsFloatGeometry();
            }
            DestroyContentsFloatChrome();
            if (!wasOpen) return;
            ShowContentsFloat();
            ShowCurrentContentsPage();
        }

        private void BuildContentsFloat()
        {
            float s = ChromeScale;
            _contentsFloatScale = s;
            GalleryModalTypography type = new GalleryModalTypography(s);
            int font = type.Body;
            float chromeSz = GalleryUiDesignTokens.ButtonSizeRef * s;
            float titleH = GalleryUiDesignTokens.QuickFiltersTitleBarHeightRef * s;
            float footerH = GalleryUiDesignTokens.QuickFiltersFooterHeightRef * s;
            float navH = GalleryUiDesignTokens.FloatSearchRowHeightRef * s;
            float searchH = GalleryUiDesignTokens.SearchFieldHeightRef * s;
            _contentsFloatFooterH = footerH;

            GameObject host = ResolvePluginsFloatHost();
            if (host == null) return;

            Vector2 sizeRef = new Vector2(640f, 600f);
            Vector2? savedCenter = null;
            try
            {
                if (VPBConfig.Instance != null)
                {
                    FloatGeometrySlot slot = VPBConfig.Instance.GalleryContentsFloatGeometry.Current;
                    savedCenter = slot.SavedPos;
                    Vector2? savedSize = slot.SavedSize(new Vector2(ContentsMinWidthRef, ContentsMinHeightRef), new Vector2(ContentsMaxWidthRef, ContentsMaxHeightRef));
                    if (savedSize.HasValue) sizeRef = savedSize.Value;
                }
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] could not read saved window position: " + ex.Message); }
            Vector2 size = sizeRef * s;

            _contentsFloatRoot = UI.CreateChildRT(host, "VPB_ContentsFloat", AnchorPresets.stretchAll);
            try { SetLayerRecursiveLocal(_contentsFloatRoot, host.layer); } catch { }

            GameObject panel = UI.CreateChildRT(_contentsFloatRoot, "Panel", AnchorPresets.middleCenter, size, Vector2.zero);
            UI.AddImage(panel, PluginsFloatPanelBg);
            panel.AddComponent<RectMask2D>();
            _contentsFloatPanelRT = panel.GetComponent<RectTransform>();
            _contentsFloatPanelRT.pivot = new Vector2(0f, 1f);
            _contentsFloatPanelRT.anchorMin = new Vector2(0.5f, 0.5f);
            _contentsFloatPanelRT.anchorMax = new Vector2(0.5f, 0.5f);
            _contentsFloatPanelRT.sizeDelta = size;
            _contentsFloatPanelRT.anchoredPosition = FloatPanelCoords.CenterToTopLeft(savedCenter ?? new Vector2(-120f, 20f), size);

            GameObject titleBar = UI.CreateChildRT(panel, "TitleBar", AnchorPresets.hStretchTop, new Vector2(0f, titleH), Vector2.zero);
            Image titleBg = UI.AddImage(titleBar, PluginsFloatTitleBarBg);
            if (titleBg != null) titleBg.raycastTarget = true;
            RectTransform titleRT = titleBar.GetComponent<RectTransform>();
            titleRT.pivot = new Vector2(0.5f, 1f);
            titleRT.anchoredPosition = Vector2.zero;
            titleRT.sizeDelta = new Vector2(0f, titleH);
            HorizontalLayoutGroup titleHlg = UI.AddHLG(
                titleBar, spacing: 0f, padding: UI.Pad(0, 0, 0, 0),
                childAlignment: TextAnchor.MiddleCenter,
                childControlWidth: true, childControlHeight: true,
                childForceExpandWidth: false, childForceExpandHeight: false);
            titleBar.AddComponent<RectMask2D>();

            Text grip = UI.CreateLabel(titleBar, "\u2807", font, GalleryUiColorTokens.TextDim, TextAnchor.MiddleCenter, raycastTarget: false, name: "Grip");
            GalleryUiMetrics.ApplyFont(grip, GalleryUiDesignTokens.FontBodyRef, s, GalleryUiDesignTokens.FontMinRef);
            UI.ApplyFloatTitleBarMetrics(titleHlg, grip.gameObject, s);
            UI.CreateFloatTitleWindowIcon(titleBar, "package", GalleryUiDesignTokens.FloatTitleWindowIconSizeRef * s);

            _contentsFloatTitle = UI.CreateEmphasisTitleLabel(titleBar, "Contents", font, Color.white, TextAnchor.MiddleLeft, name: "Title");
            _contentsFloatTitle.horizontalOverflow = HorizontalWrapMode.Overflow;
            UI.AddLE(_contentsFloatTitle.gameObject, flexibleWidth: 1f, minWidth: 48f * s);

            GameObject closeBtn = UI.CreateFloatChromeIconButton(titleBar.transform, chromeSz, "x", GalleryUiColorTokens.ChromeIconWell, HideContentsFloat);
            if (closeBtn != null) AddTooltipPlain(closeBtn, VPBTranslation.T("gallery.contents.close", "Close"));

            var headerDrag = titleBar.AddComponent<UIFloatPanelDrag>();
            headerDrag.Target = _contentsFloatPanelRT;
            headerDrag.OnMoved = PersistContentsFloatGeometry;

            GameObject navRow = UI.CreateChildRT(panel, "NavRow", AnchorPresets.hStretchTop, new Vector2(0f, navH), new Vector2(0f, -titleH));
            RectTransform navRT = navRow.GetComponent<RectTransform>();
            navRT.pivot = new Vector2(0.5f, 1f);
            navRT.sizeDelta = new Vector2(0f, navH);
            navRT.anchoredPosition = new Vector2(0f, -titleH);
            UI.AddHLG(navRow, spacing: UI.GapTight(s),
                padding: UI.Pad(
                    GalleryUiDesignTokens.FloatSearchRowPadRef, GalleryUiDesignTokens.FloatSearchRowPadRef,
                    GalleryUiDesignTokens.FloatSearchRowPadRef, GalleryUiDesignTokens.FloatSearchRowPadRef, s),
                childAlignment: TextAnchor.MiddleLeft,
                childControlWidth: true, childControlHeight: true,
                childForceExpandWidth: false, childForceExpandHeight: false);

            GameObject backBtn = UI.CreateFloatChromeIconButton(navRow.transform, chromeSz, "arrow-left", GalleryUiColorTokens.ChromeIconWell, ContentsBack);
            if (backBtn != null)
            {
                UI.AddLE(backBtn, minWidth: chromeSz, preferredWidth: chromeSz, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);
                AddTooltipPlain(backBtn, VPBTranslation.T("gallery.contents.back", "Back to the previous page"));
            }

            _contentsFloatCrumb = UI.CreateLabel(navRow, "", font, GalleryUiColorTokens.TextDim, TextAnchor.MiddleLeft, raycastTarget: false, name: "Crumb");
            _contentsFloatCrumb.horizontalOverflow = HorizontalWrapMode.Overflow;
            GalleryUiMetrics.ApplyFont(_contentsFloatCrumb, GalleryUiDesignTokens.FontBodyRef, s, GalleryUiDesignTokens.FontMinRef);
            UI.AddLE(_contentsFloatCrumb.gameObject, flexibleWidth: 1f, minWidth: 40f * s);

            _contentsFloatFilter = UI.CreateChromeLayoutInputField(
                navRow.transform, font, searchH, 0f, 8f * s, 2f * s,
                PluginsFloatFilterBg, UI.InputFieldPlaceholderColor,
                VPBTranslation.T("gallery.contents.filter", "Filter this page\u2026"), "ContentsFilter");
            if (_contentsFloatFilter != null)
            {
                LayoutElement fle = _contentsFloatFilter.GetComponent<LayoutElement>();
                if (fle != null) { fle.minWidth = 150f * s; fle.preferredWidth = 190f * s; }
                _contentsFloatFilter.onValueChanged.AddListener(OnContentsFilterChanged);
            }

            GameObject footer = UI.CreateChildRT(panel, "Footer", AnchorPresets.hStretchBottom, new Vector2(0f, footerH), Vector2.zero);
            UI.AddImage(footer, PluginsFloatFooterBarBg);
            RectTransform footerRT = footer.GetComponent<RectTransform>();
            footerRT.pivot = new Vector2(0.5f, 0f);
            footerRT.anchoredPosition = Vector2.zero;
            footerRT.sizeDelta = new Vector2(0f, footerH);
            UI.AddHLG(footer, spacing: UI.GapTight(s), padding: UI.PadFloatFooter(s),
                childAlignment: TextAnchor.MiddleLeft,
                childControlWidth: true, childControlHeight: true,
                childForceExpandWidth: false, childForceExpandHeight: false);
            footer.AddComponent<RectMask2D>();
            GameObject footerDragArea = UI.CreateFloatFooterDragArea(footer);
            if (footerDragArea != null)
            {
                var footerDrag = footerDragArea.AddComponent<UIFloatPanelDrag>();
                footerDrag.Target = _contentsFloatPanelRT;
                footerDrag.OnMoved = PersistContentsFloatGeometry;
            }

            _contentsFloatStatus = UI.CreateLabel(footer, "", font, GalleryUiColorTokens.TextDim, TextAnchor.MiddleLeft, raycastTarget: false, name: "Status");
            _contentsFloatStatus.horizontalOverflow = HorizontalWrapMode.Overflow;
            GalleryUiMetrics.ApplyFont(_contentsFloatStatus, GalleryUiDesignTokens.FontBodyRef, s, GalleryUiDesignTokens.FontMinRef);
            UI.AddLE(_contentsFloatStatus.gameObject, flexibleWidth: 1f, minWidth: 24f * s);

            _contentsFloatApplySelected = UI.CreateUIButton(footer, 130f * s, chromeSz,
                VPBTranslation.T("gallery.contents.apply_selected", "Apply selected"), font, 0, 0, AnchorPresets.middleCenter, ContentsApplySelected);
            UI.AddLE(_contentsFloatApplySelected, minWidth: 130f * s, preferredWidth: 130f * s, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);
            _contentsFloatApplySelected.SetActive(false);

            _contentsMergeToggle = UI.CreateUIButton(footer, 96f * s, chromeSz, "", font, 0, 0, AnchorPresets.middleCenter, ToggleContentsMerge);
            UI.AddLE(_contentsMergeToggle, minWidth: 96f * s, preferredWidth: 96f * s, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);
            AddTooltipPlain(_contentsMergeToggle, VPBTranslation.T("gallery.contents.merge_tip", "On: clothing and hair are added to what the Person wears, and All morphs sets only the morphs the source has. Off: clothing and hair replace what they overlap, and All morphs replaces the whole shape."));
            RefreshContentsMergeToggle();

            GameObject undoBtn = UI.CreateUIButton(footer, 64f * s, chromeSz, VPBTranslation.T("gallery.contents.undo", "Undo"), font, 0, 0, AnchorPresets.middleCenter, ContentsUndo);
            UI.AddLE(undoBtn, minWidth: 64f * s, preferredWidth: 64f * s, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);
            AddTooltipPlain(undoBtn, VPBTranslation.T("gallery.contents.undo_tip", "Undo the last change VPB applied"));

            GameObject resizeHandle = UI.AddChildGOImage(footer, UI.IconButtonBackdrop, AnchorPresets.middleCenter, chromeSz, chromeSz, Vector2.zero, rounded: true);
            resizeHandle.name = "ResizeHandle";
            Image rhImg = resizeHandle.GetComponent<Image>();
            if (rhImg != null) rhImg.raycastTarget = true;
            UI.AddLE(resizeHandle, minWidth: chromeSz, preferredWidth: chromeSz, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);
            try
            {
                Sprite rhSpr = UI.LoadIconSprite("chevrons-down-right", UI.BarIconGlyphTint);
                if (rhSpr != null) UI.AddIconToButton(resizeHandle, rhSpr, 5f * s, UI.IconButtonBackdrop);
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] resize icon failed: " + ex.Message); }
            var resizer = resizeHandle.AddComponent<UIFloatPanelResize>();
            resizer.Target = _contentsFloatPanelRT;
            resizer.GetMinSize = () => new Vector2(ContentsMinWidthRef * _contentsFloatScale, ContentsMinHeightRef * _contentsFloatScale);
            resizer.GetMaxSize = () => new Vector2(ContentsMaxWidthRef * _contentsFloatScale, ContentsMaxHeightRef * _contentsFloatScale);
            resizer.OnResized = () =>
            {
                PersistContentsFloatGeometry();
                UpdateContentsVisibleRows(true);
            };

            BuildContentsSlotBar(panel, s, font, chromeSz, footerH);

            GameObject scrollHost = UI.CreateChildRT(panel, "ScrollHost", AnchorPresets.stretchAll);
            _contentsFloatScrollHostRT = scrollHost.GetComponent<RectTransform>();
            _contentsFloatScrollHostRT.offsetMin = new Vector2(0f, footerH);
            _contentsFloatScrollHostRT.offsetMax = new Vector2(0f, -(titleH + navH));
            UI.AddImage(scrollHost, PluginsFloatScrollBg);
            scrollHost.AddComponent<RectMask2D>();
            float sbW = GalleryUiDesignTokens.QuickFiltersScrollBarWidthRef * s;
            _contentsFloatScroll = scrollHost.AddComponent<ScrollRect>();
            _contentsFloatScroll.horizontal = false;
            _contentsFloatScroll.vertical = true;
            _contentsFloatScroll.movementType = ScrollRect.MovementType.Clamped;
            _contentsFloatScroll.scrollSensitivity = (GalleryUiDesignTokens.PluginsFloatRowHeightRef + 2f) * s / VpbScrollTuning.VamScrollUnitsPerNotch;

            GameObject viewport = UI.CreateChildRT(scrollHost, "Viewport", AnchorPresets.stretchAll);
            RectTransform vpRt = viewport.GetComponent<RectTransform>();
            vpRt.offsetMax = new Vector2(-sbW, 0f);
            viewport.AddComponent<RectMask2D>();
            _contentsFloatScroll.viewport = vpRt;

            GameObject scrollbarGO = UI.CreateScrollBar(scrollHost, sbW, 0f, Scrollbar.Direction.BottomToTop);
            RectTransform sbRT = scrollbarGO.GetComponent<RectTransform>();
            sbRT.anchorMin = new Vector2(1f, 0f);
            sbRT.anchorMax = new Vector2(1f, 1f);
            sbRT.pivot = new Vector2(1f, 1f);
            sbRT.sizeDelta = new Vector2(sbW, 0f);
            sbRT.anchoredPosition = Vector2.zero;
            _contentsFloatScroll.verticalScrollbar = scrollbarGO.GetComponent<Scrollbar>();
            _contentsFloatScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

            // Rows are absolutely positioned and pooled; layout groups over hundreds of rows would hitch.
            GameObject content = new GameObject("Content");
            content.transform.SetParent(viewport.transform, false);
            _contentsFloatContentRT = content.AddComponent<RectTransform>();
            _contentsFloatContentRT.anchorMin = new Vector2(0f, 1f);
            _contentsFloatContentRT.anchorMax = new Vector2(1f, 1f);
            _contentsFloatContentRT.pivot = new Vector2(0.5f, 1f);
            _contentsFloatContentRT.anchoredPosition = Vector2.zero;
            _contentsFloatContentRT.sizeDelta = Vector2.zero;
            _contentsFloatScroll.content = _contentsFloatContentRT;
            _contentsFloatScroll.onValueChanged.AddListener(_ =>
            {
                if (_contentsFloatSuppressEvents) return;
                SaveContentsScrollToPage();
                UpdateContentsVisibleRows(false);
            });

            try { UI.ApplyFloatRootHoverPolicy(_contentsFloatRoot); } catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] hover policy failed: " + ex.Message); }
        }

        // Texture slot picker (where to, then what kind), shown above the footer on the Textures page only.
        private void BuildContentsSlotBar(GameObject panel, float s, int font, float chromeSz, float footerH)
        {
            float lineH = chromeSz + 4f * s;
            _contentsSlotBarH = lineH * 4f + 6f * s;
            _contentsSlotBar = UI.CreateChildRT(panel, "SlotBar", AnchorPresets.hStretchBottom, new Vector2(0f, _contentsSlotBarH), new Vector2(0f, footerH));
            UI.AddImage(_contentsSlotBar, PluginsFloatTitleBarBg);
            RectTransform barRT = _contentsSlotBar.GetComponent<RectTransform>();
            barRT.pivot = new Vector2(0.5f, 0f);
            barRT.sizeDelta = new Vector2(0f, _contentsSlotBarH);
            barRT.anchoredPosition = new Vector2(0f, footerH);
            VerticalLayoutGroup vlg = _contentsSlotBar.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 2f * s;
            vlg.padding = new RectOffset((int)(6f * s), (int)(6f * s), (int)(3f * s), (int)(3f * s));
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            GameObject head = ContentsSlotBarLine(_contentsSlotBar, "Head", lineH, s);
            _contentsSlotBarTitle = UI.CreateLabel(head, "", font, Color.white, TextAnchor.MiddleLeft, HorizontalWrapMode.Overflow, VerticalWrapMode.Truncate, raycastTarget: false, name: "SlotTitle");
            GalleryUiMetrics.ApplyFont(_contentsSlotBarTitle, GalleryUiDesignTokens.FontBodyRef, s, GalleryUiDesignTokens.FontMinRef);
            UI.AddLE(_contentsSlotBarTitle.gameObject, flexibleWidth: 1f, minWidth: 40f * s);
            GameObject clear = UI.CreateUIButton(head, 90f * s, chromeSz, VPBTranslation.T("gallery.contents.slot_clear", "Clear slot"), font, 0, 0, AnchorPresets.middleCenter, ContentsClearPickedSlot);
            UI.AddLE(clear, minWidth: 90f * s, preferredWidth: 90f * s, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);
            AddTooltipPlain(clear, VPBTranslation.T("gallery.contents.slot_clear_tip", "Empty the picked slot on the selected Person"));
            GameObject apply = UI.CreateUIButton(head, 120f * s, chromeSz, VPBTranslation.T("gallery.contents.slot_apply", "Apply to slot"), font, 0, 0, AnchorPresets.middleCenter, ContentsApplyPickedTexture);
            UI.AddLE(apply, minWidth: 120f * s, preferredWidth: 120f * s, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 0f);

            GameObject skinLine = ContentsSlotBarLine(_contentsSlotBar, "Skin", lineH, s);
            for (int i = 0; i < TextureSlots.SkinTargets.Length; i++) ContentsAddSlotButton(skinLine, TextureSlots.SkinTargets[i], true, font, chromeSz, s);
            GameObject materialLine = ContentsSlotBarLine(_contentsSlotBar, "Materials", lineH, s);
            for (int i = 0; i < TextureSlots.MaterialTargets.Length; i++) ContentsAddSlotButton(materialLine, TextureSlots.MaterialTargets[i], true, font, chromeSz, s);
            GameObject typeLine = ContentsSlotBarLine(_contentsSlotBar, "Types", lineH, s);
            for (int i = 0; i < TextureSlots.Types.Length; i++) ContentsAddSlotButton(typeLine, TextureSlots.Types[i], false, font, chromeSz, s);
            _contentsSlotBar.SetActive(false);
        }

        private static GameObject ContentsSlotBarLine(GameObject parent, string name, float lineH, float s)
        {
            GameObject line = new GameObject(name);
            line.transform.SetParent(parent.transform, false);
            line.AddComponent<RectTransform>();
            UI.AddLE(line, minHeight: lineH, preferredHeight: lineH);
            UI.AddHLG(line, spacing: UI.GapTight(s), padding: UI.Pad(0, 0, 0, 0),
                childAlignment: TextAnchor.MiddleLeft,
                childControlWidth: true, childControlHeight: true,
                childForceExpandWidth: false, childForceExpandHeight: false);
            return line;
        }

        private void ContentsAddSlotButton(GameObject line, string key, bool isTarget, int font, float chromeSz, float s)
        {
            string label = isTarget ? TextureSlots.Label(key, null) : key;
            GameObject btn = UI.CreateUIButton(line, 0f, chromeSz, label, font, 0, 0, AnchorPresets.middleCenter,
                () => { if (isTarget) ContentsPickSlotTarget(key); else ContentsPickSlotType(key); });
            UI.AddLE(btn, minWidth: 44f * s, minHeight: chromeSz, preferredHeight: chromeSz, flexibleWidth: 1f);
            Image img = btn.GetComponent<Image>();
            if (img == null) return;
            if (isTarget) _contentsSlotTargetButtons[key] = img;
            else _contentsSlotTypeButtons[key] = img;
        }

        private void SetContentsSlotBarVisible(bool visible)
        {
            if (_contentsSlotBar == null || _contentsFloatScrollHostRT == null) return;
            if (_contentsSlotBar.activeSelf != visible) _contentsSlotBar.SetActive(visible);
            _contentsFloatScrollHostRT.offsetMin = new Vector2(0f, _contentsFloatFooterH + (visible ? _contentsSlotBarH : 0f));
        }

        private void SetContentsStatus(string text)
        {
            if (_contentsFloatStatus != null) _contentsFloatStatus.text = text ?? "";
        }

        private static bool ContentsMergeClothing
        {
            get { return VPBConfig.Instance == null || VPBConfig.Instance.ContentsMergeClothing; }
        }

        private void ToggleContentsMerge()
        {
            if (VPBConfig.Instance == null) return;
            VPBConfig.Instance.ContentsMergeClothing = !VPBConfig.Instance.ContentsMergeClothing;
            ScheduleQuickFiltersConfigSave();
            RefreshContentsMergeToggle();
        }

        private void RefreshContentsMergeToggle()
        {
            if (_contentsMergeToggle == null) return;
            bool on = ContentsMergeClothing;
            Text label = _contentsMergeToggle.GetComponentInChildren<Text>();
            if (label != null) label.text = on ? VPBTranslation.T("gallery.contents.merge_on", "Merge: on") : VPBTranslation.T("gallery.contents.merge_off", "Merge: off");
            ContentsTintSlotButton(_contentsMergeToggle.GetComponent<Image>(), on);
        }

        private void ContentsUndo()
        {
            try
            {
                Undo();
                SetContentsStatus("Undid the last change.");
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] undo failed: " + ex.Message); }
        }

        private float ContentsScrollRange()
        {
            if (_contentsFloatScroll == null || _contentsFloatContentRT == null) return 0f;
            RectTransform vp = _contentsFloatScroll.viewport;
            float viewportH = vp != null ? vp.rect.height : 0f;
            return Mathf.Max(0f, _contentsFloatContentRT.sizeDelta.y - viewportH);
        }

        private void SaveContentsScrollToPage()
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null || _contentsFloatScroll == null || !_contentsPageReady) return;
            page.ScrollY = (1f - Mathf.Clamp01(_contentsFloatScroll.verticalNormalizedPosition)) * ContentsScrollRange();
        }

        private void OnContentsFilterChanged(string text)
        {
            if (_contentsFloatSuppressEvents) return;
            ContentsPage page = _contentsNav.Current;
            if (page == null) return;
            page.FilterText = text ?? "";
            page.ScrollY = 0f;
            RebuildContentsView();
        }

        private void ContentsBack()
        {
            SaveContentsScrollToPage();
            if (!_contentsNav.Pop())
            {
                HideContentsFloat();
                return;
            }
            ShowCurrentContentsPage();
        }

        private void RebuildContentsView()
        {
            ContentsPage page = _contentsNav.Current;
            _contentsView.Clear();
            if (page == null) return;
            string filter = (page.FilterText ?? "").Trim();
            bool filtering = filter.Length > 0;
            ContentsRow header = null;
            bool headerAdded = false;
            int selected = 0;
            for (int i = 0; i < _contentsAllRows.Count; i++)
            {
                ContentsRow row = _contentsAllRows[i];
                if (row.IsHeader)
                {
                    header = row;
                    headerAdded = false;
                    if (!filtering) { _contentsView.Add(row); headerAdded = true; }
                    continue;
                }
                if (row.CanSelect && page.Selected.Contains(row.Key)) selected++;
                if (filtering)
                {
                    bool match = (row.Label != null && row.Label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.Detail != null && row.Detail.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!match) continue;
                    if (header != null && !headerAdded) { _contentsView.Add(header); headerAdded = true; }
                }
                else if (header != null && page.Collapsed.Contains(header.Section)) continue;
                _contentsView.Add(row);
            }

            if (_contentsFloatApplySelected != null) _contentsFloatApplySelected.SetActive(selected > 0);
            if (_contentsFloatContentRT == null || _contentsFloatScroll == null) return;
            float contentH = _contentsView.Count * ContentsRowStride() + 8f * _contentsFloatScale;
            _contentsFloatSuppressEvents = true;
            try
            {
                _contentsFloatContentRT.sizeDelta = new Vector2(0f, Mathf.Max(1f, contentH));
                float range = ContentsScrollRange();
                _contentsFloatScroll.verticalNormalizedPosition = range > 0f ? 1f - Mathf.Clamp01(page.ScrollY / range) : 1f;
            }
            finally { _contentsFloatSuppressEvents = false; }
            UpdateContentsVisibleRows(true);
        }

        private void UpdateContentsVisibleRows(bool force)
        {
            if (_contentsFloatScroll == null || _contentsFloatContentRT == null) return;
            int total = _contentsView.Count;
            float stride = ContentsRowStride();
            RectTransform vp = _contentsFloatScroll.viewport;
            float viewportH = vp != null && vp.rect.height > 1f ? vp.rect.height : 400f;
            float scrollY = (1f - Mathf.Clamp01(_contentsFloatScroll.verticalNormalizedPosition)) * Mathf.Max(0f, total * stride - viewportH);
            int firstIdx = Mathf.Clamp(Mathf.FloorToInt(scrollY / stride), 0, Mathf.Max(0, total - 1));
            if (!force && firstIdx == _contentsFloatLastFirstIdx) return;
            _contentsFloatLastFirstIdx = firstIdx;

            int wanted = Mathf.Clamp(Mathf.CeilToInt(viewportH / stride) + 6, 8, 64);
            while (_contentsPool.Count < wanted) _contentsPool.Add(CreateContentsRowShell());

            float s = _contentsFloatScale;
            float rowH = ContentsRowHeight();
            for (int i = 0; i < _contentsPool.Count; i++)
            {
                GameObject go = _contentsPool[i];
                int idx = firstIdx + i;
                if (idx >= total || i >= wanted) { if (go.activeSelf) go.SetActive(false); continue; }
                if (!go.activeSelf) go.SetActive(true);
                RectTransform rt = (RectTransform)go.transform;
                rt.sizeDelta = new Vector2(-8f * s, rowH);
                rt.anchoredPosition = new Vector2(0f, -idx * stride - 4f * s);
                BindContentsRow(go, _contentsView[idx], rowH);
            }
        }

        // Touches only the images of rows already on screen, so arriving previews do not rebind every row.
        private void RefreshContentsRowThumbs()
        {
            int first = _contentsFloatLastFirstIdx;
            if (first < 0) return;
            for (int i = 0; i < _contentsPool.Count; i++)
            {
                GameObject go = _contentsPool[i];
                int idx = first + i;
                if (!go.activeSelf || idx >= _contentsView.Count) continue;
                ContentsRow row = _contentsView[idx];
                if (row.ThumbKey == null) continue;
                Texture2D tex = ContentThumbs.TryGet(row.ThumbKey);
                if (tex == null) continue;
                RawImage thumb = go.transform.Find("Thumb").GetComponent<RawImage>();
                thumb.texture = tex;
                thumb.color = Color.white;
            }
        }

        private GameObject CreateContentsRowShell()
        {
            float s = _contentsFloatScale;
            float baseH = GalleryUiDesignTokens.PluginsFloatRowHeightRef * s;
            int font = new GalleryModalTypography(s).Body;
            float btnW = 62f * s;

            GameObject row = new GameObject("ContentsRow");
            row.transform.SetParent(_contentsFloatContentRT, false);
            RectTransform rowRT = row.AddComponent<RectTransform>();
            rowRT.anchorMin = new Vector2(0f, 1f);
            rowRT.anchorMax = new Vector2(1f, 1f);
            rowRT.pivot = new Vector2(0.5f, 1f);
            Image bg = UI.AddImage(row, PluginsFloatRowBg);
            if (bg != null) bg.raycastTarget = true;
            row.AddComponent<Button>().transition = Selectable.Transition.None;
            var hover = row.AddComponent<PluginsFloatRowHover>();
            hover.target = bg;

            GameObject check = UI.CreateFloatChromeIconButton(row.transform, baseH - 6f * s, "circle-check", new Color(0f, 0f, 0f, 0f), () => { });
            check.name = "Check";
            RectTransform checkRT = (RectTransform)check.transform;
            checkRT.anchorMin = checkRT.anchorMax = new Vector2(0f, 0.5f);
            checkRT.pivot = new Vector2(0f, 0.5f);

            GameObject thumbGO = new GameObject("Thumb");
            thumbGO.transform.SetParent(row.transform, false);
            RawImage thumb = thumbGO.AddComponent<RawImage>();
            thumb.raycastTarget = false;
            RectTransform thumbRT = thumb.rectTransform;
            thumbRT.anchorMin = thumbRT.anchorMax = new Vector2(0f, 0.5f);
            thumbRT.pivot = new Vector2(0f, 0.5f);

            GameObject iconGO = new GameObject("GIcon");
            iconGO.transform.SetParent(row.transform, false);
            Image gicon = iconGO.AddComponent<Image>();
            gicon.raycastTarget = false;
            gicon.preserveAspect = true;
            RectTransform giconRT = gicon.rectTransform;
            giconRT.anchorMin = giconRT.anchorMax = new Vector2(0f, 0.5f);
            giconRT.pivot = new Vector2(0f, 0.5f);

            Text label = UI.CreateLabel(row, "", font, Color.white, TextAnchor.MiddleLeft, HorizontalWrapMode.Wrap, VerticalWrapMode.Truncate, raycastTarget: false, name: "Label");
            GalleryUiMetrics.ApplyFont(label, GalleryUiDesignTokens.FontBodyRef, s, GalleryUiDesignTokens.FontMinRef);

            Text detail = UI.CreateLabel(row, "", font, GalleryUiColorTokens.TextDim, TextAnchor.MiddleRight, HorizontalWrapMode.Wrap, VerticalWrapMode.Truncate, raycastTarget: false, name: "Detail");
            GalleryUiMetrics.ApplyFont(detail, GalleryUiDesignTokens.FontBodyRef, s, GalleryUiDesignTokens.FontMinRef);
            RectTransform detailRT = detail.rectTransform;
            detailRT.anchorMin = new Vector2(1f, 0f);
            detailRT.anchorMax = new Vector2(1f, 1f);
            detailRT.pivot = new Vector2(1f, 0.5f);

            GameObject open = UI.CreateUIButton(row, btnW, baseH - 6f * s, VPBTranslation.T("gallery.contents.open", "Open"), font, -(btnW + 8f * s), 0f, AnchorPresets.middleRight, () => { });
            open.name = "Open";
            GameObject apply = UI.CreateUIButton(row, btnW, baseH - 6f * s, VPBTranslation.T("gallery.contents.apply", "Apply"), font, -4f * s, 0f, AnchorPresets.middleRight, () => { });
            apply.name = "Apply";
            return row;
        }

        private void BindContentsRow(GameObject go, ContentsRow row, float rowH)
        {
            float s = _contentsFloatScale;
            ContentsPage page = _contentsNav.Current;
            bool pickedTexture = row.IsTexture && ReferenceEquals(row, _contentsPickedTexture);
            Color baseBg = row.IsHeader ? PluginsFloatTitleBarBg : (pickedTexture ? ContentsSelectedBg : PluginsFloatRowBg);
            Image bg = go.GetComponent<Image>();
            if (bg != null) bg.color = baseBg;
            PluginsFloatRowHover hover = go.GetComponent<PluginsFloatRowHover>();
            if (hover != null) hover.SetColors(baseBg, Color.Lerp(baseBg, Color.white, 0.12f));

            float x = 3f * s;
            float smallSide = GalleryUiDesignTokens.PluginsFloatRowHeightRef * s - 6f * s;

            Transform checkTr = go.transform.Find("Check");
            bool selected = row.CanSelect && page != null && page.Selected.Contains(row.Key);
            checkTr.gameObject.SetActive(row.CanSelect);
            if (row.CanSelect)
            {
                ((RectTransform)checkTr).anchoredPosition = new Vector2(x, 0f);
                x += smallSide + 2f * s;
                Transform iconTr = checkTr.Find("Icon");
                Image icon = iconTr != null ? iconTr.GetComponent<Image>() : null;
                if (icon != null) icon.color = selected ? Color.white : new Color(1f, 1f, 1f, 0.22f);
                Button checkBtn = checkTr.GetComponent<Button>();
                checkBtn.onClick.RemoveAllListeners();
                checkBtn.onClick.AddListener(() => ToggleContentsSelection(row));
            }

            RawImage thumb = go.transform.Find("Thumb").GetComponent<RawImage>();
            bool hasThumb = row.ThumbKey != null;
            thumb.gameObject.SetActive(hasThumb);
            if (hasThumb)
            {
                float side = rowH - 6f * s;
                thumb.rectTransform.sizeDelta = new Vector2(side, side);
                thumb.rectTransform.anchoredPosition = new Vector2(x, 0f);
                x += side + 4f * s;
                Texture2D tex = ContentThumbs.TryGet(row.ThumbKey);
                thumb.texture = tex;
                thumb.color = tex != null ? Color.white : new Color(1f, 1f, 1f, 0.06f);
                if (tex == null) ContentThumbs.Request(row.ThumbKey, row.ThumbVarPath, row.ThumbCodePage, row.ThumbInternalPath);
            }

            Image gicon = go.transform.Find("GIcon").GetComponent<Image>();
            Sprite genderSprite = row.GenderIcon != LooseVapGenderProbe.Gender.Unknown ? UI.LoadGenderIconSprite(row.GenderIcon) : null;
            gicon.gameObject.SetActive(genderSprite != null);
            if (genderSprite != null)
            {
                gicon.sprite = genderSprite;
                gicon.rectTransform.sizeDelta = new Vector2(smallSide, smallSide);
                gicon.rectTransform.anchoredPosition = new Vector2(x, 0f);
                x += smallSide + 4f * s;
            }

            bool actions = row.CanOpen || row.CanApply;
            float detailW = (row.IsTexture ? 230f : 190f) * s;
            float right = (actions ? 140f : 10f) * s;

            Text label = go.transform.Find("Label").GetComponent<Text>();
            label.text = row.Label ?? "";
            label.fontStyle = row.IsHeader ? FontStyle.Bold : FontStyle.Normal;
            RectTransform labelRT = label.rectTransform;
            labelRT.offsetMin = new Vector2(x + (row.IsHeader ? 7f : 4f) * s, 0f);
            labelRT.offsetMax = new Vector2(-(right + (string.IsNullOrEmpty(row.Detail) ? 0f : detailW + 6f * s)), 0f);

            Text detail = go.transform.Find("Detail").GetComponent<Text>();
            detail.text = row.Detail ?? "";
            detail.rectTransform.sizeDelta = new Vector2(detailW, 0f);
            detail.rectTransform.anchoredPosition = new Vector2(-right, 0f);

            Button rowBtn = go.GetComponent<Button>();
            rowBtn.onClick.RemoveAllListeners();
            if (row.IsHeader && !row.OpensTextures) rowBtn.onClick.AddListener(() => ToggleContentsSection(row.Section));
            else if (row.IsTexture) rowBtn.onClick.AddListener(() => ContentsPickTexture(row));
            else if (row.CanOpen) rowBtn.onClick.AddListener(() => ContentsOpenRow(row));

            GameObject open = go.transform.Find("Open").gameObject;
            open.SetActive(row.CanOpen);
            if (row.CanOpen)
            {
                Text openText = open.GetComponentInChildren<Text>();
                if (openText != null) openText.text = row.OpenLabel ?? VPBTranslation.T("gallery.contents.open", "Open");
                Button b = open.GetComponent<Button>();
                b.onClick.RemoveAllListeners();
                b.onClick.AddListener(() => ContentsOpenRow(row));
            }
            GameObject apply = go.transform.Find("Apply").gameObject;
            apply.SetActive(row.CanApply);
            if (row.CanApply)
            {
                Button b = apply.GetComponent<Button>();
                b.onClick.RemoveAllListeners();
                b.onClick.AddListener(() => ContentsApplyRow(row));
            }
        }

        private void ToggleContentsSection(string section)
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null || string.IsNullOrEmpty(section)) return;
            if (!page.Collapsed.Remove(section)) page.Collapsed.Add(section);
            SaveContentsScrollToPage();
            RebuildContentsView();
        }

        private void ToggleContentsSelection(ContentsRow row)
        {
            ContentsPage page = _contentsNav.Current;
            if (page == null || !row.CanSelect) return;
            if (!page.Selected.Remove(row.Key)) page.Selected.Add(row.Key);
            if (_contentsFloatApplySelected != null) _contentsFloatApplySelected.SetActive(page.Selected.Count > 0);
            UpdateContentsVisibleRows(true);
        }
    }
}
