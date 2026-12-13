using System;
using System.Collections;
using System.Collections.Generic;
using SimpleJSON;
using UnityEngine;
using UnityEngine.UI;
using MVR.FileManagement;
using VPB.src.util;

namespace VPB
{
    public partial class GalleryPanel
    {
        private Transform importSidebarTypeRadioContainer;
        private Transform importSidebarOptionsPanelHost;
        private GameObject importSidebarSceneAppearanceOptions;
        private bool importSidebarApplying;
        private sealed class PreparedImport
        {
            internal VpbResourceType Type;
            internal VpbResourceType DispatchType;
            internal ClothingApplyMode Mode;
            internal string StorableOverride;
            internal JSONClass Json;
            internal JSONClass ClothingSupplement;
        }
        private readonly Dictionary<VpbResourceType, GameObject> importSidebarTypeRadioButtons
            = new Dictionary<VpbResourceType, GameObject>();
        private readonly Dictionary<VpbResourceType, Text> importSidebarTypeRadioLabels
            = new Dictionary<VpbResourceType, Text>();
        // Per-type item count parsed from the selected source atom (only for introspectable types: Clothing/Hair/Morphs/Plugins).
        private readonly Dictionary<VpbResourceType, int> importSidebarSourceTypeCounts
            = new Dictionary<VpbResourceType, int>();
        private Button importSidebarApplyButton;
        private Text importSidebarApplyButtonLabel;
        private RectTransform importSidebarApplyReasonRT;
        private Text importSidebarApplyReasonLabel;
        private Image importSidebarApplyReasonBg;
        // Warm-path scratch — reuse across source-availability refreshes (no per-refresh List alloc).
        private readonly List<VpbResourceType> _importSidebarPausedScratch = new List<VpbResourceType>(8);
        private readonly System.Text.StringBuilder _importSidebarStatusSb = new System.Text.StringBuilder(96);

        private GameObject importSidebarPluginChecklistRoot;
        // ContentSizeFitter collapses flexible-only height, so reserve space from live row count.
        private LayoutElement importSidebarPluginChecklistLe;
        // How many rows are visible before the checklist starts to scroll (drives the reserved height).
        private const int ImportSidebarVisiblePluginRows = 8;
        private GameObject importSidebarPluginBulkRow;
        private const int ImportSidebarMaxPluginRows = 24;
        private readonly List<GameObject> importSidebarPluginRowPool = new List<GameObject>(ImportSidebarMaxPluginRows);
        // Enumerated once per source/target change; checkbox clicks re-skin from this, never re-parse the atom.
        private List<ImportPluginEntry> importSidebarPluginEntries = new List<ImportPluginEntry>();

        private sealed class ImportPluginEntry
        {
            public string Key;
            public string Name;
            public string Label;
        }

        private sealed class ImportCUAChecklistHandles
        {
            public GameObject ChecklistRoot;
            public LayoutElement ChecklistLe;
            public GameObject BulkRow;
            public readonly List<GameObject> RowPool = new List<GameObject>(ImportSidebarMaxCUARows);
        }

        private const int ImportSidebarVisibleCUARows = 8;
        private const int ImportSidebarMaxCUARows = 24;
        private readonly ImportCUAChecklistHandles importSidebarAppearanceCUAUi = new ImportCUAChecklistHandles();
        private readonly ImportCUAChecklistHandles importSidebarCuaOnlyCUAUi = new ImportCUAChecklistHandles();
        private List<ImportCUAEntry> importSidebarCUAEntries = new List<ImportCUAEntry>();
        private readonly HashSet<string> importSidebarSelectedCUAKeys = new HashSet<string>(StringComparer.Ordinal);
        private string importSidebarCUASelectionSig;

        private sealed class ImportCUAEntry
        {
            public string Id;
            public bool LinksToPerson;
        }

        private const int ImportSidebarVisibleSceneAtomRows = 6;
        private const float ImportSidebarSceneAtomRowHeightMul = 1.5f;
        private const int ImportSidebarMaxSceneAtomRows = 256;
        private const int ImportSidebarSceneAtomRowPoolInitial = 32;
        private readonly ImportCUAChecklistHandles importSidebarSceneAtomUi = new ImportCUAChecklistHandles();
        private List<ImportSceneAtomEntry> importSidebarSceneAtomEntries = new List<ImportSceneAtomEntry>();
        private List<ImportSceneAtomEntry> importSidebarSceneAtomFilteredEntries = new List<ImportSceneAtomEntry>();
        private readonly HashSet<string> importSidebarSelectedSceneAtomKeys = new HashSet<string>(StringComparer.Ordinal);
        private string importSidebarSceneAtomSelectionSig;
        private GameObject importSidebarSceneAtomSearchRow;
        private InputField importSidebarSceneAtomSearchInput;
        private GameObject importSidebarSceneAtomEmptyHintRow;
        private Text importSidebarSceneAtomEmptyHint;

        private sealed class ImportSceneAtomEntry
        {
            public string Id;
            public string Type;
            public bool LinksToPerson;
            public bool UidCollision;
            public string[] SubSceneDescendantIds;
        }

        private GameObject importSidebarOnlySuppressRealRow;
        private GameObject importSidebarImportCUARow;
        private GameObject importSidebarCUARelativeRow;

        private readonly List<System.Action> importSidebarOptionToggleRefreshers = new List<System.Action>();

        private static readonly VpbResourceType[] ImportSidebarTypeOrder = new VpbResourceType[]
        {
            VpbResourceType.Appearance,
            VpbResourceType.Clothing,
            VpbResourceType.Hair,
            VpbResourceType.Pose,
            VpbResourceType.Skin,
            VpbResourceType.Morphs,
            VpbResourceType.BreastPhysics,
            VpbResourceType.Glute,
            VpbResourceType.Plugins,
            VpbResourceType.CUA,
            VpbResourceType.Atoms,
            VpbResourceType.General,
        };

        private void BuildImportSidebarOptionsRows(Transform content)
        {
            if (content == null) return;

            BuildImportSidebarTypeRadio(content);
            BuildImportSidebarOptionsPanelHost(content);

            RefreshTypeRadioVisibility();
            // Restore the persisted last-used type (LoadImportSidebarPrefs ran before the panels were built).
            OnImportSidebarTypeChosen(importSidebarPresetType, true);
        }

        private void BuildImportSidebarTypeRadio(Transform parent)
        {
            GameObject bulkRow = new GameObject("BulkSelectRow");
            bulkRow.transform.SetParent(parent, false);
            LayoutElement bulkLe = UI.AddLE(bulkRow, preferredHeight: ImportSidebarBaseRowHeight, flexibleWidth: 1f);
            HorizontalLayoutGroup bulkHlg = UI.AddHLG(bulkRow, spacing: ImportSidebarBaseRowSpacing, childForceExpandHeight: true);

            BuildImportSidebarBulkButton(bulkRow.transform,
                VPBTranslation.T("gallery.import.select_all_types", "Select All"),
                "gallery.import.select_all_tip", "Select every resource type",
                ImportSidebarSelectAllBg, ImportSidebarSelectAllTypes);
            BuildImportSidebarBulkButton(bulkRow.transform,
                VPBTranslation.T("gallery.import.clear_all_types", "Clear All"),
                "gallery.import.clear_all_tip", "Deselect every resource type",
                ImportSidebarClearAllBg, ImportSidebarClearAllTypes);
            GameObject multiBtn = BuildImportSidebarBulkButton(bulkRow.transform,
                "Accumulate",
                "gallery.import.multi_select_tip",
                "When on, type chips accumulate; when off, each click picks one type",
                ImportSidebarMultiToggleBg, OnImportSidebarMultiSelectClicked);
            importSidebarMultiToggleBg = multiBtn.GetComponent<Image>();
            importSidebarMultiToggleLabel = multiBtn.GetComponentInChildren<Text>();
            RefreshImportSidebarMultiToggleVisual();

            LayoutElement bulkLeC = bulkLe;
            HorizontalLayoutGroup bulkHlgCaptured = bulkHlg;
            innerPaneScaleActions.Add(s => {
                if (bulkLeC != null) bulkLeC.preferredHeight = ImportSidebarBaseRowHeight * s;
                if (bulkHlgCaptured != null) bulkHlgCaptured.spacing = ImportSidebarBaseRowSpacing * s;
            });

            GameObject grid = new GameObject("TypeRadio");
            grid.transform.SetParent(parent, false);

            RectTransform rt = grid.AddComponent<RectTransform>();
            importSidebarTypeRadioContainer = rt;
            const int typeRadioRows = 6;
            float rowH = ImportSidebarBaseRowHeight;
            float gap = ImportSidebarBaseRowSpacing;
            float contentW = ImportSidebarBaseWidth - ImportSidebarScrollBarWidthRef - ImportSidebarInnerPadHRef;
            float cellW = Mathf.Floor((contentW - gap) * 0.5f);
            LayoutElement le = UI.AddLE(grid, preferredHeight: typeRadioRows * rowH + (typeRadioRows - 1) * gap, flexibleWidth: 1f);

            GridLayoutGroup g = grid.AddComponent<GridLayoutGroup>();
            g.cellSize = new Vector2(cellW, rowH);
            g.spacing = new Vector2(gap, gap);
            g.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            g.constraintCount = 2;

            LayoutElement leCaptured = le;
            innerPaneScaleActions.Add(s => SyncImportSidebarTypeRadioGridWidth(s));

            for (int i = 0; i < ImportSidebarTypeOrder.Length; i++)
            {
                VpbResourceType t = ImportSidebarTypeOrder[i];
                GameObject row = new GameObject("Type_" + t);
                row.transform.SetParent(grid.transform, false);
                Image rb = AddImportSidebarRoundedBg(row, ColorInactiveRow);
                Button b = row.AddComponent<Button>();
                b.targetGraphic = rb;
                UI.NeutralizeSelectableColorTint(b);
                UI.EnsureFloatChromeHoverBorder(row, inward: true);

                Text typeLabel = CreateImportSidebarLabel(row.transform, ShortNameForType(t), ImportSidebarBaseFontSize);
                typeLabel.alignment = TextAnchor.MiddleLeft;

                Text typeLabelCaptured = typeLabel;
                innerPaneScaleActions.Add(s => ApplyScaledFont(typeLabelCaptured, ImportSidebarBaseFontSize, s));

                VpbResourceType captured = t;
                b.onClick.AddListener(() => OnImportSidebarTypeChosen(captured, importSidebarMultiSelectTypes));
                AddDynamicTooltip(row, () => BuildImportTypeTooltip(captured));

                importSidebarTypeRadioButtons[t] = row;
                importSidebarTypeRadioLabels[t] = typeLabel;
            }
        }

        private GameObject BuildImportSidebarSelectClearBulkRow(
            Transform parent,
            string rowName,
            string selectLabel, string selectTipKey, string selectTipDefault, UnityEngine.Events.UnityAction onSelect,
            string clearLabel, string clearTipKey, string clearTipDefault, UnityEngine.Events.UnityAction onClear)
        {
            GameObject bulk = new GameObject(rowName);
            bulk.transform.SetParent(parent, false);
            LayoutElement bulkLe = UI.AddLE(bulk, preferredHeight: ImportSidebarBaseRowHeight, flexibleWidth: 1f);
            UI.AddHLG(bulk, spacing: ImportSidebarBaseRowSpacing, childForceExpandHeight: true);
            BuildImportSidebarBulkButton(bulk.transform, selectLabel, selectTipKey, selectTipDefault, ImportSidebarSelectAllBg, onSelect);
            BuildImportSidebarBulkButton(bulk.transform, clearLabel, clearTipKey, clearTipDefault, ImportSidebarClearAllBg, onClear);
            LayoutElement bulkLeC = bulkLe;
            innerPaneScaleActions.Add(s => {
                if (bulkLeC != null) bulkLeC.preferredHeight = ImportSidebarBaseRowHeight * s;
            });
            bulk.SetActive(false);
            return bulk;
        }

        private void AddImportSidebarChecklistCaption(Transform content, string captionText)
        {
            Text caption = AddSimpleLabelText(content, captionText, ImportSidebarBaseFontSize, UI.PopupMutedText);
            LayoutElement capLe = UI.AddLE(caption.gameObject, preferredHeight: ImportSidebarBaseRowHeight, flexibleWidth: 1f);
            Text capCaptured = caption;
            LayoutElement capLeCaptured = capLe;
            innerPaneScaleActions.Add(s => {
                if (capLeCaptured != null) capLeCaptured.preferredHeight = ImportSidebarBaseRowHeight * s;
                ApplyScaledFont(capCaptured, ImportSidebarBaseFontSize, s);
            });
        }

        private GameObject BuildImportSidebarBulkButton(Transform parent, string label,
            string tipKey, string tipDefault, Color bgColor, UnityEngine.Events.UnityAction onClick)
        {
            GameObject btnGO = new GameObject("BulkBtn_" + label);
            btnGO.transform.SetParent(parent, false);
            LayoutElement btnLe = UI.AddLE(btnGO, preferredHeight: ImportSidebarBaseRowHeight, flexibleWidth: 1f);
            Image bg = AddImportSidebarRoundedBg(btnGO, bgColor);
            Button btn = btnGO.AddComponent<Button>();
            btn.targetGraphic = bg;
            UI.NeutralizeSelectableColorTint(btn);
            UI.EnsureFloatChromeHoverBorder(btnGO, inward: true);
            Text txt = CreateImportSidebarLabel(btnGO.transform, label, ImportSidebarBaseFontSize);
            txt.alignment = TextAnchor.MiddleCenter;
            btn.onClick.AddListener(onClick);
            AddTooltip(btnGO, tipKey, tipDefault);
            Text txtCaptured = txt;
            LayoutElement btnLeCaptured = btnLe;
            innerPaneScaleActions.Add(s => {
                ApplyScaledFont(txtCaptured, ImportSidebarBaseFontSize, s);
                if (btnLeCaptured != null) btnLeCaptured.preferredHeight = ImportSidebarBaseRowHeight * s;
            });
            return btnGO;
        }

        private string ImportSidebarSelectedTypesSummary()
        {
            int n = importSidebarMultiSelectedTypes.Count;
            if (n == 0) return "\u2014";
            if (n == 1)
            {
                foreach (VpbResourceType t in importSidebarMultiSelectedTypes)
                    return ShortNameForType(t);
            }
            return n + " " + VPBTranslation.T("gallery.import.wizard.multi_type_count", "types");
        }

        private static string ShortNameForType(VpbResourceType t)
        {
            switch (t)
            {
                case VpbResourceType.Appearance:    return "Appear";
                case VpbResourceType.Clothing:      return "Clothing";
                case VpbResourceType.Hair:          return "Hair";
                case VpbResourceType.Pose:          return "Pose";
                case VpbResourceType.Skin:          return "Skin";
                case VpbResourceType.Morphs:        return "Morphs";
                case VpbResourceType.BreastPhysics: return "Breast";
                case VpbResourceType.Glute:         return "Glute";
                case VpbResourceType.Plugins:       return "Plugins";
                case VpbResourceType.CUA:           return "CUA";
                case VpbResourceType.Atoms:         return "Atoms";
                case VpbResourceType.General:       return "General";
                default: return t.ToString();
            }
        }

        private bool IsImportTypeAvailable(VpbResourceType t)
        {
            int c;
            return !importSidebarSourceTypeCounts.TryGetValue(t, out c) || c > 0;
        }

        private bool IsImportTypePaused(VpbResourceType t)
        {
            return importSidebarMultiSelectedTypes.Contains(t) && !IsImportTypeAvailable(t);
        }

        private int CountAvailableSelectedImportTypes()
        {
            int n = 0;
            foreach (VpbResourceType t in importSidebarMultiSelectedTypes)
            {
                if (IsImportTypeAvailable(t)) n++;
            }
            return n;
        }

        private void RefreshTypeRadioVisibility()
        {
            bool show = ImportSidebarCategoryAllowed() || importSidebarDetached;
            if (importSidebarTypeRadioContainer != null)
                importSidebarTypeRadioContainer.gameObject.SetActive(show);
        }

        private void BuildImportSidebarOptionsPanelHost(Transform parent)
        {
            GameObject host = new GameObject("PanelHost");
            host.transform.SetParent(parent, false);

            RectTransform rt = host.AddComponent<RectTransform>();
            importSidebarOptionsPanelHost = rt;
            LayoutElement le = UI.AddLE(host, flexibleWidth: 1f);
            VerticalLayoutGroup hostVlg = UI.AddVLG(host, spacing: 0f);
            ContentSizeFitter hostCsf = host.AddComponent<ContentSizeFitter>();
            hostCsf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            foreach (VpbResourceType t in ImportSidebarTypeOrder)
            {
                GameObject panel = BuildOptionPanelFor(t, host.transform);
                importSidebarOptionPanels[t] = panel;
                panel.SetActive(false);
            }
        }

