namespace OrbitRender.UI
{
    internal static class ExportVideoDialog
    {
        internal static bool IsOpen => OneJsOverlay.IsOpen;

        internal static void CloseDialog() => OneJsOverlay.Close();

        internal static void Open(scnEditor editor)
        {
            if (!Main.Enabled || !Main.IsEditorScene || editor == null || Main.Settings == null) return;
            OneJsOverlay.TryOpen(editor);
        }
    }
}
