using System;
using OrbitRender.Render.Controller;
using OrbitRender.UI.Export;
using OrbitRender.UI.Modals;
using OrbitRender.UI.Screens;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI
{
    /// <summary>UI Toolkit implementation of the presenter the render controller talks to.</summary>
    internal sealed class UiRenderPresenter : IRenderPresenter
    {
        public bool ModalOpen => CompletionScreen.BlocksInput || ModalDialog.IsAnyOpen;
        public bool OverlayBlocksInput => UiToolkitOverlay.BlocksInput;
        public bool OverlayBlocksPointer => UiToolkitOverlay.BlocksPointer;
        public bool ExportDialogOpen => ExportVideoDialog.IsOpen;
        public bool NoticeOrExportOpen => NoticeModal.IsOpen || ExportVideoDialog.IsOpen;

        public void OpenExportDialog(scnEditor editor) => ExportVideoDialog.Open(editor);
        public void CloseWindows() { RendererWindow.Dispose(); ExportVideoDialog.CloseDialog(); }
        public void SyncProgressWindow(RendererController controller) => RendererWindow.Sync(controller);
        public void StopAudioPreview() => AudioPreview.Stop();
        public void DismissCompletion() => CompletionScreen.Dispose();
        public void ShowNotice(string text, bool failed = false, Action retry = null) => NoticeModal.Open(text, failed, retry);
    }
}