        private GameObject BuildOptionPanelFor(VpbResourceType t, Transform parent)
        {
            GameObject panel = new GameObject("Panel_" + t);
            panel.transform.SetParent(parent, false);

            RectTransform rt = panel.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            ContentSizeFitter csf = panel.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup vlg = UI.AddVLG(panel, spacing: ImportSidebarBaseRowSpacing);

            VerticalLayoutGroup vlgCaptured = vlg;
            innerPaneScaleActions.Add(s => { if (vlgCaptured != null) vlgCaptured.spacing = ImportSidebarBaseRowSpacing * s; });

            AddOptionGroupHeader(panel.transform, DisplayNameForType(t));

            switch (t)
            {
                case VpbResourceType.Appearance:
                    AddOptionToggle(panel.transform, "Disable scale change",
                        () => importSidebarSuppressScale, v => importSidebarSuppressScale = v, null,
                        VPBTranslation.T("gallery.import.opt.appr_scale", "Keep the target person's current height/scale instead of applying the source's scale."));
                    AddOptionToggle(panel.transform, "Disable clothing load",
                        () => importSidebarSuppressClothingLoad,
                        v => { importSidebarSuppressClothingLoad = v; RefreshAppearanceConditionalRows(); }, null,
                        VPBTranslation.T("gallery.import.opt.appr_noclothing", "Import the look but leave the target's current clothing untouched."));
                    importSidebarOnlySuppressRealRow = AddOptionToggle(panel.transform, "  Only disable real clothing",
                        () => importSidebarOnlySuppressRealClothing, v => importSidebarOnlySuppressRealClothing = v, null,
                        VPBTranslation.T("gallery.import.opt.appr_realclothing", "When skipping clothing, still import accessories/hair-like items \u2014 only real garments are skipped."));
                    importSidebarSceneAppearanceOptions = new GameObject("SceneAppearanceOptions");
                    importSidebarSceneAppearanceOptions.transform.SetParent(panel.transform, false);
                    UI.AddVLG(importSidebarSceneAppearanceOptions, spacing: 0f);
                    UI.AddLE(importSidebarSceneAppearanceOptions, flexibleWidth: 1f);
                    importSidebarImportCUARow = AddOptionToggle(importSidebarSceneAppearanceOptions.transform, "Import atom CUAs",
                        () => importSidebarImportLinkedCUAs,
                        v => { importSidebarImportLinkedCUAs = v; RefreshCUAChecklist(); RefreshAppearanceConditionalRows(); }, null,
                        VPBTranslation.T("gallery.import.opt.appr_cua", "Also import Custom Unity Assets (props: horns, tails, etc.) attached to the source person."));
                    AddOptionToggle(importSidebarSceneAppearanceOptions.transform, "Pick CUAs to import",
                        () => importSidebarPickCUAs,
                        v => { importSidebarPickCUAs = v; RefreshCUAChecklist(); }, null,
                        VPBTranslation.T("gallery.import.opt.pick_cua", "Show a checklist to choose which CUAs to import instead of importing all of them."));
                    importSidebarCUARelativeRow = AddOptionToggle(importSidebarSceneAppearanceOptions.transform, "Place off-person relative to person",
                        () => importSidebarCUARelativeToPerson,
                        v => importSidebarCUARelativeToPerson = v, null,
                        VPBTranslation.T("gallery.import.opt.cua_relative", "Position CUAs that aren't parented to a bone relative to the target person rather than at their absolute scene coordinates."));
                    AddOptionToggle(importSidebarSceneAppearanceOptions.transform, "Merge load",
                        () => importSidebarCuaMergeLoad, v => importSidebarCuaMergeLoad = v, null,
                        VPBTranslation.T("gallery.import.opt.cua_merge", "Add the imported CUAs alongside the target's existing ones instead of replacing them."));
                    BuildImportSidebarCUAChecklist(importSidebarSceneAppearanceOptions.transform, importSidebarAppearanceCUAUi);
                    AddOptionToggle(importSidebarSceneAppearanceOptions.transform, "Delete current atom CUAs",
                        () => importSidebarDeleteTargetCUAs, v => importSidebarDeleteTargetCUAs = v,
                        GalleryUiColorTokens.AccentDangerStrong,
                        VPBTranslation.T("gallery.import.opt.cua_delete", "Destructive: remove all CUAs currently on the target person before importing."));
                    RefreshAppearanceConditionalRows();
                    break;

                case VpbResourceType.Clothing:
                    AddOptionToggle(panel.transform, "Merge load",
                        () => importSidebarMergeClothingOrHair, v => importSidebarMergeClothingOrHair = v, null,
                        VPBTranslation.T("gallery.import.opt.cloth_merge", "Add the source clothing on top of what the target already wears instead of replacing the whole outfit."));
                    AddOptionToggle(panel.transform, "Only replace \"real\" clothing",
                        () => importSidebarOnlyReplaceRealClothing, v => importSidebarOnlyReplaceRealClothing = v, null,
                        VPBTranslation.T("gallery.import.opt.cloth_real", "Keep accessory/non-garment items on the target; only real garments get replaced."));
                    break;

                case VpbResourceType.Hair:
                    AddOptionToggle(panel.transform, "Merge load",
                        () => importSidebarMergeClothingOrHair, v => importSidebarMergeClothingOrHair = v, null,
                        VPBTranslation.T("gallery.import.opt.hair_merge", "Add the source hair alongside the target's existing hair instead of replacing it."));
                    break;

                case VpbResourceType.Pose:
                    AddOptionToggle(panel.transform, "Disable morph load",
                        () => importSidebarSubToggles.SuppressMorphLoad,
                        v => importSidebarSubToggles.SuppressMorphLoad = v, null,
                        VPBTranslation.T("gallery.import.opt.pose_nomorph", "Apply the pose only; don't touch the target's morphs (body/face shape)."));
                    AddOptionToggle(panel.transform, "Disable root-node load",
                        () => importSidebarSubToggles.SuppressRootNodeLoad,
                        v => importSidebarSubToggles.SuppressRootNodeLoad = v, null,
                        VPBTranslation.T("gallery.import.opt.pose_noroot", "Apply the pose in place without moving the person's root position/rotation in the scene."));
                    break;

                case VpbResourceType.Morphs:
                    AddOptionToggle(panel.transform, "Include Appearance morphs",
                        () => importSidebarSubToggles.IncludeAppearanceMorphs,
                        v => importSidebarSubToggles.IncludeAppearanceMorphs = v, null,
                        VPBTranslation.T("gallery.import.opt.morph_appr", "Import morphs that shape the look (face/body appearance)."));
                    AddOptionToggle(panel.transform, "Include Physical/Pose morphs",
                        () => importSidebarSubToggles.IncludePhysicalPoseMorphs,
                        v => importSidebarSubToggles.IncludePhysicalPoseMorphs = v, null,
                        VPBTranslation.T("gallery.import.opt.morph_phys", "Import physical/pose-driven morphs (e.g. joint corrective and physics morphs)."));
                    break;

                case VpbResourceType.Plugins:
                    AddOptionToggle(panel.transform, "Pick plugins to import",
                        () => importSidebarPickPlugins,
                        v => { importSidebarPickPlugins = v; RefreshPluginChecklist(); },
                        null,
                        VPBTranslation.T("gallery.import.opt.pick_plugins", "Show a checklist to choose which plugins to import instead of importing all of them."));
                    AddOptionToggle(panel.transform, "Migrate self-UID references",
                        () => importSidebarMigratePluginUIDs,
                        v => importSidebarMigratePluginUIDs = v,
                        null,
                        VPBTranslation.T("gallery.import.opt.plugin_uid", "Rewrite plugin settings that point at the source atom's name so they point at the target atom (fixes self-references after import)."));
                    AddOptionToggle(panel.transform, "Clear existing plugins",
                        () => importSidebarClearExistingPlugins,
                        v => importSidebarClearExistingPlugins = v,
                        null,
                        VPBTranslation.T("gallery.import.opt.plugin_clear", "Remove the target's current plugins first. When off, each selected slot adds a new instance, even if the same script is already on the target."));
                    BuildImportSidebarPluginChecklist(panel.transform);
                    break;

                case VpbResourceType.CUA:
                    AddOptionToggle(panel.transform, "Merge load",
                        () => importSidebarCuaMergeLoad, v => importSidebarCuaMergeLoad = v, null,
                        VPBTranslation.T("gallery.import.opt.cua_merge", "Add the imported CUAs alongside the target's existing ones instead of replacing them."));
                    AddOptionToggle(panel.transform, "Pick CUAs to import",
                        () => importSidebarPickCUAs,
                        v => { importSidebarPickCUAs = v; RefreshCUAChecklist(); }, null,
                        VPBTranslation.T("gallery.import.opt.pick_cua", "Show a checklist to choose which CUAs to import instead of importing all of them."));
                    AddOptionToggle(panel.transform, "Place off-person relative to person",
                        () => importSidebarCUARelativeToPerson,
                        v => importSidebarCUARelativeToPerson = v, null,
                        VPBTranslation.T("gallery.import.opt.cua_relative", "Position CUAs that aren't parented to a bone relative to the target person rather than at their absolute scene coordinates."));
                    BuildImportSidebarCUAChecklist(panel.transform, importSidebarCuaOnlyCUAUi);
                    AddOptionToggle(panel.transform, "Delete current atom CUAs",
                        () => importSidebarDeleteTargetCUAs, v => importSidebarDeleteTargetCUAs = v,
                        GalleryUiColorTokens.AccentDangerStrong,
                        VPBTranslation.T("gallery.import.opt.cua_delete", "Destructive: remove all CUAs currently on the target person before importing."));
                    break;

                case VpbResourceType.Atoms:
                    AddOptionToggle(panel.transform, "Skip existing atoms",
                        () => importSidebarSceneAtomSkipDuplicates,
                        v => importSidebarSceneAtomSkipDuplicates = v, null,
                        VPBTranslation.T("gallery.import.opt.atom_skip", "Don't import a source atom if an atom with the same name already exists in the current scene (avoids duplicates)."));
                    AddOptionToggle(panel.transform, "Place relative to target person",
                        () => importSidebarSceneAtomRelativeToPerson,
                        v => importSidebarSceneAtomRelativeToPerson = v, null,
                        VPBTranslation.T("gallery.import.opt.atom_relative", "Offset imported atoms relative to the target person instead of dropping them at their absolute source coordinates."));
                    AddOptionToggle(panel.transform, "Pick atoms to import",
                        () => importSidebarPickSceneAtoms,
                        v => { importSidebarPickSceneAtoms = v; RefreshSceneAtomChecklist(); RebuildImportSidebarContent(); },
                        null,
                        VPBTranslation.T("gallery.import.opt.pick_atoms", "Show a searchable checklist to choose which scene atoms to import instead of importing all of them. Checking a SubScene also selects its parented atoms; checking a child selects only that atom."));
                    AddOptionToggle(panel.transform, "Always show remap prompt",
                        () => importSidebarAlwaysShowRemapPrompt,
                        v => importSidebarAlwaysShowRemapPrompt = v, null,
                        VPBTranslation.T(
                            "gallery.import.opt.always_show_remap",
                            "Open Remap Atom UIDs on every scene atom import. Off (default) = prompt only when a referenced atom is missing live, is ambiguous, or has a plugin slot that cannot be matched."));
                    BuildImportSidebarSceneAtomSearchRow(panel.transform);
                    BuildImportSidebarSceneAtomChecklist(panel.transform);
                    break;

                case VpbResourceType.General:
                    AddOptionToggle(panel.transform, "Include Physical",
                        () => importSidebarSubToggles.IncludePhysical,
                        v => importSidebarSubToggles.IncludePhysical = v, null,
                        VPBTranslation.T("gallery.import.opt.gen_physical", "Import physical settings (physics, collision, joint parameters) from the source."));
                    AddOptionToggle(panel.transform, "Include Pose",
                        () => importSidebarSubToggles.IncludePose,
                        v => importSidebarSubToggles.IncludePose = v, null,
                        VPBTranslation.T("gallery.import.opt.gen_pose", "Import the body pose from the source."));
                    AddOptionToggle(panel.transform, "Include Appearance",
                        () => importSidebarSubToggles.IncludeAppearance,
                        v => importSidebarSubToggles.IncludeAppearance = v, null,
                        VPBTranslation.T("gallery.import.opt.gen_appr", "Import appearance (morphs, skin, hair, clothing) from the source."));
                    GameObject mocapRow = AddOptionToggle(panel.transform, "Include Mocap",
                        () => importSidebarSubToggles.IncludeMocap,
                        v => importSidebarSubToggles.IncludeMocap = v, null,
                        VPBTranslation.T("gallery.import.opt.gen_mocap", "Motion-capture animation data (not available for this import type)."));
                    Button mocapBtn = mocapRow.GetComponent<Button>();
                    if (mocapBtn != null) mocapBtn.interactable = false;
                    break;

                case VpbResourceType.Skin:
                case VpbResourceType.BreastPhysics:
                case VpbResourceType.Glute:
                    AddOptionGroupNote(panel.transform, "No extra options \u2014 imported as-is.");
                    break;
            }
            return panel;
        }

        private void AddOptionGroupHeader(Transform parent, string label)
        {
            GameObject row = new GameObject("GroupHeader_" + label);
            row.transform.SetParent(parent, false);
            LayoutElement le = UI.AddLE(row, preferredHeight: ImportSidebarBaseRowHeight, flexibleWidth: 1f);
            Image bg = AddImportSidebarRoundedBg(row, ImportSidebarGroupHeaderBg, raycastTarget: false);
            Text t = CreateImportSidebarLabel(row.transform, label, ImportSidebarBaseFontSize);
            t.alignment = TextAnchor.MiddleLeft;
            t.color = GalleryUiColorTokens.TextPrimary;
            LayoutElement leC = le;
            Text tC = t;
            innerPaneScaleActions.Add(s => {
                if (leC != null) leC.preferredHeight = ImportSidebarBaseRowHeight * s;
                ApplyScaledFont(tC, ImportSidebarBaseFontSize, s);
            });
        }

        private void AddOptionGroupNote(Transform parent, string note)
        {
            GameObject row = new GameObject("GroupNote");
            row.transform.SetParent(parent, false);
            LayoutElement le = UI.AddLE(row, preferredHeight: ImportSidebarBaseRowHeight * 0.85f, flexibleWidth: 1f);
            Text t = AddSimpleLabelText(row.transform, note, ImportSidebarBaseFontSize, GalleryUiColorTokens.TextDim);
            t.fontStyle = FontStyle.Italic;
            LayoutElement leC = le;
            Text tC = t;
            innerPaneScaleActions.Add(s => {
                if (leC != null) leC.preferredHeight = ImportSidebarBaseRowHeight * 0.85f * s;
                ApplyScaledFont(tC, ImportSidebarBaseFontSize, s);
            });
        }

        private static string DisplayNameForType(VpbResourceType t)
        {
            switch (t)
            {
                case VpbResourceType.Appearance:    return "Appearance";
                case VpbResourceType.Clothing:      return "Clothing";
                case VpbResourceType.Hair:          return "Hair";
                case VpbResourceType.Pose:          return "Pose";
                case VpbResourceType.Skin:          return "Skin";
                case VpbResourceType.Morphs:        return "Morphs";
                case VpbResourceType.BreastPhysics: return "Breast Physics";
                case VpbResourceType.Glute:         return "Glute";
                case VpbResourceType.Plugins:       return "Plugins";
                case VpbResourceType.CUA:           return "Custom Unity Assets";
                case VpbResourceType.Atoms:         return "Scene Atoms";
                case VpbResourceType.General:       return "General";
                default: return t.ToString();
            }
        }

        private static string DescribeImportType(VpbResourceType t)
        {
            switch (t)
            {
                case VpbResourceType.Appearance:    return VPBTranslation.T("gallery.import.type_desc.appearance", "full look \u2014 morphs, skin, hair and clothing from the source person");
                case VpbResourceType.Clothing:      return VPBTranslation.T("gallery.import.type_desc.clothing", "only the clothing items worn by the source person");
                case VpbResourceType.Hair:          return VPBTranslation.T("gallery.import.type_desc.hair", "only the hair items and styling from the source person");
                case VpbResourceType.Pose:          return VPBTranslation.T("gallery.import.type_desc.pose", "only the body pose \u2014 bone rotations and root position");
                case VpbResourceType.Skin:          return VPBTranslation.T("gallery.import.type_desc.skin", "only the skin textures and materials from the source");
                case VpbResourceType.Morphs:        return VPBTranslation.T("gallery.import.type_desc.morphs", "only the morph values \u2014 body and face shape");
                case VpbResourceType.BreastPhysics: return VPBTranslation.T("gallery.import.type_desc.breast", "only the breast physics settings");
                case VpbResourceType.Glute:         return VPBTranslation.T("gallery.import.type_desc.glute", "only the glute physics settings");
                case VpbResourceType.Plugins:       return VPBTranslation.T("gallery.import.type_desc.plugins", "the person plugins loaded in the source scene");
                case VpbResourceType.CUA:           return VPBTranslation.T("gallery.import.type_desc.cua", "Custom Unity Assets \u2014 props attached in the source scene");
                case VpbResourceType.Atoms:         return VPBTranslation.T("gallery.import.type_desc.atoms", "whole atoms copied from the source scene into the current scene");
                case VpbResourceType.General:       return VPBTranslation.T("gallery.import.type_desc.general", "general person settings from the source");
                default: return "";
            }
        }

