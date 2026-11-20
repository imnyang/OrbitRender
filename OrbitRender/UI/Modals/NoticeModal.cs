using UnityEngine;
using UnityEngine.UIElements;
using OrbitRender.Core;
using OrbitRender.Render.Controller;
using OrbitRender.Render.Recovery;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI.Modals
{
    internal static class NoticeModal
    {
        private static ModalDialog dialog;
        internal static bool IsOpen => dialog != null && dialog.IsOpen;

        internal static void Open(string message, bool isError = false, System.Action retry = null)
        {
            if (isError)
            {
                ErrorToast.Show(message, () => OpenDetails(message, true, retry));
                return;
            }
            OpenDetails(message, false, retry);
        }

        private static void OpenDetails(string message, bool isError, System.Action retry)
        {
            Close();
            var controller = RendererController.Instance;
            var compatibility = isError && controller != null && controller.HasTimingCompatibilityFailure;
            var candidates = compatibility ? ConflictRecovery.Candidates(controller.ConflictModIds) : null;

            var modal = ModalDialog.Create("Notice", Localization.Get(isError ? "notice-error-title" : "notice-title"),
                compatibility ? 640f : 560f, compatibility ? 560f : isError ? 400f : 320f, isError);
            dialog = modal;
            modal.AddScrollBody();
            var body = modal.AddText(message);

            if (compatibility)
            {
                modal.AddText(Localization.Get(candidates.Length == 0 ? "conflict-no-candidate" : "conflict-candidate-explanation"));
                foreach (var mod in candidates)
                {
                    var current = mod;
                    modal.AddText(current.Info.DisplayName + " " + current.Info.Version + "\n" + current.Info.Id);
                    Button disable = null;
                    disable = UiToolkit.Button(Localization.Get("conflict-disable-next-launch"), () => {
                        try
                        {
                            ConflictRecovery.DisableForNextLaunch(current);
                            disable.text = Localization.Get("conflict-disabled-next-launch");
                            disable.SetEnabled(false);
                        }
                        catch (System.Exception error)
                        {
                            body.text += "\n\n" + Localization.Format("conflict-action-failed", error.Message);
                            Main.Entry.Logger.Error("[Recovery] Disable failed: " + error);
                        }
                    });
                    disable.AddToClassList("modal-wide-button");
                    modal.Body.Add(disable);
                    if (!current.Enabled)
                    {
                        disable.text = Localization.Get("conflict-disabled-next-launch");
                        disable.SetEnabled(false);
                    }
                }
                modal.AddText(Localization.Get("conflict-restart-warning"), muted: true, small: true);
            }

            if (isError)
            {
                var report = controller != null ? controller.DiagnosticReport : message;
                Button copy = null;
                copy = modal.AddAction(Localization.Get("copy-error-diagnostics"), () => {
                    GUIUtility.systemCopyBuffer = report;
                    copy.text = Localization.Get("diagnostics-copied");
                }, left: true);
            }
            if (compatibility)
            {
                Button restart = null;
                var restartConfirmed = false;
                restart = modal.AddAction(Localization.Get("conflict-restart-game"), () => {
                    if (!restartConfirmed)
                    {
                        restartConfirmed = true;
                        restart.text = Localization.Get("conflict-restart-confirm");
                        return;
                    }
                    try { ConflictRecovery.Restart(); }
                    catch (System.Exception error)
                    {
                        restartConfirmed = false;
                        restart.text = Localization.Get("conflict-restart-game");
                        body.text += "\n\n" + Localization.Format("conflict-action-failed", error.Message);
                        Main.Entry.Logger.Error("[Recovery] Restart failed: " + error);
                    }
                }, left: true);
                restart.SetEnabled(ConflictRecovery.CanRestart);
                if (!ConflictRecovery.CanRestart) restart.text = Localization.Get("conflict-restart-manually");
            }
            else if (retry != null)
                modal.AddAction(Localization.Get("recovery-retry"), () => { Close(); retry(); }, left: true);

            modal.AddAction(Localization.Get("notice-confirm"), Close, true);
            modal.Show();
        }

        internal static void Close()
        {
            if (dialog != null) dialog.Close();
            dialog = null;
        }
    }
}
