using UnityEngine;
using OrbitRender.Core;
using OrbitRender.Core.Settings;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI.Settings
{
    internal static class ModSettingsWindow
    {
        private static RendererSettings Settings => Main.Settings;

        internal static void Draw()
        {
            if (Settings == null) return;
            var previousGuiEnabled = GUI.enabled;
            GUI.enabled = previousGuiEnabled && !ModalDialog.IsAnyOpen;
            try
            {
                DrawHotkeySettings();
                DrawFfmpegSettings();
                DrawUpdateSettings();
            }
            finally { GUI.enabled = previousGuiEnabled; }
        }


        private static void DrawHotkeySettings()
        {
            GUILayout.Label(Localization.Get("export-hotkey"));
            GUILayout.BeginHorizontal();
            GUILayout.Label(Localization.Format("export-hotkey-current", Settings.WaitingForExportHotkey
                ? Localization.Get("press-a-key") : Settings.FormatExportHotkey()));
            if (GUILayout.Button(Settings.WaitingForExportHotkey
                ? Localization.Get("cancel") : Localization.Get("record-key"), GUILayout.Width(110f)))
            {
                if (Settings.WaitingForExportHotkey) Settings.WaitingForExportHotkey = false;
                else Settings.BeginExportHotkeyCapture();
                GUI.FocusControl(null);
            }
            GUILayout.EndHorizontal();
            if (Settings.WaitingForExportHotkey)
                GUILayout.Label(Localization.Get("record-key-help"));
        }

        private static void DrawFfmpegSettings()
        {
            GUILayout.Space(8f);
            var useSystemFfmpeg = GUILayout.Toggle(Settings.UseSystemFfmpeg, Localization.Get("use-system-ffmpeg"));
            if (useSystemFfmpeg != Settings.UseSystemFfmpeg)
            {
                Settings.UseSystemFfmpeg = useSystemFfmpeg;
                if (Main.Entry != null) Settings.Save(Main.Entry);
                FfmpegInstaller.OnSystemFfmpegSettingChanged(Settings);
            }
            GUILayout.Label(Localization.Get("use-system-ffmpeg-help"));
        }

        private static void DrawUpdateSettings()
        {
            GUILayout.Space(8f);
            var autoUpdate = GUILayout.Toggle(Settings.AutoUpdate, Localization.Get("auto-update"));
            if (autoUpdate != Settings.AutoUpdate)
            {
                Settings.AutoUpdate = autoUpdate;
                if (Main.Entry != null) Settings.Save(Main.Entry);
            }
            GUILayout.BeginHorizontal();
            var previousEnabled = GUI.enabled;
            GUI.enabled = previousEnabled && !UpdateManager.IsRunning;
            if (GUILayout.Button(UpdateManager.IsRunning
                ? Localization.Get("checking-for-updates")
                : Localization.Get("check-for-updates"), GUILayout.Width(160f)))
            {
                UpdateManager.CheckNow(Main.Entry);
            }
            GUI.enabled = previousEnabled;
            var status = UpdateManager.StatusMessage;
            if (!string.IsNullOrEmpty(status))
            {
                var localized = status.StartsWith("update-status-") ? Localization.Get(status) : status;
                GUILayout.Label(localized);
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }
    }
}