        private string BuildImportTypeTooltip(VpbResourceType t)
        {
            bool available = IsImportTypeAvailable(t);
            bool selected = importSidebarMultiSelectedTypes.Contains(t);
            if (!available)
            {
                if (selected)
                {
                    return DisplayNameForType(t) + ": " + DescribeImportType(t) + "  \u2014  "
                        + VPBTranslation.T("gallery.import.type_tip.paused",
                            "0 on this source — kept selected, skipped on Apply (click to clear)");
                }
                return DisplayNameForType(t) + ": " + DescribeImportType(t) + "  \u2014  "
                    + VPBTranslation.T("gallery.import.type_tip.unavailable",
                        "0 on this source — nothing to import");
            }
            string action = selected
                ? VPBTranslation.T("gallery.import.type_tip.on", "selected \u2014 click to remove from import")
                : VPBTranslation.T("gallery.import.type_tip.off", "click to add to import");
            return DisplayNameForType(t) + ": " + DescribeImportType(t) + "  \u2014  " + action;
        }

        private static string ImportChecklistRowTooltip(Text label)
        {
            if (label == null) return null;
            string s = label.text;
            if (string.IsNullOrEmpty(s)) return null;
            if (s.Length >= 4 && (s.StartsWith("[x] ", StringComparison.Ordinal) || s.StartsWith("[ ] ", StringComparison.Ordinal)))
                s = s.Substring(4);
            return s + "  \u2014  " + VPBTranslation.T("gallery.import.pick_row_tip", "click to include/exclude from import");
        }

        private string ImportAtomRowTooltip(Text label, bool isSource)
        {
            if (label == null) return null;
            string s = label.text;
            if (string.IsNullOrEmpty(s)) return null;
            if (isSource)
                return VPBTranslation.T("gallery.import.source_row_tip", "Source") + ": " + s
                    + "  \u2014  " + VPBTranslation.T("gallery.import.source_row_tip2", "click to import from this atom");
            if (s == "<New Person Atom>")
                return VPBTranslation.T("gallery.import.new_person_tip", "create a new Person atom and import onto it");
            return VPBTranslation.T("gallery.import.target_row_tip", "Target") + ": " + s
                + "  \u2014  " + VPBTranslation.T("gallery.import.target_row_tip2", "click to import onto this atom");
        }

        private GameObject AddOptionToggle(Transform parent, string label, System.Func<bool> get, System.Action<bool> set, Color? labelColor, string tooltip = null)
        {
            GameObject row = new GameObject("Toggle_" + label);
            row.transform.SetParent(parent, false);

            // Lock min+preferred so [ ]/[x] text swap cannot change CSF/VLG row height.
            LayoutElement le = UI.AddLE(row, minHeight: ImportSidebarBaseRowHeight, preferredHeight: ImportSidebarBaseRowHeight, flexibleWidth: 1f);

            Image bg = AddImportSidebarRoundedBg(row, get() ? ImportSidebarSelectedAccent : ColorInactiveRow);

            Button btn = row.AddComponent<Button>();
            btn.targetGraphic = bg;
            UI.NeutralizeSelectableColorTint(btn);
            UI.EnsureFloatChromeHoverBorder(row, inward: true);
            UI.SetControlSelectedRim(row, get());

            Color tc = labelColor ?? UI.PopupText;
            Text t = AddSimpleLabelText(row.transform, "", ImportSidebarBaseFontSize, tc);
            t.text = (get() ? "[x] " : "[ ] ") + label;

            btn.onClick.AddListener(() =>
            {
                bool nv = !get();
                set(nv);
                t.text = (nv ? "[x] " : "[ ] ") + label;
                ApplyImportSidebarSelectableChrome(row, nv, nv ? ImportSidebarSelectedAccent : ColorInactiveRow);
                SaveImportSidebarPrefs();
            });

            importSidebarOptionToggleRefreshers.Add(() =>
            {
                bool on = get();
                if (t != null) t.text = (on ? "[x] " : "[ ] ") + label;
                ApplyImportSidebarSelectableChrome(row, on, on ? ImportSidebarSelectedAccent : ColorInactiveRow);
            });

            if (!string.IsNullOrEmpty(tooltip)) AddTooltipPlain(row, tooltip);

            LayoutElement leCaptured = le;
            Text tCaptured = t;
            innerPaneScaleActions.Add(s => {
                if (leCaptured != null)
                {
                    float h = ImportSidebarBaseRowHeight * s;
                    leCaptured.minHeight = h;
                    leCaptured.preferredHeight = h;
                }
                ApplyScaledFont(tCaptured, ImportSidebarBaseFontSize, s);
            });
            return row;
        }

        private Text AddSimpleLabelText(Transform parent, string label, int size, Color color)
        {
            Text t = UI.CreateLabel(parent.gameObject, label, size, color, TextAnchor.MiddleLeft, raycastTarget: false, name: "Label");
            RectTransform rt = t.GetComponent<RectTransform>();

            RectTransform rtCaptured = rt;
            Text tCaptured = t;
            int sizeCaptured = size;
            innerPaneScaleActions.Add(s =>
            {
                ApplyImportSidebarLabelInsets(rtCaptured, s);
                ApplyScaledFont(tCaptured, sizeCaptured, s);
            });
            ApplyImportSidebarLabelInsets(rt, ChromeScale);
            ApplyScaledFont(t, sizeCaptured, ChromeScale);
            return t;
        }

        private void BuildImportSidebarPluginChecklist(Transform parent)
        {
            importSidebarPluginBulkRow = BuildImportSidebarSelectClearBulkRow(
                parent, "PluginBulkRow",
                VPBTranslation.T("gallery.import.select_all_plugins", "Select All"),
                "gallery.import.select_all_plugins_tip", "Import every plugin in the source", ImportSidebarSelectAllPlugins,
                VPBTranslation.T("gallery.import.clear_all_plugins", "Clear All"),
                "gallery.import.clear_all_plugins_tip", "Exclude every plugin from import", ImportSidebarClearAllPlugins);

            // ContentSizeFitter collapses flexible-only height, so live row count must reserve scroll space.
            importSidebarPluginChecklistRoot = UI.CreateVScrollableContent(
                parent.gameObject, new Color(0f, 0f, 0f, 0f), AnchorPresets.stretchAll,
                0f, 0f, Vector2.zero, scrollBarWidth: 12f, spacing: UI.GapHair(), addBottomFlexSpacer: false);
            LayoutElement scrollLe = UI.AddLE(importSidebarPluginChecklistRoot, flexibleWidth: 1f);
            importSidebarPluginChecklistLe = scrollLe;
            innerPaneScaleActions.Add(s => UpdatePluginChecklistHeight());

            Transform content = importSidebarPluginChecklistRoot.GetComponent<ScrollRect>().content.transform;
            AddImportSidebarChecklistCaption(content, "Plugins in source (check to import)");

            for (int i = 0; i < ImportSidebarMaxPluginRows; i++)
            {
                GameObject row = CreateImportSidebarChecklistRow(content, "PluginRow_", i);
                importSidebarPluginRowPool.Add(row);
                row.SetActive(false);
            }
            importSidebarPluginChecklistRoot.SetActive(false);
        }

        // Pick mode starts empty because mirroring import-all would make opt-in selection ineffective.
        private void RefreshPluginChecklist()
        {
            bool show = importSidebarMultiSelectedTypes.Contains(VpbResourceType.Plugins) && importSidebarPickPlugins;
            if (importSidebarPluginChecklistRoot != null) importSidebarPluginChecklistRoot.SetActive(show);
            if (importSidebarPluginBulkRow != null) importSidebarPluginBulkRow.SetActive(show);
            if (!show || importSidebarPluginRowPool.Count == 0) return;

            importSidebarPluginEntries = BuildSourcePluginEntries();

            string sig = (importSidebarSourceScene != null ? importSidebarSourceScene.Uid : "") + "|" + (importSidebarSourceAtomId ?? "");
            if (sig != importSidebarPluginSelectionSig)
            {
                importSidebarSelectedPluginKeys.Clear();
                importSidebarPluginSelectionSig = sig;
            }

            UpdatePluginChecklistHeight();
            RenderPluginChecklistRows();
        }

        // ContentSizeFitter collapses flexible-only height, so live row count must reserve scroll space.
        private void UpdatePluginChecklistHeight()
        {
            if (importSidebarPluginChecklistLe == null) return;
            int visibleRows = Mathf.Min(importSidebarPluginEntries.Count, ImportSidebarVisiblePluginRows);
            float s = ChromeScale;
            importSidebarPluginChecklistLe.preferredHeight = (visibleRows + 1) * (ImportSidebarBaseRowHeight + 2f) * s;
        }

        private void RenderPluginChecklistRows()
        {
            for (int i = 0; i < importSidebarPluginRowPool.Count; i++)
            {
                GameObject row = importSidebarPluginRowPool[i];
                if (i < importSidebarPluginEntries.Count) { ConfigurePluginRow(row, importSidebarPluginEntries[i]); row.SetActive(true); }
                else row.SetActive(false);
            }
        }

        private void ConfigurePluginRow(GameObject row, ImportPluginEntry e)
        {
            bool selected = importSidebarSelectedPluginKeys.Contains(e.Key);
            string num = e.Key.StartsWith("plugin#", StringComparison.Ordinal) ? e.Key.Substring(7) : e.Key;
            string text = (selected ? "[x] #" : "[ ] #") + num + "  " + e.Name;
            if (!string.IsNullOrEmpty(e.Label)) text += " (" + e.Label + ")";

            Text t = row.GetComponentInChildren<Text>();
            if (t != null) t.text = text;
            ApplyImportSidebarSelectableChrome(row, selected, selected ? ImportSidebarSelectedAccent : ColorInactiveRow);

            Button btn = row.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick.RemoveAllListeners();
                string key = e.Key;
                btn.onClick.AddListener(() => TogglePluginSelected(key));
            }
        }

