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
    }
}
