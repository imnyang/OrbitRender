namespace OrbitRender.UI
{
    internal static class ExportVideoDialog
    {
        internal static bool IsOpen => UiToolkitOverlay.IsOpen;

        internal static void CloseDialog() => UiToolkitOverlay.Close();

        internal static void Open(scnEditor editor)
        {
            if (!Main.Enabled || !Main.IsEditorOverlayScene || Main.Settings == null) return;
            UiToolkitOverlay.TryOpen(editor);
        }
    }
}