        private void TogglePluginSelected(string key)
        {
            if (importSidebarSelectedPluginKeys.Contains(key)) importSidebarSelectedPluginKeys.Remove(key);
            else importSidebarSelectedPluginKeys.Add(key);
            RenderPluginChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void ImportSidebarSelectAllPlugins()
        {
            importSidebarSelectedPluginKeys.Clear();
            foreach (ImportPluginEntry e in importSidebarPluginEntries) importSidebarSelectedPluginKeys.Add(e.Key);
            RenderPluginChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void ImportSidebarClearAllPlugins()
        {
            importSidebarSelectedPluginKeys.Clear();
            RenderPluginChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void BuildImportSidebarCUAChecklist(Transform parent, ImportCUAChecklistHandles ui)
        {
            ui.BulkRow = BuildImportSidebarSelectClearBulkRow(
                parent, "CUABulkRow",
                VPBTranslation.T("gallery.import.select_all_cuas", "Select All"),
                "gallery.import.select_all_cuas_tip", "Import every CUA in the source", ImportSidebarSelectAllCUAs,
                VPBTranslation.T("gallery.import.clear_all_cuas", "Clear All"),
                "gallery.import.clear_all_cuas_tip", "Exclude every CUA from import", ImportSidebarClearAllCUAs);

            ui.ChecklistRoot = UI.CreateVScrollableContent(
                parent.gameObject, new Color(0f, 0f, 0f, 0f), AnchorPresets.stretchAll,
                0f, 0f, Vector2.zero, scrollBarWidth: 12f, spacing: UI.GapHair(), addBottomFlexSpacer: false);
            LayoutElement scrollLe = UI.AddLE(ui.ChecklistRoot, flexibleWidth: 1f);
            ui.ChecklistLe = scrollLe;
            innerPaneScaleActions.Add(s => UpdateCUAChecklistHeights());

            Transform content = ui.ChecklistRoot.GetComponent<ScrollRect>().content.transform;
            AddImportSidebarChecklistCaption(content, "CUAs in source (check to import)");

            for (int i = 0; i < ImportSidebarMaxCUARows; i++)
            {
                GameObject row = CreateImportSidebarChecklistRow(content, "CUARow_", i);
                ui.RowPool.Add(row);
                row.SetActive(false);
            }
            ui.ChecklistRoot.SetActive(false);
        }

        private GameObject CreateImportSidebarChecklistRow(Transform parent, string namePrefix, int index)
        {
            GameObject row = new GameObject(namePrefix + index);
            row.transform.SetParent(parent, false);

            bool sceneAtomRow = !string.IsNullOrEmpty(namePrefix)
                && namePrefix.StartsWith("SceneAtomRow_", StringComparison.Ordinal);
            float rowH = sceneAtomRow
                ? ImportSidebarBaseRowHeight * ImportSidebarSceneAtomRowHeightMul
                : ImportSidebarBaseRowHeight;
            LayoutElement le = UI.AddLE(row, preferredHeight: rowH, flexibleWidth: 1f);

            Image bg = AddImportSidebarRoundedBg(row, ColorInactiveRow);

            Button btn = row.AddComponent<Button>();
            btn.targetGraphic = bg;
            UI.NeutralizeSelectableColorTint(btn);
            UI.EnsureFloatChromeHoverBorder(row, inward: true);

            Text label = CreateImportSidebarLabel(row.transform, "", ImportSidebarBaseFontSize);
            if (sceneAtomRow) ConfigureSceneAtomChecklistLabel(label);
            else ConfigureImportSidebarChecklistLabel(label);
            Text tipLabel = label;
            AddDynamicTooltip(row, () => ImportChecklistRowTooltip(tipLabel));

            LayoutElement leCaptured = le;
            Text txtCaptured = label;
            float rowHCaptured = rowH;
            innerPaneScaleActions.Add(s => {
                if (leCaptured != null) leCaptured.preferredHeight = rowHCaptured * s;
                ApplyScaledFont(txtCaptured, ImportSidebarBaseFontSize, s);
            });
            return row;
        }

        private void RefreshCUAChecklist()
        {
            bool showAppearance = importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance)
                && importSidebarImportLinkedCUAs && importSidebarPickCUAs;
            bool showCuaOnly = importSidebarMultiSelectedTypes.Contains(VpbResourceType.CUA)
                && importSidebarPickCUAs;
            bool needEntries = showAppearance || showCuaOnly;

            SetCUAChecklistVisible(importSidebarAppearanceCUAUi, showAppearance);
            SetCUAChecklistVisible(importSidebarCuaOnlyCUAUi, showCuaOnly);

            if (!needEntries) return;

            importSidebarCUAEntries = BuildSourceCUAEntries();

            string sig = (importSidebarSourceScene != null ? importSidebarSourceScene.Uid : "") + "|" + (importSidebarSourceAtomId ?? "");
            if (sig != importSidebarCUASelectionSig)
            {
                importSidebarSelectedCUAKeys.Clear();
                importSidebarCUASelectionSig = sig;
            }

            UpdateCUAChecklistHeights();
            RenderCUAChecklistRows();
        }

        private static void SetCUAChecklistVisible(ImportCUAChecklistHandles ui, bool show)
        {
            if (ui.ChecklistRoot != null) ui.ChecklistRoot.SetActive(show);
            if (ui.BulkRow != null) ui.BulkRow.SetActive(show);
        }

        private void UpdateCUAChecklistHeights()
        {
            UpdateCUAChecklistHeight(importSidebarAppearanceCUAUi);
            UpdateCUAChecklistHeight(importSidebarCuaOnlyCUAUi);
        }

        private void UpdateCUAChecklistHeight(ImportCUAChecklistHandles ui)
        {
            if (ui.ChecklistLe == null) return;
            int visibleRows = Mathf.Min(importSidebarCUAEntries.Count, ImportSidebarVisibleCUARows);
            float s = ChromeScale;
            ui.ChecklistLe.preferredHeight = (visibleRows + 1) * (ImportSidebarBaseRowHeight + 2f) * s;
        }

        private void RenderCUAChecklistRows()
        {
            RenderCUAChecklistRows(importSidebarAppearanceCUAUi);
            RenderCUAChecklistRows(importSidebarCuaOnlyCUAUi);
        }

        private void RenderCUAChecklistRows(ImportCUAChecklistHandles ui)
        {
            for (int i = 0; i < ui.RowPool.Count; i++)
            {
                GameObject row = ui.RowPool[i];
                if (i < importSidebarCUAEntries.Count) { ConfigureCUARow(row, importSidebarCUAEntries[i]); row.SetActive(true); }
                else row.SetActive(false);
            }
        }

        private void ConfigureCUARow(GameObject row, ImportCUAEntry e)
        {
            bool selected = importSidebarSelectedCUAKeys.Contains(e.Id);
            string text = (selected ? "[x] " : "[ ] ") + e.Id;
            if (e.LinksToPerson) text += "  (on person)";

            Text t = row.GetComponentInChildren<Text>();
            if (t != null) t.text = text;
            ApplyImportSidebarSelectableChrome(row, selected, selected ? ImportSidebarSelectedAccent : ColorInactiveRow);

            Button btn = row.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick.RemoveAllListeners();
                string id = e.Id;
                btn.onClick.AddListener(() => ToggleCUASelected(id));
            }
        }

        private void ToggleCUASelected(string id)
        {
            if (importSidebarSelectedCUAKeys.Contains(id)) importSidebarSelectedCUAKeys.Remove(id);
            else importSidebarSelectedCUAKeys.Add(id);
            RenderCUAChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void ImportSidebarSelectAllCUAs()
        {
            importSidebarSelectedCUAKeys.Clear();
            foreach (ImportCUAEntry e in importSidebarCUAEntries) importSidebarSelectedCUAKeys.Add(e.Id);
            RenderCUAChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void ImportSidebarClearAllCUAs()
        {
            importSidebarSelectedCUAKeys.Clear();
            RenderCUAChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void BuildImportSidebarSceneAtomSearchRow(Transform parent)
        {
            importSidebarSceneAtomSearchRow = new GameObject("SceneAtomSearchRow");
            importSidebarSceneAtomSearchRow.transform.SetParent(parent, false);
            LayoutElement searchLe = UI.AddLE(importSidebarSceneAtomSearchRow, preferredHeight: ImportSidebarBaseRowHeight * 1.05f, flexibleWidth: 1f);

            importSidebarSceneAtomSearchInput = CreateSearchInput(
                importSidebarSceneAtomSearchRow, ImportSidebarBaseWidth,
                OnImportSidebarSceneAtomSearchChanged,
                () => SetImportSidebarSceneAtomSearch(string.Empty));
            RectTransform searchRt = importSidebarSceneAtomSearchInput.GetComponent<RectTransform>();
            searchRt.anchorMin = Vector2.zero;
            searchRt.anchorMax = Vector2.one;
            searchRt.pivot = new Vector2(0.5f, 0.5f);
            searchRt.offsetMin = Vector2.zero;
            searchRt.offsetMax = Vector2.zero;
            LayoutElement inputLe = importSidebarSceneAtomSearchInput.gameObject.GetComponent<LayoutElement>();
            if (inputLe == null) inputLe = importSidebarSceneAtomSearchInput.gameObject.AddComponent<LayoutElement>();
            inputLe.flexibleWidth = 1f;
            inputLe.preferredHeight = ImportSidebarBaseRowHeight;

            LayoutElement searchLeC = searchLe;
            innerPaneScaleActions.Add(s => {
                if (searchLeC != null) searchLeC.preferredHeight = ImportSidebarBaseRowHeight * 1.05f * s;
                if (importSidebarSceneAtomSearchInput != null)
                    RescaleSearchInput(importSidebarSceneAtomSearchInput, s);
            });
            importSidebarSceneAtomSearchRow.SetActive(false);
        }

        private void OnImportSidebarSceneAtomSearchChanged(string value)
        {
            importSidebarSceneAtomSearchFilter = value ?? string.Empty;
            RefreshSceneAtomChecklistFilteredOnly();
        }

        private void SetImportSidebarSceneAtomSearch(string value)
        {
            importSidebarSceneAtomSearchFilter = value ?? string.Empty;
            if (importSidebarSceneAtomSearchInput != null)
                importSidebarSceneAtomSearchInput.text = importSidebarSceneAtomSearchFilter;
            RefreshSceneAtomChecklistFilteredOnly();
        }

        private void RefreshSceneAtomChecklistFilteredOnly()
        {
            if (!importSidebarMultiSelectedTypes.Contains(VpbResourceType.Atoms)) return;
            ApplySceneAtomSearchFilter();
            UpdateSceneAtomChecklistHeight();
            RenderSceneAtomChecklistRows();
            RefreshSceneAtomEmptyHint();
            RefreshApplyButtonEnabled();
            RebuildImportSidebarContent();
        }

        private void ApplySceneAtomSearchFilter()
        {
            importSidebarSceneAtomFilteredEntries.Clear();
            string needle = (importSidebarSceneAtomSearchFilter ?? string.Empty).Trim();
            bool hasNeedle = needle.Length > 0;

            foreach (ImportSceneAtomEntry e in importSidebarSceneAtomEntries)
            {
                if (hasNeedle)
                {
                    if (e.Id.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0
                        && e.Type.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                importSidebarSceneAtomFilteredEntries.Add(e);
            }
        }

        private void RefreshSceneAtomEmptyHint()
        {
            if (importSidebarSceneAtomEmptyHintRow == null) return;
            bool showPicker = importSidebarMultiSelectedTypes.Contains(VpbResourceType.Atoms)
                && importSidebarPickSceneAtoms;
            if (!showPicker)
            {
                importSidebarSceneAtomEmptyHintRow.SetActive(false);
                return;
            }
            bool empty = importSidebarSceneAtomFilteredEntries.Count == 0;
            importSidebarSceneAtomEmptyHintRow.SetActive(empty);
            if (empty && importSidebarSceneAtomEmptyHint != null)
            {
                importSidebarSceneAtomEmptyHint.text = importSidebarSceneAtomEntries.Count == 0
                    ? "No importable atoms in this scene."
                    : "No atoms match the current search.";
            }
        }

        private void BuildImportSidebarSceneAtomChecklist(Transform parent)
        {
            importSidebarSceneAtomUi.BulkRow = BuildImportSidebarSelectClearBulkRow(
                parent, "SceneAtomBulkRow",
                VPBTranslation.T("gallery.import.select_all_atoms", "Select All"),
                "gallery.import.select_all_atoms_tip", "Select every importable atom in the source scene", ImportSidebarSelectAllSceneAtoms,
                VPBTranslation.T("gallery.import.clear_all_atoms", "Clear All"),
                "gallery.import.clear_all_atoms_tip", "Deselect every atom", ImportSidebarClearAllSceneAtoms);

            importSidebarSceneAtomUi.ChecklistRoot = UI.CreateVScrollableContent(
                parent.gameObject, new Color(0f, 0f, 0f, 0f), AnchorPresets.stretchAll,
                0f, 0f, Vector2.zero, scrollBarWidth: 12f, spacing: UI.GapHair(), addBottomFlexSpacer: false);
            LayoutElement scrollLe = UI.AddLE(importSidebarSceneAtomUi.ChecklistRoot, flexibleWidth: 1f);
            importSidebarSceneAtomUi.ChecklistLe = scrollLe;
            innerPaneScaleActions.Add(s => UpdateSceneAtomChecklistHeight());

            Transform content = importSidebarSceneAtomUi.ChecklistRoot.GetComponent<ScrollRect>().content.transform;
            AddImportSidebarChecklistCaption(content, "Atoms in source scene (check to import)");

            for (int i = 0; i < ImportSidebarSceneAtomRowPoolInitial; i++)
            {
                GameObject row = CreateImportSidebarChecklistRow(content, "SceneAtomRow_", i);
                importSidebarSceneAtomUi.RowPool.Add(row);
                row.SetActive(false);
            }

            GameObject emptyGO = new GameObject("SceneAtomEmptyHint");
            emptyGO.transform.SetParent(parent, false);
            importSidebarSceneAtomEmptyHintRow = emptyGO;
            LayoutElement emptyLe = UI.AddLE(emptyGO, preferredHeight: ImportSidebarBaseRowHeight * 1.2f, flexibleWidth: 1f);
            importSidebarSceneAtomEmptyHint = AddSimpleLabelText(
                emptyGO.transform,
                "No importable atoms in this scene.",
                ImportSidebarBaseFontSize,
                GalleryUiColorTokens.TextDim);
            importSidebarSceneAtomEmptyHint.fontStyle = FontStyle.Italic;
            importSidebarSceneAtomEmptyHint.alignment = TextAnchor.MiddleCenter;
            emptyGO.SetActive(false);

            importSidebarSceneAtomUi.ChecklistRoot.SetActive(false);
        }

        private static float SceneAtomChecklistRowHeight(float s)
        {
            if (s <= 0f) s = 1f;
            return ImportSidebarBaseRowHeight * ImportSidebarSceneAtomRowHeightMul * s;
        }

        private void ApplySceneAtomRowScale(GameObject row, float s)
        {
            if (row == null) return;
            LayoutElement le = row.GetComponent<LayoutElement>();
            if (le != null) le.preferredHeight = SceneAtomChecklistRowHeight(s);
            Text t = row.GetComponentInChildren<Text>();
            ApplyScaledFont(t, ImportSidebarBaseFontSize, s);
        }

        private void RefreshSceneAtomChecklist()
        {
            bool typeSelected = importSidebarMultiSelectedTypes.Contains(VpbResourceType.Atoms);
            bool showPicker = typeSelected && importSidebarPickSceneAtoms;

            if (importSidebarSceneAtomSearchRow != null)
                importSidebarSceneAtomSearchRow.SetActive(showPicker);
            SetCUAChecklistVisible(importSidebarSceneAtomUi, showPicker);

            // Build only when picker is shown, avoiding a scene parse when gated off.
            if (!showPicker) return;

            importSidebarSceneAtomEntries = BuildSourceSceneAtomEntries();

            string sig = (importSidebarSourceScene != null ? importSidebarSourceScene.Uid : "") + "|" + (importSidebarSourceAtomId ?? "");
            if (sig != importSidebarSceneAtomSelectionSig)
            {
                importSidebarSelectedSceneAtomKeys.Clear();
                importSidebarSceneAtomSelectionSig = sig;
                importSidebarSceneAtomSearchFilter = string.Empty;
                if (importSidebarSceneAtomSearchInput != null)
                    importSidebarSceneAtomSearchInput.text = string.Empty;
            }

            ApplySceneAtomSearchFilter();
            UpdateSceneAtomChecklistHeight();
            RenderSceneAtomChecklistRows();
            RefreshSceneAtomEmptyHint();
        }

        private void UpdateSceneAtomChecklistHeight()
        {
            if (importSidebarSceneAtomUi.ChecklistLe == null) return;
            int filteredCount = importSidebarSceneAtomFilteredEntries.Count;
            int visibleRows = Mathf.Clamp(filteredCount, 1, ImportSidebarVisibleSceneAtomRows);
            float s = ChromeScale;
            importSidebarSceneAtomUi.ChecklistLe.preferredHeight = (visibleRows + 1) * (SceneAtomChecklistRowHeight(1f) + 2f) * s;
        }

        private void EnsureSceneAtomRowPool(int needed)
        {
            if (needed <= 0 || importSidebarSceneAtomUi.ChecklistRoot == null) return;
            int cap = Mathf.Min(needed, ImportSidebarMaxSceneAtomRows);
            ScrollRect sr = importSidebarSceneAtomUi.ChecklistRoot.GetComponent<ScrollRect>();
            Transform content = sr != null && sr.content != null ? sr.content.transform : null;
            if (content == null) return;
            while (importSidebarSceneAtomUi.RowPool.Count < cap)
            {
                int i = importSidebarSceneAtomUi.RowPool.Count;
                GameObject row = CreateImportSidebarChecklistRow(content, "SceneAtomRow_", i);
                importSidebarSceneAtomUi.RowPool.Add(row);
                ApplySceneAtomRowScale(row, ChromeScale);
                row.SetActive(false);
            }
        }

        private void RenderSceneAtomChecklistRows()
        {
            int filteredCount = importSidebarSceneAtomFilteredEntries.Count;
            int renderCount = Mathf.Min(filteredCount, ImportSidebarMaxSceneAtomRows);
            EnsureSceneAtomRowPool(renderCount);

            for (int i = 0; i < importSidebarSceneAtomUi.RowPool.Count; i++)
            {
                GameObject row = importSidebarSceneAtomUi.RowPool[i];
                if (i < renderCount)
                {
                    ImportSceneAtomEntry e = importSidebarSceneAtomFilteredEntries[i];
                    ConfigureSceneAtomRow(row, e,
                        i == renderCount - 1 && filteredCount > renderCount
                            ? filteredCount - renderCount : 0);
                    row.SetActive(true);
                }
                else row.SetActive(false);
            }
        }

        private static void SplitSceneAtomUid(string id, out string leaf, out string parent)
        {
            parent = null;
            if (string.IsNullOrEmpty(id))
            {
                leaf = "?";
                return;
            }
            int lastSlash = id.LastIndexOf('/');
            if (lastSlash <= 0 || lastSlash + 1 >= id.Length)
            {
                leaf = id;
                return;
            }
            parent = id.Substring(0, lastSlash);
            leaf = id.Substring(lastSlash + 1);
        }

        private static string FormatSceneAtomLeaf(string id)
        {
            string leaf;
            string parent;
            SplitSceneAtomUid(id, out leaf, out parent);
            return leaf;
        }

        private static string FormatSceneAtomRowLabel(ImportSceneAtomEntry e, bool selected, int moreHidden)
        {
            string leaf;
            string parent;
            SplitSceneAtomUid(e.Id, out leaf, out parent);

            string mark = selected ? "[x] " : "[ ] ";
            string line1 = mark + leaf;
            if (!string.IsNullOrEmpty(e.Type) && !string.Equals(e.Type, e.Id, StringComparison.Ordinal)
                && !string.Equals(e.Type, leaf, StringComparison.Ordinal))
                line1 += "  " + e.Type;
            if (e.LinksToPerson) line1 += "  (on person)";
            if (e.UidCollision) line1 += "  (exists)";
            int parented = e.SubSceneDescendantIds != null ? e.SubSceneDescendantIds.Length : 0;
            if (parented > 0) line1 += "  (" + parented + " parented)";
            if (moreHidden > 0) line1 += "  (+" + moreHidden + " more — narrow search)";

            if (string.IsNullOrEmpty(parent)) return line1;
            return line1 + "\n\u2039 " + parent;
        }

        private void ConfigureSceneAtomRow(GameObject row, ImportSceneAtomEntry e, int moreHidden)
        {
            bool selected = importSidebarSelectedSceneAtomKeys.Contains(e.Id);
            string text = FormatSceneAtomRowLabel(e, selected, moreHidden);

            Text t = row.GetComponentInChildren<Text>();
            if (t != null)
            {
                t.text = text;
                ConfigureSceneAtomChecklistLabel(t);
            }
            ApplySceneAtomRowScale(row, ChromeScale);
            ApplyImportSidebarSelectableChrome(row, selected, selected ? ImportSidebarSelectedAccent : ColorInactiveRow);

            Button btn = row.GetComponent<Button>();
            string id = e.Id;
            int parented = e.SubSceneDescendantIds != null ? e.SubSceneDescendantIds.Length : 0;
            if (btn != null)
            {
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(() => ToggleSceneAtomSelected(id));
            }
            AddDynamicTooltip(row, () => ImportSceneAtomRowTooltip(id, parented));
        }

        private static void ConfigureSceneAtomChecklistLabel(Text t)
        {
            if (t == null) return;
            t.supportRichText = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.alignment = TextAnchor.MiddleLeft;
        }

        private static string ImportSceneAtomRowTooltip(string id, int parentedCount)
        {
            string full = string.IsNullOrEmpty(id) ? "?" : id;
            if (parentedCount > 0)
            {
                return full + "  \u2014  " + string.Format(
                    VPBTranslation.T(
                        "gallery.import.subscene_row_tip",
                        "check to import this SubScene and its {0} parented atom(s); check a child to import only that atom"),
                    parentedCount);
            }
            return full + "  \u2014  " + VPBTranslation.T(
                "gallery.import.pick_row_tip", "click to include/exclude from import");
        }

        private ImportSceneAtomEntry FindImportSceneAtomEntry(string id)
        {
            if (string.IsNullOrEmpty(id) || importSidebarSceneAtomEntries == null) return null;
            for (int i = 0; i < importSidebarSceneAtomEntries.Count; i++)
            {
                ImportSceneAtomEntry e = importSidebarSceneAtomEntries[i];
                if (e != null && string.Equals(e.Id, id, StringComparison.Ordinal))
                    return e;
            }
            return null;
        }

        private void ToggleSceneAtomSelected(string id)
        {
            if (importSidebarSelectedSceneAtomKeys.Contains(id))
            {
                // Row-only uncheck: Select All then drop SubScene container keeps children.
                importSidebarSelectedSceneAtomKeys.Remove(id);
            }
            else
            {
                importSidebarSelectedSceneAtomKeys.Add(id);
                ImportSceneAtomEntry e = FindImportSceneAtomEntry(id);
                string[] kids = e != null ? e.SubSceneDescendantIds : null;
                int added = 0;
                if (kids != null)
                {
                    for (int i = 0; i < kids.Length; i++)
                    {
                        if (string.IsNullOrEmpty(kids[i])) continue;
                        if (importSidebarSelectedSceneAtomKeys.Add(kids[i]))
                            added++;
                    }
                }
                if (added > 0)
                {
                    try
                    {
                        ShowTemporaryStatus(string.Format(
                            VPBTranslation.T(
                                "gallery.import.subscene_cascade",
                                "SubScene {0}: also selected {1} parented atom(s). Uncheck a child to drop just that atom."),
                            FormatSceneAtomLeaf(id), added), 2.5f);
                    }
                    catch { }
                }
            }
            RenderSceneAtomChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void ImportSidebarSelectAllSceneAtoms()
        {
            importSidebarSelectedSceneAtomKeys.Clear();
            foreach (ImportSceneAtomEntry e in importSidebarSceneAtomEntries)
                importSidebarSelectedSceneAtomKeys.Add(e.Id);
            RenderSceneAtomChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private void ImportSidebarClearAllSceneAtoms()
        {
            importSidebarSelectedSceneAtomKeys.Clear();
            RenderSceneAtomChecklistRows();
            RefreshApplyButtonEnabled();
        }

        private List<ImportSceneAtomEntry> BuildSourceSceneAtomEntries()
        {
            var result = new List<ImportSceneAtomEntry>();
            JSONClass scene = EnsureLoadedSceneJSON();
            if (scene == null) return result;
            foreach (SceneAtomImporter.SceneAtomEntry e in SceneAtomImporter.EnumerateSceneAtoms(scene, importSidebarSourceAtomId))
            {
                result.Add(new ImportSceneAtomEntry
                {
                    Id = e.Id,
                    Type = e.Type,
                    LinksToPerson = e.LinksToPerson,
                    UidCollision = e.UidCollision,
                    SubSceneDescendantIds = e.SubSceneDescendantIds
                });
            }
            return result;
        }

        private List<ImportCUAEntry> BuildSourceCUAEntries()
        {
            var result = new List<ImportCUAEntry>();
            JSONClass scene = EnsureLoadedSceneJSON();
            if (scene == null) return result;
            foreach (VPB.src.util.CUAAtomImporter.CuaEntry ce
                     in VPB.src.util.CUAAtomImporter.EnumerateSceneCUAs(scene, importSidebarSourceAtomId))
                result.Add(new ImportCUAEntry { Id = ce.Id, LinksToPerson = ce.LinksToPerson });
            return result;
        }

        private JSONClass EnsureLoadedSceneJSON()
        {
            if (!ImportSidebarHasSceneSource) return null;
            if (importSidebarLoadedSceneJSON != null) return importSidebarLoadedSceneJSON;
            if (importSidebarSourceScene == null) return null;
            if (!importSidebarSceneJsonLoading)
                BeginImportSceneJsonLoad(importSidebarSourceScene, writePersonCache: false);
            return importSidebarLoadedSceneJSON;
        }

        private JSONClass EnsureLoadedSceneJSONSync()
        {
            if (!ImportSidebarHasSceneSource) return null;
            if (importSidebarLoadedSceneJSON != null) return importSidebarLoadedSceneJSON;
            if (importSidebarSourceScene == null) return null;
            try
            {
                using (FileEntryStreamReader r = ImportSidebarApplySource.OpenStreamReader())
                {
                    JSONNode parsed = JSON.Parse(r.ReadToEnd());
                    importSidebarLoadedSceneJSON = parsed != null ? parsed.AsObject : null;
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB import] EnsureLoadedSceneJSONSync failed for " + importSidebarSourceScene.Uid + ": " + ex.Message);
            }
            return importSidebarLoadedSceneJSON;
        }

        private List<ImportPluginEntry> BuildSourcePluginEntries()
        {
            var result = new List<ImportPluginEntry>();
            if (importSidebarSourceScene == null && importSidebarLoadedSceneJSON == null) return result;
            JSONClass preset = GetImportSidebarPresetView();
            JSONArray storables = (preset != null && preset["storables"] != null) ? preset["storables"].AsArray : null;
            if (storables == null) return result;

            JSONClass pluginsDict = null;
            var labels = new Dictionary<string, string>();
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s == null) continue;
                string id = s["id"] != null ? s["id"].Value : "";
                if (string.Equals(id, "PluginManager", StringComparison.Ordinal))
                {
                    pluginsDict = s["plugins"] != null ? s["plugins"].AsObject : null;
                }
                else if (id.StartsWith("plugin#", StringComparison.Ordinal))
                {
                    int us = id.IndexOf('_');
                    if (us > 0)
                    {
                        string lbl = s["pluginLabel"] != null ? s["pluginLabel"].Value : "";
                        if (!string.IsNullOrEmpty(lbl)) labels[id.Substring(0, us)] = lbl;
                    }
                }
            }
            if (pluginsDict == null) return result;

            foreach (string key in pluginsDict.Keys)
            {
                string url = pluginsDict[key] != null ? pluginsDict[key].Value : "";
                result.Add(new ImportPluginEntry
                {
                    Key = key,
                    Name = ParsePluginName(url),
                    Label = labels.ContainsKey(key) ? labels[key] : ""
                });
            }
            result.Sort((a, b) => VpbImport.PluginSlotNumber(a.Key).CompareTo(VpbImport.PluginSlotNumber(b.Key)));
            return result;
        }

        private static List<string> AllSourcePluginKeys(JSONClass preset)
        {
            var keys = new List<string>();
            JSONArray storables = (preset != null && preset["storables"] != null) ? preset["storables"].AsArray : null;
            if (storables == null) return keys;
            foreach (JSONNode node in storables)
            {
                JSONClass s = node as JSONClass;
                if (s == null) continue;
                if (s["id"] == null || s["id"].Value != "PluginManager") continue;
                JSONClass plugins = s["plugins"] != null ? s["plugins"].AsObject : null;
                if (plugins != null)
                    foreach (string k in plugins.Keys) keys.Add(k);
                break;
            }
            return keys;
        }


        private static string ParsePluginName(string url)
        {
            if (string.IsNullOrEmpty(url)) return "(plugin)";
            string u = url.Replace('\\', '/');
            int slash = u.LastIndexOf('/');
            string f = slash >= 0 ? u.Substring(slash + 1) : u;
            int dot = f.LastIndexOf('.');
            if (dot > 0) f = f.Substring(0, dot);
            return string.IsNullOrEmpty(f) ? "(plugin)" : f;
        }

        // "only suppress real" is meaningful only while clothing is locked (suppress-clothing ON).
        private void RefreshAppearanceConditionalRows()
        {
            if (importSidebarSceneAppearanceOptions != null)
                importSidebarSceneAppearanceOptions.SetActive(ImportSidebarHasSceneSource);
            if (importSidebarOnlySuppressRealRow != null)
                importSidebarOnlySuppressRealRow.SetActive(importSidebarSuppressClothingLoad);
            if (importSidebarImportCUARow != null)
                importSidebarImportCUARow.SetActive(true);
            if (importSidebarCUARelativeRow != null)
                importSidebarCUARelativeRow.SetActive(importSidebarImportLinkedCUAs);
        }

        private void RefreshImportSidebarOptionToggles()
        {
            foreach (System.Action refresh in importSidebarOptionToggleRefreshers)
            {
                try { if (refresh != null) refresh(); } catch { }
            }
        }

        private void BuildImportSidebarApplyButton(Transform parent)
        {
            GameObject reasonGO = new GameObject("ApplyReason");
            reasonGO.transform.SetParent(parent, false);
            importSidebarApplyReasonRT = reasonGO.AddComponent<RectTransform>();
            importSidebarApplyReasonRT.anchorMin = new Vector2(0f, 0f);
            importSidebarApplyReasonRT.anchorMax = new Vector2(1f, 0f);
            importSidebarApplyReasonRT.pivot = new Vector2(0.5f, 0f);
            importSidebarApplyReasonBg = AddImportSidebarRoundedBg(reasonGO, ImportSidebarApplyReasonBg, raycastTarget: false);
            importSidebarApplyReasonLabel = AddSimpleLabelText(reasonGO.transform, "", ImportSidebarBaseFontSize - 1, ImportSidebarApplyReasonText);
            importSidebarApplyReasonLabel.alignment = TextAnchor.MiddleCenter;
            importSidebarApplyReasonLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            importSidebarApplyReasonLabel.verticalOverflow = VerticalWrapMode.Truncate;
            reasonGO.SetActive(false);

            Text reasonLblC = importSidebarApplyReasonLabel;
            innerPaneScaleActions.Add(s => ApplyScaledFont(reasonLblC, ImportSidebarBaseFontSize - 1, s));

            GameObject btn = new GameObject("Load");
            btn.transform.SetParent(parent, false);

            RectTransform rt = btn.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(0f, ImportSidebarBaseApplyHeight);

            Image bg = AddImportSidebarRoundedBg(btn, ImportSidebarApplyBg);

            Button b = btn.AddComponent<Button>();
            b.targetGraphic = bg;
            b.onClick.AddListener(OnImportSidebarApplyClicked);
            UI.NeutralizeSelectableColorTint(b);
            UI.EnsureFloatChromeHoverBorder(btn, inward: true);

            importSidebarApplyButton = b;
            importSidebarApplyButtonLabel = AddSimpleLabelText(
                btn.transform,
                VPBTranslation.T("gallery.import.apply_btn", "Import to atom"),
                ImportSidebarBaseFontSize,
                UI.PopupText);
            importSidebarApplyButtonLabel.alignment = TextAnchor.MiddleCenter;
            AddDynamicTooltip(btn, () =>
            {
                string block = GetImportSidebarApplyBlockReason();
                if (!string.IsNullOrEmpty(block))
                    return block;
                return VPBTranslation.T("gallery.import.apply_tip",
                    "Import the selected resource types from the source onto the target with the options above.")
                    + " (" + ImportSidebarSelectedTypesSummary() + " \u2192 "
                    + (importSidebarTargetAtom != null ? importSidebarTargetAtom.uid : "\u2014") + ")";
            });

            Text labelCaptured = importSidebarApplyButtonLabel;
            innerPaneScaleActions.Add(s => ApplyScaledFont(labelCaptured, ImportSidebarBaseFontSize, s));
        }

        private void OnImportSidebarMultiSelectClicked()
        {
            importSidebarMultiSelectTypes = !importSidebarMultiSelectTypes;
            if (!importSidebarMultiSelectTypes && importSidebarMultiSelectedTypes.Count > 1)
            {
                importSidebarMultiSelectedTypes.Clear();
                if (IsImportTypeAvailable(importSidebarPresetType))
                    importSidebarMultiSelectedTypes.Add(importSidebarPresetType);
                ApplyImportSidebarTypeSelectionChange();
            }
            RefreshImportSidebarMultiToggleVisual();
            if (importSidebarBuilt) SaveImportSidebarPrefs();
        }

        private void RefreshImportSidebarMultiToggleVisual()
        {
            if (importSidebarMultiToggleLabel != null)
                importSidebarMultiToggleLabel.text = importSidebarMultiSelectTypes
                    ? VPBTranslation.T("gallery.import.accumulate_on", "Accumulate: On")
                    : VPBTranslation.T("gallery.import.accumulate_off", "Accumulate: Off");
            if (importSidebarMultiToggleBg != null)
            {
                importSidebarMultiToggleBg.color = importSidebarMultiSelectTypes
                    ? ImportSidebarMultiToggleBg : ImportSidebarMultiToggleOffBg;
                UI.SetControlSelectedRim(importSidebarMultiToggleBg.gameObject, importSidebarMultiSelectTypes);
            }
        }

        private void OnImportSidebarTypeChosen(VpbResourceType t, bool additive)
        {
            if (importSidebarApplying) return;
            bool available = IsImportTypeAvailable(t);
            bool already = importSidebarMultiSelectedTypes.Contains(t);

            if (!available)
            {
                // Paused chip: click clears intent only (cannot select empty types).
                if (already) importSidebarMultiSelectedTypes.Remove(t);
            }
            else if (additive)
            {
                if (already)
                    importSidebarMultiSelectedTypes.Remove(t);
                else
                    if (ImportSidebarHasSceneSource) importSidebarMultiSelectedTypes.Add(t);
                    else VpbImportSource.Select(importSidebarMultiSelectedTypes, t);
            }
            else
            {
                importSidebarMultiSelectedTypes.Clear();
                VpbImportSource.Select(importSidebarMultiSelectedTypes, t);
            }

            importSidebarPresetType = t;

            SyncImportSidebarOptionPanelsToSelection();
            RefreshTypeRadioButtonColors();
            RefreshPluginChecklist();
            RefreshCUAChecklist();
            RefreshSceneAtomChecklist();
            RefreshApplyButtonEnabled();
            try { RefreshImportSidebarWizardHeader(); } catch { }
            RebuildImportSidebarContent();
            if (importSidebarBuilt) SaveImportSidebarPrefs();
        }

        private void SyncImportSidebarOptionPanelsToSelection()
        {
            RefreshAppearanceConditionalRows();
            foreach (var kv in importSidebarOptionPanels)
            {
                bool show = importSidebarMultiSelectedTypes.Contains(kv.Key) && IsImportTypeAvailable(kv.Key);
                kv.Value.SetActive(show);
            }
        }

        private void RefreshTypeRadioButtonColors()
        {
            foreach (var kv in importSidebarTypeRadioButtons)
            {
                bool available = IsImportTypeAvailable(kv.Key);
                bool active = importSidebarMultiSelectedTypes.Contains(kv.Key);
                bool paused = active && !available;
                kv.Value.SetActive(ImportSidebarHasSceneSource || available);

                Button btn = kv.Value.GetComponent<Button>();
                // Allow deselect of paused chips; block selecting empty types.
                if (btn != null) btn.interactable = available || active;

                Color fill;
                if (paused) fill = ImportSidebarPausedSelectedRow;
                else if (!available) fill = ImportSidebarUnavailableRow;
                else if (active) fill = ImportSidebarSelectedAccent;
                else fill = ColorInactiveRow;
                ApplyImportSidebarSelectableChrome(kv.Value, active, fill);

                Text lbl;
                if (importSidebarTypeRadioLabels.TryGetValue(kv.Key, out lbl) && lbl != null)
                {
                    lbl.text = TypeChipLabel(kv.Key);
                    if (paused) lbl.color = GalleryUiColorTokens.ActiveWarnText;
                    else lbl.color = available ? UI.TextPrimary : ImportSidebarUnavailableText;
                }
            }
            SyncImportSidebarTypeRadioGridWidth(ChromeScale);
        }

        // Chip caption with a count badge for introspectable types ("Plugins (2)"); bare name otherwise.
        private string TypeChipLabel(VpbResourceType t)
        {
            int c;
            if (importSidebarSourceTypeCounts.TryGetValue(t, out c))
                return ShortNameForType(t) + " (" + c + ")";
            return ShortNameForType(t);
        }

        // Selection intent remains paused at zero so temporary source gaps do not silently change user choices.
        private void RefreshSourceTypeAvailability()
        {
            importSidebarSourceTypeCounts.Clear();

            JSONClass scene = ImportSidebarHasSceneSource ? importSidebarLoadedSceneJSON : null;
            if (scene != null)
            {
                int cuaCount = 0;
                foreach (CUAAtomImporter.CuaEntry _ in
                         CUAAtomImporter.EnumerateSceneCUAs(scene, importSidebarSourceAtomId))
                    cuaCount++;
                importSidebarSourceTypeCounts[VpbResourceType.CUA] = cuaCount;

                int atomCount = 0;
                foreach (SceneAtomImporter.SceneAtomEntry _ in
                         SceneAtomImporter.EnumerateSceneAtoms(scene, importSidebarSourceAtomId))
                    atomCount++;
                importSidebarSourceTypeCounts[VpbResourceType.Atoms] = atomCount;
            }

            if (ImportSidebarHasSceneSource) FillPersonDerivedTypeCounts();
            else
            {
                JSONClass preset = GetImportSidebarPresetView();
                if (preset != null)
                    foreach (VpbResourceType type in ImportSidebarTypeOrder)
                        importSidebarSourceTypeCounts[type] = VpbImportSource.Count(preset, type);
            }
            RefreshAppearanceConditionalRows();
            RefreshTypeRadioVisibility();

            _importSidebarPausedScratch.Clear();
            foreach (VpbResourceType t in importSidebarMultiSelectedTypes)
            {
                if (!IsImportTypeAvailable(t))
                    _importSidebarPausedScratch.Add(t);
            }

            if (_importSidebarPausedScratch.Count > 0 && importSidebarBuilt)
            {
                _importSidebarStatusSb.Length = 0;
                for (int i = 0; i < _importSidebarPausedScratch.Count; i++)
                {
                    if (i > 0) _importSidebarStatusSb.Append(", ");
                    _importSidebarStatusSb.Append(ShortNameForType(_importSidebarPausedScratch[i]));
                    _importSidebarStatusSb.Append(" (0)");
                }
                _importSidebarStatusSb.Append(VPBTranslation.T(
                    "gallery.import.type_paused_suffix",
                    " — kept selected, skipped on Apply"));
                try { ShowTemporaryStatus(_importSidebarStatusSb.ToString(), 2.5f); } catch { }
            }

            RefreshTypeRadioButtonColors();
            SyncImportSidebarOptionPanelsToSelection();
            RefreshSceneAtomChecklist();
            RefreshApplyButtonEnabled();
            try { RefreshImportSidebarWizardHeader(); } catch { }
        }

        private void FillPersonDerivedTypeCounts()
        {
            if (string.IsNullOrEmpty(importSidebarSourceAtomId)) return;

            JSONClass preset = GetImportSidebarPresetView();
            JSONArray storables = preset != null ? preset["storables"] as JSONArray : null;

            if (storables == null) return;

            foreach (KeyValuePair<VpbResourceType, int> kv in CountPersonDerivedTypes(storables))
                importSidebarSourceTypeCounts[kv.Key] = kv.Value;
        }

        /// <summary>How many clothing items, hair items, morphs and plugins a source person's storables hold;
        /// a type counted 0 is one the import sidebar greys out (types not counted here are always available).</summary>
        internal static Dictionary<VpbResourceType, int> CountPersonDerivedTypes(JSONArray storables)
        {
            int clothing = 0, hair = 0, morphs = 0, plugins = 0;
            for (int i = 0; storables != null && i < storables.Count; i++)
            {
                JSONClass s = storables[i] as JSONClass;
                if (s == null || s["id"] == null) continue;
                string id = s["id"].Value;
                if (string.Equals(id, "geometry", StringComparison.OrdinalIgnoreCase))
                {
                    clothing = CountEnabledArray(s["clothing"]);
                    hair = CountEnabledArray(s["hair"]);
                    morphs = (s["morphs"] != null && s["morphs"].AsArray != null) ? s["morphs"].AsArray.Count : 0;
                }
                else if (string.Equals(id, "PluginManager", StringComparison.Ordinal))
                {
                    JSONClass p = s["plugins"] != null ? s["plugins"].AsObject : null;
                    plugins = p != null ? p.Count : 0;
                }
            }
            var counts = new Dictionary<VpbResourceType, int>();
            counts[VpbResourceType.Clothing] = clothing;
            counts[VpbResourceType.Hair] = hair;
            counts[VpbResourceType.Morphs] = morphs;
            counts[VpbResourceType.Plugins] = plugins;
            return counts;
        }

        private JSONClass FindPersonAtomNodeInLoadedScene(string atomId)
        {
            if (importSidebarLoadedSceneJSON == null || string.IsNullOrEmpty(atomId)) return null;
            JSONArray atoms = importSidebarLoadedSceneJSON["atoms"] != null
                ? importSidebarLoadedSceneJSON["atoms"].AsArray : null;
            if (atoms == null) return null;
            for (int i = 0; i < atoms.Count; i++)
            {
                JSONClass a = atoms[i].AsObject;
                if (a == null) continue;
                string pid = (a["id"] != null && !string.IsNullOrEmpty(a["id"].Value)) ? a["id"].Value : ("Person_" + i);
                if (pid == atomId) return a;
            }
            return null;
        }

        private static int CountEnabledArray(JSONNode arrNode)
        {
            JSONArray arr = arrNode != null ? arrNode.AsArray : null;
            if (arr == null) return 0;
            int n = 0;
            foreach (JSONNode item in arr)
            {
                JSONClass o = item as JSONClass;
                if (o != null && o["enabled"] != null
                    && string.Equals(o["enabled"].Value, "false", StringComparison.OrdinalIgnoreCase))
                    continue;
                n++;
            }
            return n;
        }

        private void ImportSidebarSelectAllTypes()
        {
            importSidebarMultiSelectedTypes.Clear();
            foreach (VpbResourceType t in ImportSidebarTypeOrder)
                if ((ImportSidebarHasSceneSource || t != VpbResourceType.Appearance) && IsImportTypeAvailable(t)) importSidebarMultiSelectedTypes.Add(t);
            if (importSidebarMultiSelectedTypes.Count == 0 && IsImportTypeAvailable(VpbResourceType.Appearance))
                importSidebarMultiSelectedTypes.Add(VpbResourceType.Appearance);
            ApplyImportSidebarTypeSelectionChange();
        }

        private void ImportSidebarClearAllTypes()
        {
            importSidebarMultiSelectedTypes.Clear();
            ApplyImportSidebarTypeSelectionChange();
        }

        private void ApplyImportSidebarTypeSelectionChange()
        {
            RefreshTypeRadioButtonColors();
            SyncImportSidebarOptionPanelsToSelection();
            RefreshPluginChecklist();
            RefreshCUAChecklist();
            RefreshSceneAtomChecklist();
            try { RefreshImportSidebarWizardHeader(); } catch { }
            RebuildImportSidebarContent();
            RefreshApplyButtonEnabled();
            if (importSidebarBuilt) SaveImportSidebarPrefs();
        }

        /// <summary>Human-readable reason Apply is blocked, or null when Apply is ready.</summary>
        private string GetImportSidebarApplyBlockReason()
        {
            if (importSidebarApplying) return "Import in progress";
            if (importSidebarSceneJsonLoading) return "Reading source";
            if (importSidebarSourceError != null) return importSidebarSourceError;
            if (importSidebarLoadedSceneJSON == null) return "Pick a source scene or appearance";
            if (!ImportSidebarHasSceneSource && GetImportSidebarPresetView() == null) return "No appearance data";
            if (importSidebarTargetAtom != null && (SuperController.singleton == null
                || SuperController.singleton.GetAtomByUid(importSidebarTargetAtom.uid) != importSidebarTargetAtom
                || importSidebarTargetAtom.type != "Person")) return "Pick a target Person";
            if (ImportSidebarMultiSelectBlocked())
                return VPBTranslation.T("gallery.import.block.multi_scene", "Select only one source");
            if (importSidebarSourceScene == null)
                return VPBTranslation.T("gallery.import.block.no_scene", "Pick a source scene or appearance");
            bool needSourceAtom = importSidebarSourcePersonIds.Count > 0;
            if (needSourceAtom && string.IsNullOrEmpty(importSidebarSourceAtomId))
                return VPBTranslation.T("gallery.import.block.no_source_atom", "Pick a source person");
            if (ImportSidebarNeedsPersonTarget() && importSidebarTargetAtom == null)
                return VPBTranslation.T("gallery.import.block.no_target", "Pick a target person");
            if (importSidebarMultiSelectedTypes.Count == 0)
                return VPBTranslation.T("gallery.import.block.no_type", "Pick a resource type");
            if (CountAvailableSelectedImportTypes() == 0)
                return VPBTranslation.T("gallery.import.block.all_paused", "Selected types empty on source");
            if (!ImportSidebarHasSceneSource && importSidebarTargetAtom != null)
                foreach (VpbResourceType type in importSidebarMultiSelectedTypes)
                    if (IsImportTypeAvailable(type) && ResolveImportPresetManager(importSidebarTargetAtom, type) == null)
                        return "Target cannot import " + ShortNameForType(type);
            if (importSidebarMultiSelectedTypes.Contains(VpbResourceType.Atoms)
                && IsImportTypeAvailable(VpbResourceType.Atoms))
            {
                if (importSidebarPickSceneAtoms)
                {
                    if (importSidebarSelectedSceneAtomKeys.Count == 0)
                        return VPBTranslation.T("gallery.import.block.no_atoms_picked", "Pick at least one atom");
                }
                else
                {
                    int atomCount;
                    if (!importSidebarSourceTypeCounts.TryGetValue(VpbResourceType.Atoms, out atomCount) || atomCount <= 0)
                        return VPBTranslation.T("gallery.import.block.no_atoms", "Source has no scene atoms");
                }
            }
            return null;
        }

        partial void RefreshApplyButtonEnabled()
        {
            string block = GetImportSidebarApplyBlockReason();
            bool ok = block == null;

            if (importSidebarApplyButton != null)
            {
                importSidebarApplyButton.interactable = ok;
                Image applyBg = importSidebarApplyButton.targetGraphic as Image;
                if (applyBg != null)
                    applyBg.color = ok ? ImportSidebarApplyBg : GalleryUiColorTokens.SurfaceMid;
                UIHoverBorder applyHb = importSidebarApplyButton.GetComponent<UIHoverBorder>();
                if (applyHb != null) applyHb.SyncIndicatorVisibility();
            }

            if (importSidebarApplyReasonLabel != null && importSidebarApplyReasonRT != null)
            {
                bool showReason = !ok && !string.IsNullOrEmpty(block);
                importSidebarApplyReasonRT.gameObject.SetActive(showReason);
                if (showReason)
                    importSidebarApplyReasonLabel.text = block;
            }

            try { LayoutImportSidebarApplyBand(ChromeScale > 0f ? ChromeScale : 1f); } catch { }
            try { RefreshImportSidebarWizardHeader(); } catch { }
        }

        // Atoms-only import needs no Person unless selected CUAs depend on one.
        private bool ImportSidebarNeedsPersonTarget()
        {
            if (importSidebarMultiSelectedTypes == null || importSidebarMultiSelectedTypes.Count == 0)
                return true;

            int availableCount = 0;
            bool atomsSelected = false;
            bool nonAtomsSelected = false;
            foreach (VpbResourceType t in importSidebarMultiSelectedTypes)
            {
                if (!IsImportTypeAvailable(t)) continue;
                availableCount++;
                if (t == VpbResourceType.Atoms) atomsSelected = true;
                else nonAtomsSelected = true;
            }
            if (availableCount == 0) return true;

            bool onlyAtoms = atomsSelected && !nonAtomsSelected;
            if (!onlyAtoms)
                return true;

            if (importSidebarPickSceneAtoms && importSidebarSelectedSceneAtomKeys.Count > 0
                && importSidebarSceneAtomEntries != null)
            {
                for (int i = 0; i < importSidebarSceneAtomEntries.Count; i++)
                {
                    ImportSceneAtomEntry e = importSidebarSceneAtomEntries[i];
                    if (e == null || string.IsNullOrEmpty(e.Id)) continue;
                    if (!importSidebarSelectedSceneAtomKeys.Contains(e.Id)) continue;
                    if (e.LinksToPerson || string.Equals(e.Type, "CustomUnityAsset", StringComparison.Ordinal))
                        return true;
                }
            }

            return false;
        }

        private void OnImportSidebarApplyClicked()
        {
            ApplyImportSidebarSelection(null);
        }

        private void ApplyImportSidebarSelection(List<string> outfitSelection)
        {
            string blocked = GetImportSidebarApplyBlockReason();
            if (blocked != null) { ShowTemporaryStatus(blocked, 3f); return; }
            if (importSidebarReadRequest == null || !importSidebarReadRequest.IsCurrent())
            {
                LoadSourceScene(importSidebarSourceScene);
                ShowTemporaryStatus("Source changed; reloading", 3f);
                return;
            }
            if (outfitSelection == null && !ImportSidebarHasSceneSource
                && importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance)
                && !importSidebarSuppressClothingLoad && ResolveAppearanceClothingApplyModeFromConfig() == ClothingApplyMode.MergeOutfit)
            {
                int generation = importSidebarSceneJsonLoadGen;
                Atom target = importSidebarTargetAtom;
                ShowMergeOutfitPicker(ImportSidebarApplySource, target, GetImportSidebarPresetView());
                _mergeOutfitApplySelection = selected => {
                    if (generation != importSidebarSceneJsonLoadGen || target != importSidebarTargetAtom)
                    { ShowTemporaryStatus("Source or target changed; select Import again", 3f); return; }
                    ApplyImportSidebarSelection(selected);
                };
                return;
            }
            string sourceHostUid = (importSidebarSourceScene is VarFileEntry sceneVar && sceneVar.Package != null)
                ? sceneVar.Package.Uid : null;
            Atom selectedTarget = importSidebarTargetAtom;
            int selectedGeneration = importSidebarSceneJsonLoadGen;
            var imports = new List<PreparedImport>();
            ImportNeeds needs = null;
            PreparedImport pose = null;
            bool deferred = false;
            bool undoCaptured = false;
            try
            {
                foreach (VpbResourceType type in VpbImportSource.ApplyOrder)
                {
                    if (!importSidebarMultiSelectedTypes.Contains(type) || !IsImportTypeAvailable(type)) continue;
                    if (!ImportSidebarHasSceneSource && importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance) && type != VpbResourceType.Appearance) continue;
                    if (type == VpbResourceType.Appearance && outfitSelection != null)
                    {
                        var selected = new HashSet<string>(outfitSelection, StringComparer.OrdinalIgnoreCase);
                        foreach (VpbResourceType component in new[] { VpbResourceType.Skin, VpbResourceType.Clothing, VpbResourceType.Hair })
                        {
                            JSONClass slice = VpbImport.BuildOutfitComponentSlice(GetImportSidebarPresetView(), component, selected);
                            if (slice == null) continue;
                            PreparedImport part = PrepareTypeImport(component, sourceHostUid, slice);
                            if (part == null) throw new InvalidOperationException("Cannot prepare " + component);
                            part.Mode = ClothingApplyMode.Merge;
                            imports.Add(part);
                        }
                    }
                    else
                    {
                        PreparedImport prepared = PrepareTypeImport(type, sourceHostUid);
                        if (prepared == null) throw new InvalidOperationException("No import data for " + type);
                        imports.Add(prepared);
                    }
                }
                needs = CollectImportNeeds(imports, importSidebarSubToggles);
                pose = needs.Pose;
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogMessage("[VPB import] preparation failed source="
                    + (importSidebarSourceScene != null ? importSidebarSourceScene.Uid : "<none>")
                    + " target=" + (importSidebarTargetAtom != null ? importSidebarTargetAtom.uid : "<none>")
                    + " | " + ex, showInGame: true);
                ShowTemporaryStatus("Cannot prepare import: " + ex.Message, 5f);
                return;
            }
            importSidebarApplying = true;
            RefreshApplyButtonEnabled();
            bool timePreparation = VPBLogger.Verbose || VpbPerfDiag.CachedEnabled;
            var preparationClock = timePreparation ? System.Diagnostics.Stopwatch.StartNew() : null;
            long setupAndUndoMs = 0, prewarmMs = 0, refreshMs = 0, catalogMs = 0;
            try
            {
                VpbVacImport.InstallEmbeddedPackages(importSidebarReadRequest.EmbeddedPackages);
                if (importSidebarTargetAtom != null)
                {
                    Action undo = CaptureImportSnapshotAction(importSidebarTargetAtom, imports);
                    if (undo == null) throw new InvalidOperationException("Cannot capture import undo");
                    PushUndo(undo, DescribeUndoTargetAtom("Import", importSidebarTargetAtom));
                    undoCaptured = true;
                }
                if (preparationClock != null) setupAndUndoMs = preparationClock.ElapsedMilliseconds;
                if (needs.Morphs) VamOnDemandLoader.ResetAppearanceMorphValues(importSidebarTargetAtom, "vpb_import_pre_refresh");
                if (imports.Count > 0)
                    PrewarmImportNeeds(needs, importSidebarTargetAtom, sourceHostUid, preparationClock, setupAndUndoMs,
                        out prewarmMs, out refreshMs, out catalogMs);
                if (selectedGeneration != importSidebarSceneJsonLoadGen || selectedTarget != importSidebarTargetAtom
                    || (selectedTarget != null && (SuperController.singleton == null
                        || SuperController.singleton.GetAtomByUid(selectedTarget.uid) != selectedTarget)))
                    throw new InvalidOperationException("Source or target changed during import preparation");
                foreach (PreparedImport prepared in imports)
                    FixUpImportPaths(prepared, ImportSidebarApplySource);
                if (preparationClock != null)
                    VPBLogger.Perf.LogMessage("[VPB import] preparation target=" + (selectedTarget != null ? selectedTarget.uid : "<none>")
                        + " total_ms=" + preparationClock.ElapsedMilliseconds + " setup_and_undo_ms=" + setupAndUndoMs
                        + " reset_and_prewarm_ms=" + prewarmMs + " native_refresh_ms=" + refreshMs
                        + " clothing_hair_catalog_ms=" + catalogMs, showInGame: true);
                foreach (PreparedImport prepared in imports)
                    if (prepared != pose) ApplyOneTypeImport(prepared, sourceHostUid);
                bool cua = ImportSidebarHasSceneSource && ((importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance)
                    && importSidebarImportLinkedCUAs) || (importSidebarMultiSelectedTypes.Contains(VpbResourceType.CUA)
                    && IsImportTypeAvailable(VpbResourceType.CUA)));
                bool atoms = ImportSidebarHasSceneSource && importSidebarMultiSelectedTypes.Contains(VpbResourceType.Atoms)
                    && IsImportTypeAvailable(VpbResourceType.Atoms);
                if (atoms && !importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance)) cua = false;
                if (pose != null)
                {
                    StartCoroutine(ApplyDeferredPoseThenSpawnImports(sourceHostUid, cua, atoms, pose,
                        importSidebarSceneJsonLoadGen, importSidebarTargetAtom));
                    deferred = true;
                    return;
                }
                if (cua) RunCUAImportWithOptionalDelete(!importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance));
                if (atoms) StartImportSelectedSceneAtoms(sourceHostUid);
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB import] Apply failed for "
                    + (importSidebarSourceScene != null ? importSidebarSourceScene.Uid : "(none)") + ": " + ex);
                ShowTemporaryStatus("Import failed: " + ex.Message + (undoCaptured ? ". Undo is available." : ""), 5f);
            }
            finally
            {
                if (!deferred) { importSidebarApplying = false; RefreshApplyButtonEnabled(); }
            }
        }

        private Action CaptureImportSnapshotAction(Atom target, List<PreparedImport> imports)
        {
            Action appearance = CaptureAtomSnapshotAction(target);
            if (appearance == null) return null;
            var additional = new List<PreparedImport>();
            foreach (PreparedImport import in imports)
            {
                if (import.Type != VpbResourceType.Pose && import.Type != VpbResourceType.Plugins
                    && import.Type != VpbResourceType.BreastPhysics && import.Type != VpbResourceType.Glute
                    && import.Type != VpbResourceType.General) continue;
                string managerId = import.StorableOverride ?? import.Type + "Presets";
                JSONClass snapshot = VpbImport.CapturePresetForUndo(target, managerId);
                if (snapshot == null) throw new InvalidOperationException("Cannot capture " + import.Type + " undo");
                additional.Add(new PreparedImport { Type = import.Type, StorableOverride = managerId, Json = snapshot });
            }
            return () => {
                if (target == null || SuperController.singleton == null
                    || SuperController.singleton.GetAtomByUid(target.uid) != target) return;
                appearance();
                foreach (PreparedImport snapshot in additional)
                    VpbImport.LoadPreset(null, target, VpbResourceType.General, ClothingApplyMode.Replace,
                        VpbImportSource.Clone(snapshot.Json), storableNameOverride: snapshot.StorableOverride,
                        skipDependencyPrewarm: true, updateLastRestoredData: false, sourcePrepared: true);
            };
        }

        private ClothingApplyMode ResolveAppearanceClothingApplyModeFromConfig()
        {
            return VpbImportSource.SidebarClothingMode(importSidebarSuppressClothingLoad, AppearanceClothingApplyMode);
        }

        // Deletes target-linked CUAs when only the standalone CUA type is selected (Appearance path deletes during its own apply).
        private void RunCUAImportWithOptionalDelete(bool standaloneCuaType)
        {
            if (!ImportSidebarHasSceneSource) return;
            bool appearanceWillDelete = importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance)
                && importSidebarDeleteTargetCUAs;
            if (standaloneCuaType && importSidebarDeleteTargetCUAs && !appearanceWillDelete)
                DeleteTargetLinkedCUAs(importSidebarTargetAtom);

            string sourceHostUid = (importSidebarSourceScene is VarFileEntry sceneVar && sceneVar.Package != null)
                ? sceneVar.Package.Uid : null;
            StartImportLinkedCUAs(ImportSidebarApplySource, importSidebarSourceAtomId, importSidebarTargetAtom, sourceHostUid);
        }

        private IEnumerator ApplyDeferredPoseThenSpawnImports(string sourceHostUid, bool importCUAs, bool importSceneAtoms,
            PreparedImport pose, int generation, Atom target)
        {
            try
            {
                yield return VPB.src.util.CUAAtomImporter.WaitForPersonSettled(target);
                if (generation != importSidebarSceneJsonLoadGen || target == null || target != importSidebarTargetAtom
                    || SuperController.singleton == null || SuperController.singleton.GetAtomByUid(target.uid) != target) yield break;
                ApplyOneTypeImport(pose, sourceHostUid);
                yield return VPB.src.util.CUAAtomImporter.WaitForPersonSettled(target);
                if (generation != importSidebarSceneJsonLoadGen || target == null || target != importSidebarTargetAtom
                    || SuperController.singleton == null || SuperController.singleton.GetAtomByUid(target.uid) != target) yield break;
                if (importCUAs) RunCUAImportWithOptionalDelete(!importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance));
                if (importSceneAtoms) StartImportSelectedSceneAtoms(sourceHostUid);
            }
            finally { importSidebarApplying = false; RefreshApplyButtonEnabled(); }
        }

        private PreparedImport PrepareTypeImport(VpbResourceType type, string sourceHostUid, JSONClass selectedSlice = null)
        {
            if (!IsImportTypeAvailable(type)) return null;

            JSONClass presetJSON = selectedSlice ?? (ImportSidebarHasSceneSource ? BuildPresetJSONForCurrentSelection()
                : VpbImportSource.Slice(GetImportSidebarPresetView(), type));
            if (presetJSON == null)
            {
                LogUtil.LogWarning("[VPB import] Could not build preset JSON for type " + type);
                return null;
            }
            return PrepareImportSlice(type, presetJSON, importSidebarTargetAtom, sourceHostUid,
                SidebarSliceOptions(selectedSlice == null));
        }

        /// <summary>The sidebar's current options, as <see cref="PrepareImportSlice"/> and
        /// <see cref="ApplyPreparedImport"/> take them.</summary>
        private ImportSliceOptions SidebarSliceOptions(bool wholeSelection)
        {
            return new ImportSliceOptions
            {
                AppearanceMode = ResolveAppearanceClothingApplyModeFromConfig(),
                MergeClothingOrHair = importSidebarMergeClothingOrHair,
                OnlyReplaceRealClothing = importSidebarOnlyReplaceRealClothing && wholeSelection,
                OnlySuppressRealClothing = importSidebarOnlySuppressRealClothing,
                SubToggles = importSidebarSubToggles,
                PluginKeys = importSidebarPickPlugins ? importSidebarSelectedPluginKeys : null,
                ClearExistingPlugins = importSidebarClearExistingPlugins,
                MigratePluginUIDs = importSidebarMigratePluginUIDs,
                SourceAtomId = importSidebarSourceAtomId,
                SuppressScale = importSidebarSuppressScale,
                SceneSource = ImportSidebarHasSceneSource,
                DeleteTargetCUAs = importSidebarDeleteTargetCUAs ? (Action<Atom>)DeleteTargetLinkedCUAs : null,
            };
        }

        /// <summary>The import sidebar's options for one part, so the sidebar and VPB's MCP import share one
        /// prepare and one apply. The defaults are the sidebar's own.</summary>
        internal sealed class ImportSliceOptions
        {
            public ClothingApplyMode AppearanceMode = ClothingApplyMode.Replace;
            public bool MergeClothingOrHair;
            /// <summary>Clothing replace keeps the target's non-real items (the sidebar's "only replace real clothing").</summary>
            public bool OnlyReplaceRealClothing = true;
            public bool OnlySuppressRealClothing = true;
            public SubToggleOptions SubToggles = SubToggleOptions.AllOn();
            /// <summary>Plugin keys to import; null imports every plugin of the source.</summary>
            public ICollection<string> PluginKeys;
            public bool ClearExistingPlugins;
            public bool MigratePluginUIDs;
            public string SourceAtomId;
            public bool SuppressScale;
            /// <summary>The source is a scene (not a preset), which is when an Appearance import may delete CUAs.</summary>
            public bool SceneSource = true;
            /// <summary>Deletes the target's linked CUAs after an Appearance import; null keeps them.</summary>
            public Action<Atom> DeleteTargetCUAs;
        }

        /// <summary>
        /// Applies one part of a source Person (presetJSON, a fresh copy) to the target as the sidebar's Import does:
        /// prepare it, load what it needs, fix its package paths, apply. A pose is the caller's to time; the
        /// sidebar applies it once the person has settled.
        /// </summary>
        internal static void ApplyImportSlice(VpbResourceType type, JSONClass presetJSON, FileEntry source,
            Atom target, string sourceHostUid, ImportSliceOptions o)
        {
            if (presetJSON == null || source == null || target == null || o == null)
                throw new InvalidOperationException("No import data for " + type);
            PreparedImport prepared = PrepareImportSlice(type, presetJSON, target, sourceHostUid, o);
            if (prepared == null) throw new InvalidOperationException("No import data for " + type);
            var imports = new List<PreparedImport> { prepared };
            ImportNeeds needs = CollectImportNeeds(imports, o.SubToggles);
            if (needs.Morphs) VamOnDemandLoader.ResetAppearanceMorphValues(target, "vpb_import_pre_refresh");
            long prewarmMs, refreshMs, catalogMs;
            PrewarmImportNeeds(needs, target, sourceHostUid, null, 0, out prewarmMs, out refreshMs, out catalogMs);
            FixUpImportPaths(prepared, source);
            ApplyPreparedImport(prepared, source, target, sourceHostUid, o);
        }

        /// <summary>What a batch of prepared parts needs loaded before it applies.</summary>
        private sealed class ImportNeeds
        {
            internal readonly JSONArray Dependencies = new JSONArray();
            internal PreparedImport Pose;
            internal bool Morphs, MorphDependencies, Clothing, Hair;
        }

        private static ImportNeeds CollectImportNeeds(List<PreparedImport> imports, SubToggleOptions subToggles)
        {
            var needs = new ImportNeeds();
            foreach (PreparedImport prepared in imports)
            {
                VpbResourceType type = prepared.Type;
                needs.Dependencies.Add(prepared.Json);
                if (prepared.ClothingSupplement != null) needs.Dependencies.Add(prepared.ClothingSupplement);
                if (type == VpbResourceType.Pose) needs.Pose = prepared;
                needs.Morphs |= (type == VpbResourceType.Appearance && prepared.Mode != ClothingApplyMode.MergeOutfit
                    && prepared.Mode != ClothingApplyMode.ClothingOnly)
                    || (type == VpbResourceType.Morphs && subToggles.IncludeAppearanceMorphs);
                needs.MorphDependencies |= type == VpbResourceType.Morphs || type == VpbResourceType.Pose || type == VpbResourceType.General
                    || (type == VpbResourceType.Appearance && prepared.Mode != ClothingApplyMode.MergeOutfit && prepared.Mode != ClothingApplyMode.ClothingOnly);
                needs.Clothing |= (type == VpbResourceType.Appearance && (prepared.Mode != ClothingApplyMode.Keep || prepared.ClothingSupplement != null))
                    || type == VpbResourceType.Clothing || type == VpbResourceType.General;
                needs.Hair |= (type == VpbResourceType.Appearance && prepared.Mode != ClothingApplyMode.ClothingOnly)
                    || type == VpbResourceType.Hair || type == VpbResourceType.General;
            }
            return needs;
        }

        private static void PrewarmImportNeeds(ImportNeeds needs, Atom target, string sourceHostUid,
            System.Diagnostics.Stopwatch clock, long setupMs, out long prewarmMs, out long refreshMs, out long catalogMs)
        {
            prewarmMs = refreshMs = catalogMs = 0;
            JSONClass dependencyRoot = new JSONClass();
            dependencyRoot["imports"] = needs.Dependencies;
            if (needs.MorphDependencies && string.IsNullOrEmpty(sourceHostUid))
                VarPresetPathFixups.ResolveOwnerlessMorphPaths(dependencyRoot);
            string text = JsonSerializationUtil.Serialize(dependencyRoot, 8192);
            SceneLoadingUtils.PrewarmAndEnsureForPresetSlice(text, sourceHostUid);
            if (clock != null) prewarmMs = clock.ElapsedMilliseconds - setupMs;
            VamOnDemandLoader.ForceRunPendingCoalescedVamRefresh("vpb_import_slice_prewarm_flush");
            if (clock != null) refreshMs = clock.ElapsedMilliseconds - setupMs - prewarmMs;
            if (needs.Clothing || needs.Hair) RefreshTargetClothingAndHairCatalog(target, needs.Clothing, needs.Hair);
            if (clock != null) catalogMs = clock.ElapsedMilliseconds - setupMs - prewarmMs - refreshMs;
        }

        private static void FixUpImportPaths(PreparedImport prepared, FileEntry source)
        {
            VarPresetPathFixups.Apply(prepared.Json, UI.NormalizePath(source.Uid));
            if (prepared.ClothingSupplement != null)
                VarPresetPathFixups.Apply(prepared.ClothingSupplement, UI.NormalizePath(source.Uid));
        }

        private static PreparedImport PrepareImportSlice(VpbResourceType type, JSONClass presetJSON, Atom importSidebarTargetAtom,
            string sourceHostUid, ImportSliceOptions o)
        {
            if (type == VpbResourceType.Clothing && !o.MergeClothingOrHair && o.OnlyReplaceRealClothing)
            {
                presetJSON = VpbImport.BuildRealClothingReplacement(presetJSON, importSidebarTargetAtom);
                if (presetJSON == null) throw new InvalidOperationException("No replacement clothing data");
            }
            string storableOverride = ResolveStorableOverrideForType(type);

            ClothingApplyMode mode;
            if (type == VpbResourceType.Appearance)
                mode = o.AppearanceMode;
            else if (type == VpbResourceType.Clothing || type == VpbResourceType.Hair)
            {
                mode = o.MergeClothingOrHair ? ClothingApplyMode.Merge : ClothingApplyMode.Replace;
            }
            else
            {
                mode = ClothingApplyMode.Replace;
            }

            presetJSON = VpbImportSubToggleFilter.FilterForType(presetJSON, type, o.SubToggles);
            if (presetJSON == null)
            {
                LogUtil.LogWarning("[VPB import] Sub-toggle filter returned null for type " + type + "; skipping.");
                return null;
            }

            // Plugin manager needs a plugin-only preset shape because full Person JSON does not import plugin state reliably.
            if (type == VpbResourceType.Plugins)
            {
                ICollection<string> keys = o.PluginKeys ?? AllSourcePluginKeys(presetJSON);
                JSONClass pluginSlice = VpbImport.BuildSelectedPluginsSlice(presetJSON, keys, sourceHostUid);
                if (pluginSlice == null)
                {
                    LogUtil.LogWarning("[VPB import] No plugins to import for type Plugins; skipping.");
                    return null;
                }
                presetJSON = pluginSlice;

                mode = o.ClearExistingPlugins ? ClothingApplyMode.Replace : ClothingApplyMode.Merge;

                // Issue #66: rewrite plugin self-references from source to target atom uid (opt-in).
                if (o.MigratePluginUIDs
                    && importSidebarTargetAtom != null
                    && !string.IsNullOrEmpty(o.SourceAtomId))
                {
                    VPB.src.util.JSONExtensions.ReplaceAtomUidReferencesMutable(
                        presetJSON, o.SourceAtomId, importSidebarTargetAtom.uid);
                }
            }
            else
                JSONExtensions.ReplaceSelfPrefixWithPackageUidMutable(presetJSON, sourceHostUid);

            VpbResourceType dispatchType = type;
            if (storableOverride != null
                && (dispatchType == VpbResourceType.BreastPhysics
                    || dispatchType == VpbResourceType.Glute
                    || dispatchType == VpbResourceType.Plugins
                    || dispatchType == VpbResourceType.Skin
                    || dispatchType == VpbResourceType.Morphs))
            {
                dispatchType = VpbResourceType.General;
            }

            if (ResolveImportPresetManager(importSidebarTargetAtom, type) == null)
                throw new InvalidOperationException("Target cannot import " + type);
            JSONClass clothingSupplement = null;
            if (type == VpbResourceType.Appearance && mode == ClothingApplyMode.Keep)
            {
                if (o.OnlySuppressRealClothing)
                    clothingSupplement = VpbImport.BuildNonRealClothingSlice(presetJSON);
                VpbImport.RemoveAppearanceClothing(presetJSON);
            }
            if (type == VpbResourceType.Appearance && (VPBLogger.Verbose || Settings.Instance?.LogVerboseUi?.Value == true))
                VPBLogger.Perf.LogMessage("[VPB import] appearance prepared target=" + importSidebarTargetAtom.uid
                    + " suppress_clothing=" + (o.AppearanceMode == ClothingApplyMode.Keep) + " mode=" + mode
                    + " clothing=" + VpbImportSource.Count(presetJSON, VpbResourceType.Clothing)
                    + " cosmetics=" + VpbImportSource.Count(clothingSupplement, VpbResourceType.Clothing), showInGame: true);
            return new PreparedImport { Type = type, DispatchType = dispatchType, Mode = mode,
                StorableOverride = storableOverride, Json = presetJSON, ClothingSupplement = clothingSupplement };
        }

        private void ApplyOneTypeImport(PreparedImport prepared, string sourceHostUid)
        {
            ApplyPreparedImport(prepared, ImportSidebarApplySource, importSidebarTargetAtom, sourceHostUid,
                SidebarSliceOptions(true));
        }

        private static void ApplyPreparedImport(PreparedImport prepared, FileEntry source, Atom importSidebarTargetAtom,
            string sourceHostUid, ImportSliceOptions o)
        {
            VpbResourceType type = prepared.Type;
            VpbResourceType dispatchType = prepared.DispatchType;
            ClothingApplyMode mode = prepared.Mode;
            string storableOverride = prepared.StorableOverride;
            JSONClass presetJSON = prepared.Json;
            if (prepared.ClothingSupplement != null)
            {
                try { ClothingLoadingUtils.RemoveClothingByWearClass(importSidebarTargetAtom, ClothingLoadingUtils.ClothingWearClass.Cosmetic); }
                catch (System.Exception ex) { LogUtil.LogWarning("[VPB import] disable target non-real clothing failed: " + ex.Message); }

                JSONClass nonRealSlice = prepared.ClothingSupplement;
                if (nonRealSlice != null)
                {
                    VpbImport.LoadPreset(
                        sourceEntry: source,
                        targetAtom: importSidebarTargetAtom,
                        resourceType: VpbResourceType.Clothing,
                        clothingMode: ClothingApplyMode.Merge,
                        presetJC: nonRealSlice,
                        skipDependencyPrewarm: true, sourcePrepared: true);
                }
            }

            PresetLockStore morphLocks = null;
            try
            {
                if (type == VpbResourceType.Pose && o.SubToggles.SuppressMorphLoad)
                {
                    morphLocks = new PresetLockStore();
                    morphLocks.StorePresetLocks(importSidebarTargetAtom, lockMorphPreset: true);
                }
                VpbImport.LoadPreset(
                    sourceEntry: source,
                    targetAtom: importSidebarTargetAtom,
                    resourceType: dispatchType,
                    clothingMode: mode,
                    presetJC: presetJSON,
                    suppressRoot: o.SubToggles.SuppressRootNodeLoad,
                    storableNameOverride: storableOverride,
                    skipDependencyPrewarm: true,
                    suppressScaleChange: o.SuppressScale,
                    sourcePrepared: true);
            }
            finally
            {
                if (morphLocks != null) morphLocks.RestorePresetLocks(importSidebarTargetAtom);
            }

            if (o.SceneSource && type == VpbResourceType.Appearance && o.DeleteTargetCUAs != null)
                o.DeleteTargetCUAs(importSidebarTargetAtom);
        }

        private void StartImportLinkedCUAs(FileEntry source, string sourceAtomId, Atom target, string sourceHostUid)
        {
            if (!ImportSidebarHasSceneSource || source == null || string.IsNullOrEmpty(sourceAtomId) || target == null) return;
            JSONClass scene = null;
            if (source == ImportSidebarApplySource)
            {
                scene = EnsureLoadedSceneJSON();
                if (scene == null) scene = EnsureLoadedSceneJSONSync();
            }
            if (scene == null)
            {
                try
                {
                    using (FileEntryStreamReader r = source.OpenStreamReader())
                    {
                        JSONNode parsed = JSON.Parse(r.ReadToEnd());
                        scene = parsed != null ? parsed.AsObject : null;
                    }
                }
                catch (System.Exception ex)
                {
                    LogUtil.LogWarning("[VPB][CUA] failed to read source scene for atom import: " + ex.Message);
                    return;
                }
            }
            if (scene == null) return;
            bool pickerActive = importSidebarPickCUAs
                && (importSidebarMultiSelectedTypes.Contains(VpbResourceType.CUA)
                    || (importSidebarMultiSelectedTypes.Contains(VpbResourceType.Appearance) && importSidebarImportLinkedCUAs));
            HashSet<string> selectedIds = pickerActive
                ? new HashSet<string>(importSidebarSelectedCUAKeys, StringComparer.Ordinal) : null;
            if (pickerActive && selectedIds.Count == 0)
            {
                LogUtil.LogWarning("[VPB][CUA] picker on but nothing checked; skipping CUA import.");
                return;
            }
            StartCoroutine(VPB.src.util.CUAAtomImporter.ImportSelectedCUAsAsAtoms(
                scene, sourceAtomId, target, sourceHostUid, selectedIds,
                importSidebarCUARelativeToPerson, replaceExisting: !importSidebarCuaMergeLoad));
        }

        private void StartImportSelectedSceneAtoms(string sourceHostUid)
        {
            if (!ImportSidebarHasSceneSource) return;
            if (importSidebarSourceScene == null)
            {
                LogUtil.LogWarning("[VPB][Atoms][import] abort — sourceScene=null");
                return;
            }
            if (ImportSidebarNeedsPersonTarget() && importSidebarTargetAtom == null)
            {
                LogUtil.LogWarning("[VPB][Atoms][import] abort — person target required but missing.");
                return;
            }

            JSONClass scene = EnsureLoadedSceneJSON();
            if (scene == null)
                scene = EnsureLoadedSceneJSONSync();
            if (scene == null)
            {
                LogUtil.LogWarning("[VPB][Atoms][import] abort — scene JSON null.");
                return;
            }

            HashSet<string> selectedIds;
            if (importSidebarPickSceneAtoms)
            {
                if (importSidebarSelectedSceneAtomKeys.Count == 0)
                {
                    LogUtil.LogWarning("[VPB][Atoms][import] abort — picker on but nothing checked.");
                    return;
                }
                selectedIds = new HashSet<string>(importSidebarSelectedSceneAtomKeys, StringComparer.Ordinal);
            }
            else
            {
                selectedIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (SceneAtomImporter.SceneAtomEntry e in SceneAtomImporter.EnumerateSceneAtoms(scene, importSidebarSourceAtomId))
                    selectedIds.Add(e.Id);
                if (selectedIds.Count == 0)
                {
                    LogUtil.LogWarning("[VPB][Atoms][import] abort — no importable atoms in source scene.");
                    return;
                }
            }

            string preferredPersonUid = importSidebarTargetAtom != null
                ? importSidebarTargetAtom.uid
                : null;

            List<SceneAtomImporter.BrokenUidRef> broken
                = SceneAtomImporter.CollectBrokenExternalUidRefs(scene, selectedIds, preferredPersonUid);
            if (broken == null)
                broken = new List<SceneAtomImporter.BrokenUidRef>();

            // Prompt only for unresolved references because matched receivers require no user decision.
            List<SceneAtomImporter.BrokenUidRef> needsAttention
                = SceneAtomImporter.FilterUidRefsNeedingAttention(broken);
            if (needsAttention.Count == 0 && !importSidebarAlwaysShowRemapPrompt)
            {
                Dictionary<string, Dictionary<string, string>> autoReceiverRemap
                    = SceneAtomImporter.BuildAutoReceiverRemapByUid(broken);
                int autoRecv = 0;
                foreach (KeyValuePair<string, Dictionary<string, string>> kv in autoReceiverRemap)
                    if (kv.Value != null) autoRecv += kv.Value.Count;

                LogUtil.Log("[VPB][Atoms][import] all " + broken.Count
                    + " external UID ref(s) resolve as-is — remap prompt skipped, "
                    + autoRecv + " auto receiver remap(s).");
                SetStatus(VPBTranslation.T(
                    "gallery.import.remap_uids.skipped_no_conflicts",
                    "All UID refs resolved — importing"));
                RunImportSelectedSceneAtoms(
                    scene, sourceHostUid, selectedIds, null,
                    autoReceiverRemap.Count > 0 ? autoReceiverRemap : null);
                return;
            }

            LogUtil.Log("[VPB][Atoms][import] " + needsAttention.Count + " of " + broken.Count
                + " external UID ref(s) need attention — showing Remap Atom UIDs modal"
                + (importSidebarAlwaysShowRemapPrompt ? " (always-show on)." : "."));
            ContinueImportSelectedSceneAtomsAfterRemap(
                scene, sourceHostUid, selectedIds, null, null, broken, null, 1);
        }

        private const int RemapAtomUidsMaxPasses = 8;

        // Settled UIDs survive re-scan because no-op answers would otherwise reopen same modal.
        private void ContinueImportSelectedSceneAtomsAfterRemap(
            JSONClass scene,
            string sourceHostUid,
            HashSet<string> selectedIds,
            Dictionary<string, string> remapAcc,
            Dictionary<string, Dictionary<string, string>> receiverRemapAcc,
            List<SceneAtomImporter.BrokenUidRef> broken,
            HashSet<string> decidedUids,
            int pass)
        {
            if (decidedUids == null)
                decidedUids = new HashSet<string>(StringComparer.Ordinal);

            ShowRemapAtomUidsModal(broken, pass, (remap, createNew, receiverRemap) =>
            {
                if (remap != null)
                {
                    if (remapAcc == null)
                        remapAcc = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, string> kv in remap)
                        remapAcc[kv.Key] = kv.Value;
                }

                receiverRemapAcc = MergeReceiverRemapInto(receiverRemapAcc, receiverRemap);

                if (createNew != null)
                {
                    foreach (string id in createNew)
                    {
                        if (!string.IsNullOrEmpty(id))
                            selectedIds.Add(id);
                    }
                }

                // A no-op destination is still an answer, otherwise re-scan reopens same prompt.
                if (broken != null)
                {
                    for (int i = 0; i < broken.Count; i++)
                    {
                        string decided = broken[i].OriginalUid;
                        if (!string.IsNullOrEmpty(decided)) decidedUids.Add(decided);
                    }
                }

                List<SceneAtomImporter.BrokenUidRef> more
                    = SceneAtomImporter.CollectBrokenExternalUidRefs(
                        scene, selectedIds,
                        importSidebarTargetAtom != null ? importSidebarTargetAtom.uid : null);
                if (more != null && more.Count > 0)
                {
                    // Keep only refs never shown — i.e. ones the co-imported atoms just introduced.
                    var remaining = new List<SceneAtomImporter.BrokenUidRef>(more.Count);
                    for (int i = 0; i < more.Count; i++)
                    {
                        SceneAtomImporter.BrokenUidRef row = more[i];
                        if (string.IsNullOrEmpty(row.OriginalUid)) continue;
                        if (decidedUids.Contains(row.OriginalUid)) continue;
                        remaining.Add(row);
                    }
                    more = remaining;
                }

                // Same rule as the first gate: new refs that land on their own never reopen the prompt.
                if (more != null && more.Count > 0 && !importSidebarAlwaysShowRemapPrompt
                    && SceneAtomImporter.FilterUidRefsNeedingAttention(more).Count == 0)
                {
                    receiverRemapAcc = MergeReceiverRemapInto(
                        receiverRemapAcc, SceneAtomImporter.BuildAutoReceiverRemapByUid(more));
                    LogUtil.Log("[VPB][Atoms][import] " + more.Count
                        + " new ref(s) from co-imported atoms resolve as-is — no further prompt.");
                    more = null;
                }

                if (more != null && more.Count > 0)
                {
                    if (pass >= RemapAtomUidsMaxPasses)
                    {
                        LogUtil.LogWarning("[VPB][Atoms][import] remap pass cap (" + RemapAtomUidsMaxPasses
                            + ") reached with " + more.Count + " new ref(s) still unshown — importing as-is.");
                        SetStatus(string.Format(
                            VPBTranslation.T(
                                "gallery.import.remap_uids.pass_cap",
                                "Remap depth limit — importing with {0} ref(s) left as-is"),
                            more.Count));
                    }
                    else
                    {
                        LogUtil.Log("[VPB][Atoms][import] " + more.Count
                            + " new UID ref(s) from co-imported atoms — remap pass " + (pass + 1) + ".");
                        ContinueImportSelectedSceneAtomsAfterRemap(
                            scene, sourceHostUid, selectedIds, remapAcc, receiverRemapAcc,
                            more, decidedUids, pass + 1);
                        return;
                    }
                }

                SetStatus(string.Format(
                    VPBTranslation.T(
                        "gallery.import.remap_uids.importing",
                        "Importing {0} atom(s)…"),
                    selectedIds.Count));
                RunImportSelectedSceneAtoms(scene, sourceHostUid, selectedIds, remapAcc, receiverRemapAcc);
            });
        }

        // Captured accumulator cannot pass by ref, so newly allocated map returns to loop state.
        private static Dictionary<string, Dictionary<string, string>> MergeReceiverRemapInto(
            Dictionary<string, Dictionary<string, string>> acc,
            Dictionary<string, Dictionary<string, string>> add)
        {
            if (add == null || add.Count == 0) return acc;
            if (acc == null)
                acc = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Dictionary<string, string>> kv in add)
            {
                if (kv.Value == null || kv.Value.Count == 0) continue;
                Dictionary<string, string> existing;
                if (!acc.TryGetValue(kv.Key, out existing) || existing == null)
                {
                    existing = new Dictionary<string, string>(StringComparer.Ordinal);
                    acc[kv.Key] = existing;
                }
                foreach (KeyValuePair<string, string> rv in kv.Value)
                    existing[rv.Key] = rv.Value;
            }
            return acc;
        }

        private void RunImportSelectedSceneAtoms(
            JSONClass scene,
            string sourceHostUid,
            HashSet<string> selectedIds,
            Dictionary<string, string> uidRemap)
        {
            RunImportSelectedSceneAtoms(scene, sourceHostUid, selectedIds, uidRemap, null);
        }

        private void RunImportSelectedSceneAtoms(
            JSONClass scene,
            string sourceHostUid,
            HashSet<string> selectedIds,
            Dictionary<string, string> uidRemap,
            Dictionary<string, Dictionary<string, string>> receiverRemapByUid)
        {
            if (scene == null || selectedIds == null || selectedIds.Count == 0) return;

            int recvCount = 0;
            if (receiverRemapByUid != null)
            {
                foreach (KeyValuePair<string, Dictionary<string, string>> kv in receiverRemapByUid)
                    if (kv.Value != null) recvCount += kv.Value.Count;
            }

            LogUtil.Log("[VPB][Atoms][import] apply sidebar pick=" + importSidebarPickSceneAtoms
                + " selected=" + selectedIds.Count
                + " skipDup=" + importSidebarSceneAtomSkipDuplicates
                + " relative=" + importSidebarSceneAtomRelativeToPerson
                + " source='" + (importSidebarSourceAtomId ?? "") + "'"
                + " target='" + (importSidebarTargetAtom != null ? importSidebarTargetAtom.uid : "(none)") + "'"
                + " hostUid='" + (sourceHostUid ?? "") + "'"
                + " uidRemap=" + (uidRemap != null ? uidRemap.Count.ToString() : "0")
                + " receiverRemap=" + recvCount.ToString());

            StartCoroutine(SceneAtomImporter.ImportSelectedAtoms(
                scene, importSidebarSourceAtomId, importSidebarTargetAtom, sourceHostUid,
                selectedIds, importSidebarSceneAtomRelativeToPerson, importSidebarSceneAtomSkipDuplicates,
                uidRemap, receiverRemapByUid));
        }

        private void DeleteTargetLinkedCUAs(Atom target)
        {
            if (!ImportSidebarHasSceneSource) return;
            if (target == null || SuperController.singleton == null) return;
            List<Atom> toRemove = new List<Atom>();
            foreach (Atom a in SuperController.singleton.GetAtoms())
            {
                if (a == null || a.type != "CustomUnityAsset") continue;
                if (CUALinksToTarget(a, target)) toRemove.Add(a);
            }
            foreach (Atom a in toRemove)
            {
                try { SuperController.singleton.RemoveAtom(a); }
                catch (System.Exception ex) { LogUtil.LogWarning("[VPB import] delete target CUA " + a.uid + " failed: " + ex.Message); }
            }
            if (toRemove.Count > 0) LogUtil.Log("[VPB import] Removed " + toRemove.Count + " target-linked CUA(s).");
        }

        private static bool CUALinksToTarget(Atom cua, Atom target)
        {
            Atom current = cua;
            HashSet<Atom> seen = new HashSet<Atom>();
            for (int i = 0; i < 16 && current != null && seen.Add(current); i++)
            {
                Atom linked = GetControllerLinkedAtom(current);
                if (linked == null) return false;
                if (linked == target) return true;
                if (linked.type != "CustomUnityAsset") return false;  // only chain through CUA->CUA links
                current = linked;
            }
            return false;
        }

        private static void RefreshTargetClothingAndHairCatalog(Atom target, bool clothing = true, bool hair = true)
        {
            if (target == null) return;
            try
            {
                DAZClothingItemControl cc = target.GetComponentInChildren<DAZClothingItemControl>();
                if (clothing && cc != null) cc.RefreshClothingItems();
            }
            catch (System.Exception ex) { LogUtil.LogWarning("[VPB import] RefreshClothingItems failed: " + ex.Message); }
            try
            {
                DAZHairGroupControl hc = target.GetComponentInChildren<DAZHairGroupControl>();
                if (hair && hc != null) hc.RefreshHairItems();
            }
            catch (System.Exception ex) { LogUtil.LogWarning("[VPB import] RefreshHairItems failed: " + ex.Message); }
        }

        private static Atom GetControllerLinkedAtom(Atom atom)
        {
            FreeControllerV3 fc = atom != null ? atom.mainController : null;
            if (fc == null || fc.linkToRB == null) return null;
            return fc.linkToRB.GetComponentInParent<Atom>();
        }

        private JSONClass BuildPresetJSONForCurrentSelection()
        {
            return VpbImportSource.Clone(GetImportSidebarPresetView());
        }

        private string ResolveOptionalStorableOverrideForCurrentType()
        {
            return ResolveStorableOverrideForType(importSidebarPresetType);
        }

        private static MeshVR.PresetManager ResolveImportPresetManager(Atom target, VpbResourceType type)
        {
            string id = ResolveStorableOverrideForType(type) ?? type + "Presets";
            JSONStorable storable = target != null ? target.GetStorableByID(id) : null;
            return storable != null ? storable.GetComponentInChildren<MeshVR.PresetManager>() : null;
        }

        private static string ResolveStorableOverrideForType(VpbResourceType type)
        {
            switch (type)
            {
                case VpbResourceType.General:       return "Preset";
                case VpbResourceType.BreastPhysics: return "FemaleBreastPhysicsPresets";
                case VpbResourceType.Glute:         return "FemaleGlutePhysicsPresets";
                case VpbResourceType.Plugins:       return "PluginPresets";
                case VpbResourceType.Skin:          return "SkinPresets";
                case VpbResourceType.Morphs:        return "MorphPresets";
                default: return null;
            }
        }
    }
}
