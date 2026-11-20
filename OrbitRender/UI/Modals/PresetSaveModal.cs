using System;
using UnityEngine.UIElements;
using OrbitRender.Core;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI.Modals
{
    internal static class PresetSaveModal
    {
        private static ModalDialog dialog;
        private static TextField nameInput;
        private static Label error;
        private static Func<string, string> save;
        internal static bool IsOpen => dialog != null && dialog.IsOpen;

        internal static void Open(Func<string, string> onSave)
        {
            Close();
            save = onSave;
            dialog = ModalDialog.Create("PresetSave", Localization.Get("user-preset-save-title"), 480f,
                onSubmit: Submit, onClosed: Reset);
            dialog.AddText(Localization.Get("user-preset-name"), muted: true, small: true);
            nameInput = new TextField { maxLength = 64 }; nameInput.AddToClassList("modal-input");
            nameInput.RegisterValueChangedCallback(_ => { if (error != null) error.text = ""; });
            dialog.Body.Add(nameInput);
            // Reserve the line so showing an error does not resize the dialog.
            error = dialog.AddText("", small: true);
            error.AddToClassList("error-text");
            dialog.AddAction(Localization.Get("cancel"), Close);
            dialog.AddAction(Localization.Get("user-preset-save-confirm"), Submit, true);
            dialog.Focus(nameInput);
            dialog.Show();
        }

        internal static void Submit()
        {
            if (!IsOpen || save == null) return;
            try
            {
                var message = save(nameInput.value);
                if (!string.IsNullOrEmpty(message)) { error.text = message; return; }
                Close();
            }
            catch (Exception ex) { error.text = ex.Message; }
        }

        internal static void Close()
        {
            if (dialog != null) dialog.Close();
        }

        private static void Reset()
        {
            dialog = null; nameInput = null; error = null; save = null;
        }
    }
}
