using System;
using OrbitRender.UI.Export;
using OrbitRender.UI.Modals;

namespace OrbitRender.UI.Toolkit
{
    internal static class UiToolkitOverlay
    {
        private static ExportToolkitHost current;
        internal static bool IsOpen => current != null;
        internal static bool BlocksInput => IsOpen;
        internal static bool BlocksPointer => current != null && current.PointerOverWindow;

        internal static bool TryOpen(scnEditor editor)
        {
            Close();
            UiRoot ui = null;
            try
            {
                ui = UiToolkit.Create("OrbitRender.Export", 32760);
                current = ui.GameObject.AddComponent<ExportToolkitHost>();
                current.Initialize(editor, ui);
                editor?.ShowFileActionsPanel(false);
                Main.Entry.Logger.Log("[UI Toolkit] Export window initialized");
                return true;
            }
            catch (Exception error)
            {
                Close();
                ui?.Destroy();
                Main.Entry.Logger.Error("[UI Toolkit] " + error);
                NoticeModal.Open(error.ToString(), true);
                return false;
            }
        }

        internal static void Close()
        {
            var previous = current;
            current = null;
            if (previous != null)
            {
                previous.CloseQueue();
                previous.Ui.Destroy();
            }
        }

        internal static void Dispose() { Close(); UiToolkit.Dispose(); }
    }
}
