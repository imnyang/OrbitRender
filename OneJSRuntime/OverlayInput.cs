using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OrbitRender.OneJsRuntime
{
    public sealed class OverlayInput : IDisposable
    {
        private readonly VisualElement root, panelRoot;
        private readonly List<StyleSheet> sharedStyles = new List<StyleSheet>();

        public OverlayInput(VisualElement root)
        {
            this.root = root;
            panelRoot = root.panel.visualTree;
            for (var ancestor = root; ancestor != null; ancestor = ancestor.parent)
                ancestor.pickingMode = PickingMode.Ignore;
            // Dropdown popups are siblings of the UIDocument, so they need its styles on the panel root.
            for (var index = 0; index < root.styleSheets.count; index++)
            {
                var sheet = root.styleSheets[index];
                panelRoot.styleSheets.Add(sheet);
                sharedStyles.Add(sheet);
            }
        }

        public bool BlocksPointer(Vector2 panelPoint)
        {
            var panel = root.panel;
            if (panel == null) return false;
            var captured = panel.GetCapturingElement(PointerId.mousePointerId) as VisualElement;
            return Owns(captured) || Owns(panel.Pick(panelPoint));
        }

        public bool BlocksInput(Vector2 panelPoint, bool pointerDown)
        {
            var panel = root.panel;
            if (panel == null) return false;
            var pointerBlocked = BlocksPointer(panelPoint);
            var focused = panel.focusController.focusedElement as VisualElement;
            if (pointerDown && !pointerBlocked && Owns(focused))
            {
                focused.Blur();
                focused = panel.focusController.focusedElement as VisualElement;
            }
            return pointerBlocked || Owns(focused);
        }

        private bool Owns(VisualElement element)
        {
            for (var ancestor = element; ancestor != null && ancestor != panelRoot; ancestor = ancestor.parent)
                if (ancestor.ClassListContains("orbit-panel") || ancestor.ClassListContains("unity-base-dropdown__container-outer"))
                    return true;
            return false;
        }

        public void Dispose()
        {
            foreach (var sheet in sharedStyles) panelRoot.styleSheets.Remove(sheet);
            sharedStyles.Clear();
        }
    }
}
