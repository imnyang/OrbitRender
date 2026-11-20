using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OrbitRender.UI.Toolkit
{
    // The mod's dropdown. Unity's DropdownField cannot show group headings or
    // separators and its popup is hard to style, so this draws its own list.
    internal sealed class OrbitDropdown : VisualElement
    {
        internal sealed class Item
        {
            internal readonly string Id, Label, Group;
            // Actions sit below the list ("Save preset...") and never become the value.
            internal readonly bool IsAction;
            internal Item(string id, string label, string group = null, bool isAction = false)
            { Id = id; Label = label; Group = group; IsAction = isAction; }
        }

        private static OrbitDropdown open;
        private static int closedFrame = -1;

        // Call before handling Escape: closes an open list, and reports it as handled
        // for the rest of that frame so the surface underneath stays open.
        internal static bool EscapeHandled()
        {
            if (open != null && Input.GetKeyDown(KeyCode.Escape)) { open.Close(); return true; }
            return closedFrame == Time.frameCount;
        }
        internal static bool IsOpen => open != null;

        private readonly List<Item> items;
        private readonly Label caption = new Label();
        private readonly Action<Item> chosen;
        private VisualElement backdrop, popup;
        private string selectedId;

        internal OrbitDropdown(List<Item> items, string selectedId, Action<Item> chosen)
        {
            this.items = items; this.selectedId = selectedId; this.chosen = chosen;
            AddToClassList("dd");
            focusable = true;
            caption.AddToClassList("dd-value"); caption.pickingMode = PickingMode.Ignore;
            Add(caption);
            var arrow = new VisualElement { pickingMode = PickingMode.Ignore }; arrow.AddToClassList("dd-arrow");
            arrow.style.backgroundImage = new StyleBackground(UiIcons.Down);
            Add(arrow);
            RegisterCallback<ClickEvent>(_ => { if (enabledSelf) Toggle(); });
            RegisterCallback<KeyDownEvent>(e => {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Space) { Toggle(); e.StopPropagation(); }
            });
            RegisterCallback<DetachFromPanelEvent>(_ => Close());
            Refresh();
        }

        internal string Value => selectedId;

        private void Refresh()
        {
            var item = items.Find(i => !i.IsAction && i.Id == selectedId);
            caption.text = item != null ? item.Label : string.Empty;
        }

        private void Toggle() { if (popup != null) Close(); else Open(); }

        private void Open()
        {
            if (panel == null) return;
            if (open != null && open != this) open.Close();
            open = this;
            var host = panel.visualTree;
            backdrop = new VisualElement(); backdrop.AddToClassList("dd-backdrop");
            backdrop.RegisterCallback<PointerDownEvent>(e => { Close(); e.StopPropagation(); });
            host.Add(backdrop);

            popup = new VisualElement(); popup.AddToClassList("orbit"); popup.AddToClassList("dd-popup");
            var scroll = new ScrollView(); scroll.AddToClassList("dd-scroll"); popup.Add(scroll);
            string lastGroup = null; var first = true; var actionsStarted = false; var rows = 0;
            foreach (var item in items)
            {
                if (item.IsAction && !actionsStarted)
                {
                    if (!first) scroll.Add(new VisualElement { name = "sep" }.With("dd-separator"));
                    actionsStarted = true; lastGroup = null;
                }
                else if (!item.IsAction && item.Group != null && item.Group != lastGroup)
                {
                    if (!first) scroll.Add(new VisualElement { name = "sep" }.With("dd-separator"));
                    var heading = new Label(item.Group); heading.AddToClassList("dd-group"); scroll.Add(heading);
                    lastGroup = item.Group; rows++;
                }
                scroll.Add(MakeRow(item));
                first = false; rows++;
            }

            var bounds = worldBound;
            var panelHeight = panel.visualTree.layout.height;
            var height = Mathf.Min(280f, rows * 30f + 10f);
            popup.style.left = bounds.x; popup.style.width = bounds.width;
            var below = bounds.yMax + 2f;
            popup.style.top = below + height > panelHeight - 8f ? Mathf.Max(8f, bounds.y - height - 2f) : below;
            host.Add(popup);
            var selected = scroll.Q<VisualElement>(null, "selected");
            if (selected != null) scroll.schedule.Execute(() => scroll.ScrollTo(selected));
        }

        private VisualElement MakeRow(Item item)
        {
            var row = new VisualElement(); row.AddToClassList("dd-item");
            if (item.IsAction) row.AddToClassList("action");
            var selected = !item.IsAction && item.Id == selectedId;
            if (selected) row.AddToClassList("selected");
            var check = new VisualElement { pickingMode = PickingMode.Ignore }; check.AddToClassList("dd-check");
            if (selected) check.style.backgroundImage = new StyleBackground(UiIcons.Check);
            row.Add(check);
            row.Add(new Label(item.Label) { pickingMode = PickingMode.Ignore });
            row.RegisterCallback<ClickEvent>(e => {
                e.StopPropagation();
                Close();
                if (!item.IsAction) { selectedId = item.Id; Refresh(); }
                chosen?.Invoke(item);
            });
            return row;
        }

        internal void SetValueWithoutNotify(string id) { selectedId = id; Refresh(); }

        internal void Close()
        {
            if (popup == null && backdrop == null) return;
            popup?.RemoveFromHierarchy(); backdrop?.RemoveFromHierarchy();
            popup = backdrop = null;
            if (open == this) open = null;
            closedFrame = Time.frameCount;
        }
    }

    internal static class VisualElementExtensions
    {
        internal static T With<T>(this T element, string className) where T : VisualElement
        {
            element.AddToClassList(className);
            return element;
        }
    }
}
