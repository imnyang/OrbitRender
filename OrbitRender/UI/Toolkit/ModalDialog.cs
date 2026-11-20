using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OrbitRender.UI.Toolkit
{
    // Shared shell for every modal: dimmer, panel, title, scrolling body, footer
    // buttons and keyboard handling. Individual modals only describe their
    // content, so size, typography and button placement stay identical.
    //
    // Layout: [ title ] [ body ... ] [ secondary actions        primary actions ]
    internal sealed class ModalDialog : MonoBehaviour
    {
        private const int BaseSortingOrder = 32766;
        private static readonly List<ModalDialog> stack = new List<ModalDialog>();
        private static int closedFrame = -1;

        internal static bool IsAnyOpen => stack.Count > 0;
        // True on the frame a dialog closed, so the same Escape press is not handled twice.
        internal static bool ClosedThisFrame => closedFrame == Time.frameCount;

        internal static void CloseAll()
        {
            foreach (var dialog in stack.ToArray()) dialog.Close();
        }

        internal bool IsOpen => !closed;
        // Parent for body content. The content area, or the scroll content after AddScrollBody.
        internal VisualElement Body { get; private set; }

        private UiRoot ui;
        private VisualElement content, footerLeft, footerRight;
        private VisualElement initialFocus;
        private Action submit, closedCallback;
        private int openedFrame;
        private bool closed;

        // height <= 0 sizes the panel to its content.
        internal static ModalDialog Create(string name, string title, float width, float height = 0f,
            bool error = false, Action onSubmit = null, Action onClosed = null)
        {
            var ui = UiToolkit.Create("OrbitRender." + name, BaseSortingOrder + Mathf.Min(stack.Count, 1));
            var dialog = ui.GameObject.AddComponent<ModalDialog>();
            dialog.ui = ui; dialog.submit = onSubmit; dialog.closedCallback = onClosed;
            dialog.openedFrame = Time.frameCount;
            stack.Add(dialog);

            var backdrop = UiToolkit.Div("modal-backdrop");
            ui.Root.Add(backdrop);
            var panel = UiToolkit.Div("modal");
            panel.style.width = width;
            if (height > 0f) panel.style.height = height;
            backdrop.Add(panel);
            var heading = UiToolkit.Text(title, "modal-title");
            if (error) heading.AddToClassList("error-title");
            panel.Add(heading);
            dialog.content = dialog.Body = UiToolkit.Div("modal-content");
            panel.Add(dialog.content);
            var footer = UiToolkit.Div("modal-footer");
            dialog.footerLeft = UiToolkit.Div("modal-actions-left");
            dialog.footerRight = UiToolkit.Div("modal-actions-right");
            footer.Add(dialog.footerLeft); footer.Add(dialog.footerRight);
            panel.Add(footer);
            return dialog;
        }

        // Scrolling region that takes all space left between title and footer.
        internal VisualElement AddScrollBody()
        {
            var scroll = new ScrollView(); scroll.AddToClassList("modal-scroll");
            content.Add(scroll);
            return Body = scroll.contentContainer;
        }

        internal Label AddText(string value, bool muted = false, bool small = false)
        {
            var label = UiToolkit.Text(value, "modal-text");
            if (muted) label.AddToClassList("muted");
            if (small) label.AddToClassList("small");
            Body.Add(label);
            return label;
        }

        // Secondary actions sit on the left, primary actions on the right.
        internal Button AddAction(string caption, Action action, bool primary = false, bool left = false)
        {
            var button = UiToolkit.Button(caption, action, primary);
            button.AddToClassList("modal-button");
            (left ? footerLeft : footerRight).Add(button);
            if (primary && initialFocus == null) initialFocus = button;
            return button;
        }

        internal void Focus(VisualElement target) { initialFocus = target; }

        // Call once the content is built.
        internal void Show()
        {
            var target = initialFocus;
            if (target != null) target.schedule.Execute(() => target.Focus());
        }

        internal void Close()
        {
            if (closed) return;
            closed = true;
            closedFrame = Time.frameCount;
            stack.Remove(this);
            ui?.Destroy();
            closedCallback?.Invoke();
        }

        private void Update()
        {
            if (closed) return;
            if (!Main.Enabled || Main.Settings == null) { Close(); return; }
            // Only the topmost dialog reacts, and not to the key press that opened it.
            if (stack[stack.Count - 1] != this || Time.frameCount == openedFrame) return;
            if (OrbitDropdown.EscapeHandled()) return;
            if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
            if (submit != null && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
            {
                // Enter on a focused button activates that button instead.
                var focused = ui.Root.panel?.focusController?.focusedElement;
                if (!(focused is Button)) submit();
            }
        }

        private void OnDestroy()
        {
            if (closed) return;
            closed = true; stack.Remove(this); closedCallback?.Invoke();
        }
    }
}
