using System;
using UnityEngine;
using UnityEngine.UI;

namespace VPB
{
    public partial class GalleryPanel
    {
        private static string PluginBlockEditorTitle()
        {
            return VPBTranslation.T("gallery.pluginblock.title", "Plugin load rules");
        }

        private void OpenPluginBlockEditor(RectTransform host, string packageUid)
        {
            if (host == null || host.Find("PluginBlockEditor") != null) return;
            float s = ChromeScale > 0f ? ChromeScale : 1f;
            var font = new GalleryModalTypography(s);
            GameObject overlay = null;
            UnityEngine.Events.UnityAction close = () => { if (overlay != null) Destroy(overlay); };
            overlay = UI.CreateModalChrome(host.gameObject, "PluginBlockEditor",
                Mathf.Min(640f * s, host.rect.width), Mathf.Min(440f * s, host.rect.height), UI.ChromePanel,
                close, out GameObject panel);
            overlay.AddComponent<LayoutElement>().ignoreLayout = true;
            UI.AddVLG(panel, spacing: UI.GapTight(s), padding: UI.PadPopup(s));
            Text title = UI.CreateLabel(panel, PluginBlockEditorTitle(), font.Title, UI.PopupText, TextAnchor.MiddleLeft, raycastTarget: false);
            title.fontStyle = FontStyle.Bold;
            string help = VPBTranslation.T("gallery.pluginblock.help",
                "Skip loading on any match. One rule per line. Examples: contains PostMagic, package Author.Name, version Author.Name.3, regex PostMagic.*");
            string regexHelp = VPBTranslation.T("gallery.pluginblock.regex_help",
                "Regex supports ^ $ . [abc] | * + ?. Groups, counted repeats and backreferences are unsupported.");
            UI.CreateLabel(panel, help + "\n" + regexHelp, font.Caption, UI.PopupText, TextAnchor.UpperLeft, HorizontalWrapMode.Wrap, raycastTarget: false);

            string original = PluginBlockRules.Text;
            InputField input = UI.CreateChromeLayoutInputField(panel.transform, font.Body, 55f * s, 1f, 6f * s, 4f * s,
                UI.ChromeDarker, UI.PopupMutedText, name: "Rules");
            RoundedRect backdrop = input.GetComponent<RoundedRect>();
            backdrop.excludeFromGlobalRadiusSync = true;
            backdrop.cornerRadiusFraction = 0f;
            input.GetComponent<UIHoverBorder>().ApplyBorderSettings();
            input.lineType = InputField.LineType.MultiLineNewline;
            input.textComponent.alignment = TextAnchor.UpperLeft;
            input.textComponent.horizontalOverflow = HorizontalWrapMode.Wrap;
            input.GetComponent<LayoutElement>().flexibleHeight = 1f;
            input.text = original;
            if (!string.IsNullOrEmpty(packageUid) && packageUid.IndexOfAny(new[] { '\r', '\n' }) < 0
                && TryParsePluginsFloatPackageGroupVersion(packageUid, out string group, out _))
            {
                GameObject shortcuts = UI.CreateChildRT(panel, "PackageRules");
                UI.AddHLG(shortcuts, spacing: UI.GapTight(s));
                UI.CreateChromeLayoutButton(shortcuts.transform, 0f, 32f * s,
                    VPBTranslation.T("gallery.pluginblock.package", "Add all versions"), font.Caption, UI.ChromeDarker,
                    () => AppendPluginBlockDraft(input, "package " + group));
                UI.CreateChromeLayoutButton(shortcuts.transform, 0f, 32f * s,
                    VPBTranslation.T("gallery.pluginblock.version", "Add this version"), font.Caption, UI.ChromeDarker,
                    () => AppendPluginBlockDraft(input, "version " + packageUid));
            }
            Text error = UI.CreateLabel(panel, "", font.Caption, UI.PopupText, TextAnchor.MiddleLeft,
                HorizontalWrapMode.Wrap, raycastTarget: false, richText: false, name: "Error");
            error.gameObject.SetActive(false);
            GameObject actions = UI.CreateChildRT(panel, "Actions");
            UI.AddHLG(actions, spacing: UI.GapTight(s));
            UI.CreateChromeLayoutButton(actions.transform, 0f, 32f * s, VPBTranslation.T("gallery.confirm.cancel", "Cancel"),
                font.Body, UI.ChromeDarker, close);
            UI.CreateChromeLayoutButton(actions.transform, 0f, 32f * s, VPBTranslation.T("gallery.side.save", "Save"),
                font.Body, GalleryUiColorTokens.ActiveUtility, () =>
                {
                    string message;
                    if (PluginBlockRules.Text != original)
                        message = VPBTranslation.T("gallery.pluginblock.changed", "Rules changed in another window. Reopen this editor to load them.");
                    else if (PluginBlockRules.TrySave(input.text, out message))
                    {
                        close();
                        return;
                    }
                    error.text = message;
                    error.gameObject.SetActive(true);
                });
            SetLayerRecursive(overlay, host.gameObject.layer);
        }

        private static void AppendPluginBlockDraft(InputField input, string rule)
        {
            foreach (string line in input.text.Split('\n'))
                if (string.Equals(line.Trim(), rule, StringComparison.OrdinalIgnoreCase)) return;
            string current = input.text.TrimEnd('\r', '\n');
            input.text = current.Length == 0 ? rule : current + "\n" + rule;
            input.MoveTextEnd(false);
        }
    }
}
