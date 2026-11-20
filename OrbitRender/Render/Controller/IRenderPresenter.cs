using System;

namespace OrbitRender.Render.Controller
{
    /// <summary>
    /// Everything the render pipeline needs from the user interface. The controller depends on
    /// this instead of concrete UI types, and batch mode uses <see cref="NullRenderPresenter"/>.
    /// </summary>
    internal interface IRenderPresenter
    {
        /// <summary>True while a completion screen or modal captures game input.</summary>
        bool ModalOpen { get; }
        bool OverlayBlocksInput { get; }
        bool OverlayBlocksPointer { get; }
        bool ExportDialogOpen { get; }
        bool NoticeOrExportOpen { get; }

        void OpenExportDialog(scnEditor editor);
        void CloseWindows();
        void SyncProgressWindow(RendererController controller);
        void StopAudioPreview();
        void DismissCompletion();
        void ShowNotice(string text, bool failed = false, Action retry = null);
    }

    internal sealed class NullRenderPresenter : IRenderPresenter
    {
        internal static readonly NullRenderPresenter Instance = new NullRenderPresenter();
        public bool ModalOpen => false;
        public bool OverlayBlocksInput => false;
        public bool OverlayBlocksPointer => false;
        public bool ExportDialogOpen => false;
        public bool NoticeOrExportOpen => false;
        public void OpenExportDialog(scnEditor editor) { }
        public void CloseWindows() { }
        public void SyncProgressWindow(RendererController controller) { }
        public void StopAudioPreview() { }
        public void DismissCompletion() { }
        public void ShowNotice(string text, bool failed = false, Action retry = null) { }
    }
}
