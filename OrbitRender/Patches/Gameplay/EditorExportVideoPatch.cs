using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using OrbitRender.Core;
using OrbitRender.Render.Controller;
using OrbitRender.UI.Export;
using OrbitRender.UI.Modals;

namespace OrbitRender.Patches
{
    // Add the renderer to the editor's existing File actions panel so it is
    // available beside New/Open/Save/Save As instead of requiring F6.
    [HarmonyPatch(typeof(scnEditor), "Start")]
    internal static class EditorExportVideoPatch
    {
        private const string ButtonName = "OrbitRender.ExportVideoButton";

        private static void Postfix(scnEditor __instance)
        {
            try
            {
                InstallButton(__instance);
            }
            catch (Exception ex)
            {
                Main.Entry?.Logger.Error("[Patch] Could not add Export Video to the editor file menu: " + ex);
            }
        }

        private static void InstallButton(scnEditor editor)
        {
            if (editor == null) return;

            var panelField = AccessTools.Field(typeof(scnEditor), "fileActionsPanel");
            var sourceField = AccessTools.Field(typeof(scnEditor), "buttonSaveAs");
            var panel = panelField?.GetValue(editor) as GameObject;
            var source = sourceField?.GetValue(editor) as Button;
            if (panel == null || source == null)
            {
                Main.Entry?.Logger.Log("[Patch] Export Video menu button was skipped because the editor file panel is unavailable.");
                return;
            }

            Button button = null;
            foreach (var candidate in panel.GetComponentsInChildren<Button>(true))
            {
                if (candidate.gameObject.name != ButtonName) continue;
                button = candidate;
                break;
            }

            if (button == null)
            {
                var parent = source.transform.IsChildOf(panel.transform)
                    ? source.transform.parent : panel.transform;
                var buttonObject = UnityEngine.Object.Instantiate(source.gameObject, parent);
                buttonObject.name = ButtonName;
                if (parent == source.transform.parent)
                    buttonObject.transform.SetSiblingIndex(source.transform.GetSiblingIndex() + 1);
                button = buttonObject.GetComponent<Button>();
            }

            if (button == null) return;
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => ExportVideo(editor));
            SetButtonLabel(button.gameObject, Localization.Get("export-video"));
            button.gameObject.SetActive(true);
        }

        private static void ExportVideo(scnEditor editor)
        {
            if (!Main.IsEditorScene) return;
            var renderer = RendererController.Instance;
            if (renderer == null)
            {
                NoticeModal.Open(Localization.Get("orbitrender-is-not-ready-yet"));
                return;
            }

            if (renderer.Busy)
            {
                NoticeModal.Open(renderer.Message ?? Localization.Get("a-render-is-already-in-progress"));
                return;
            }

            ExportVideoDialog.Open(editor);
        }

        private static void SetButtonLabel(GameObject buttonObject, string value)
        {
            var tmpTextType = Type.GetType("TMPro.TMP_Text, Unity.TextMeshPro");
            if (tmpTextType != null)
            {
                var textProperty = tmpTextType.GetProperty("text");
                var components = buttonObject.GetComponentsInChildren(tmpTextType, true);
                if (textProperty != null && textProperty.CanWrite && components.Length > 0)
                {
                    foreach (var component in components) textProperty.SetValue(component, value, null);
                    return;
                }
            }

            var legacyText = buttonObject.GetComponentInChildren<Text>(true);
            if (legacyText != null) legacyText.text = value;
        }
    }
}
