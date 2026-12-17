using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace OrbitRender.UI.Toolkit
{
    internal sealed class ErrorToast : MonoBehaviour
    {
        private static UiRoot current;
        private VisualElement card;
        private float started, duration;
        private string message;
        // Sticky toasts stay until Close is called; used for state warnings
        // that should outlive the user looking away from the game window.
        private bool sticky;

        internal static void Show(string message, Action details = null, float lifetime = 0f)
        {
            if (Main.IsBatchMode || string.IsNullOrWhiteSpace(message)) return;
            Close();
            current = UiToolkit.Create("OrbitRender.ErrorToast", 32767);
            var toast = current.GameObject.AddComponent<ErrorToast>();
            var summary = message.Trim().Split('\n')[0].Trim();
            if (summary.Length > 180) summary = summary.Substring(0, 177) + "…";
            toast.message = summary;
            toast.sticky = lifetime < 0f;
            toast.duration = lifetime > 0f ? lifetime : details == null ? 5f : 10f;
            toast.card = UiToolkit.Div("toast");
            toast.card.Add(UiToolkit.Div("toast-accent"));
            toast.card.Add(UiToolkit.Text(summary, "toast-text"));
            if (details != null)
            {
                toast.card.AddToClassList("clickable");
                toast.card.RegisterCallback<ClickEvent>(_ => { Close(); details(); });
            }
            current.Root.Add(toast.card);
            toast.started = Time.unscaledTime;
            toast.Update();
        }

        internal static void Close(string onlyIfMessage = null)
        {
            if (current == null) return;
            if (onlyIfMessage != null)
            {
                var toast = current.GameObject.GetComponent<ErrorToast>();
                if (toast == null || toast.message != onlyIfMessage) return;
            }
            current.Destroy();
            current = null;
        }

        private void Update()
        {
            var elapsed = Time.unscaledTime - started;
            if (!Main.Enabled || (!sticky && elapsed >= duration)) { Close(); return; }
            var progress = Mathf.Clamp01(elapsed / .22f);
            card.style.top = 16f - 60f * (1f - progress) * (1f - progress);
        }
    }
}
