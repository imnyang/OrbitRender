using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UIElements;
using OrbitRender.Core;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Controller;
using OrbitRender.UI.Modals;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI.Export
{
    internal sealed class ExportToolkitHost : MonoBehaviour
    {
        private static readonly HashSet<string> collapsed = new HashSet<string>();

        internal UiRoot Ui { get; private set; }
        private VisualElement root, sidebar;
        private ExportOverlaySession session;
        private Action pending;
        private int openedFrame;
        private string actionSignature, encoderSignature;
        private float nextEncoderRefresh;
        private bool redrawAfterModal;
        private Label tooltip;
        private UiRoot queueUi;
        private VisualElement queueWindow, queueToolbar, queueBody, queueFooter;
        private Button queueClose;
        private int queueRevision;

        internal bool PointerOverWindow => ContainsPointer(sidebar) || ContainsPointer(queueWindow);

        private static bool ContainsPointer(VisualElement element) => element?.panel != null
            && element.worldBound.Contains(RuntimePanelUtils.ScreenToPanel(element.panel,
                new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y)));

        internal void Initialize(scnEditor editor, UiRoot ui)
        {
            Ui = ui; root = ui.Root;
            root.AddToClassList("overlay");
            session = new ExportOverlaySession(editor,
                options => pending = () => RendererController.Instance?.StartRender(options),
                () => pending = () => RendererController.Instance?.StartRenderQueue(),
                file => pending = () => RendererController.Instance?.RetryAudioMux(file));
            openedFrame = Time.frameCount;
            Draw();
        }

        private void Send(object command)
        {
            session.Dispatch(JsonConvert.SerializeObject(command));
            var view = session.View();
            if (view.messageIsError) ErrorToast.Show(view.message);
            root.schedule.Execute(Draw);
        }

        // Typing and dragging update the session without rebuilding the panel,
        // which would drop keyboard focus mid-edit.
        private void Edit(string key, object value) =>
            session.Dispatch(JsonConvert.SerializeObject(new { action = ExportActions.Field, key, value }));

        private Button ActionButton(string label, string action, bool disabled = false, string id = null)
        {
            var button = new Button(() => Send(new { action, id })) { text = label };
            button.SetEnabled(!disabled);
            return button;
        }

        private void Draw()
        {
            if (session == null) return;
            var view = session.View();
            root.Clear();
            root.pickingMode = PickingMode.Ignore;
            var card = UiToolkit.Div("sidebar"); sidebar = card;
            root.Add(card);

            var header = UiToolkit.Div("header"); card.Add(header);
            if (UiToolkit.Logo != null) header.Add(new Image { image = UiToolkit.Logo, scaleMode = ScaleMode.ScaleToFit }.With("logo"));
            header.Add(UiToolkit.Text("OrbitRender", "brand"));

            var tabBar = UiToolkit.Div("tab-bar"); card.Add(tabBar);
            var tabs = UiToolkit.Div("tabs"); tabBar.Add(tabs);
            for (var i = 0; i < view.tabs.Length; i++)
            {
                var index = i;
                var tab = new Button(() => Send(new { action = ExportActions.Tab, value = index })) { text = view.tabs[i] };
                if (i == view.tab) tab.AddToClassList("selected");
                tabs.Add(tab);
            }

            var scroll = new ScrollView(); scroll.AddToClassList("fields"); card.Add(scroll);
            VisualElement section = null;
            string lastSection = null;
            for (var i = 0; i < view.controls.Length; i++)
            {
                var control = view.controls[i];
                // Folded into the volume row below.
                if (control.key == "AudioGainDb" || control.key == "audio-percent" || control.key == "audio-preview") continue;
                var group = SectionFor(control.key, view);
                if (group != lastSection) { section = Section(scroll, group); lastSection = group; }
                if (control.key == "Width" && i + 1 < view.controls.Length && view.controls[i + 1].key == "Height")
                { AddSizeRow(section, control, view.controls[i + 1]); i++; continue; }
                if (control.key == "AudioGainSlider")
                { AddVolumeRow(section, control, Find(view.controls, "audio-preview")); continue; }
                AddControl(section, control);
            }
            actionSignature = view.actions[0].action;
            if (view.tab == 0)
            {
                var output = Section(scroll, view.sectionLabels[3]);
                foreach (var control in view.footer)
                    if (control.kind == "note" || control.kind == "toggle") AddControl(output, control);
                if (view.footer.Any(field => !string.IsNullOrEmpty(field.error)))
                    scroll.schedule.Execute(() => scroll.ScrollTo(output));
            }
            DrawActionFooter(card, view);
            root.Add(UiToolkit.Div("viewport").WithPicking(PickingMode.Ignore));
        }

        private static ExportControl Find(ExportControl[] controls, string key) => controls.FirstOrDefault(c => c.key == key);

        // Collapsible group. Collapsed groups stay collapsed across redraws.
        private static VisualElement Section(VisualElement parent, string title)
        {
            var section = UiToolkit.Div("section"); parent.Add(section);
            if (collapsed.Contains(title)) section.AddToClassList("collapsed");
            var header = new Button(() => {
                if (section.ClassListContains("collapsed")) { section.RemoveFromClassList("collapsed"); collapsed.Remove(title); }
                else { section.AddToClassList("collapsed"); collapsed.Add(title); }
            }) { text = title };
            header.AddToClassList("section-header");
            section.Add(header);
            var chevron = UiToolkit.Div("section-chevron");
            chevron.style.backgroundImage = new StyleBackground(UiIcons.Down);
            chevron.pickingMode = PickingMode.Ignore;
            header.Add(chevron);
            var content = UiToolkit.Div("section-content"); section.Add(content);
            return content;
        }

        private void OpenQueue()
        {
            if (queueUi != null) { queueClose.Focus(); return; }

            queueUi = UiToolkit.Create("OrbitRender.RenderQueue", 32761);
            queueWindow = UiToolkit.Div("queue-window");
            queueUi.Root.Add(queueWindow);
            var titleBar = UiToolkit.Div("queue-title-bar");
            queueWindow.Add(titleBar);
            var title = UiToolkit.Text(Localization.Get("export-tab-queue"), "queue-title");
            titleBar.Add(title);
            queueClose = UiToolkit.Button(Localization.Get("queue-close"), CloseQueue);
            titleBar.Add(queueClose);
            MakeQueueDraggable(title);

            queueToolbar = UiToolkit.Div("queue-toolbar");
            queueWindow.Add(queueToolbar);
            var scroll = new ScrollView { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList("queue-scroll");
            queueWindow.Add(scroll);
            queueBody = scroll.contentContainer;
            queueFooter = UiToolkit.Div("queue-footer");
            queueWindow.Add(queueFooter);
            DrawQueue();
        }

        private void MakeQueueDraggable(VisualElement handle)
        {
            var offset = Vector2.zero;
            handle.RegisterCallback<PointerDownEvent>(e => {
                if (e.button != 0) return;
                offset = queueUi.Root.WorldToLocal((Vector2)e.position) - queueWindow.layout.position;
                handle.CapturePointer(e.pointerId);
            });
            handle.RegisterCallback<PointerMoveEvent>(e => {
                if (!handle.HasPointerCapture(e.pointerId)) return;
                var origin = queueUi.Root.WorldToLocal((Vector2)e.position) - offset;
                var available = queueUi.Root.layout.size - queueWindow.layout.size;
                queueWindow.style.right = StyleKeyword.Auto;
                queueWindow.style.left = Mathf.Clamp(origin.x, 0, Mathf.Max(0, available.x));
                queueWindow.style.top = Mathf.Clamp(origin.y, 0, Mathf.Max(0, available.y));
            });
            handle.RegisterCallback<PointerUpEvent>(e => {
                if (handle.HasPointerCapture(e.pointerId)) handle.ReleasePointer(e.pointerId);
            });
        }

        internal void CloseQueue()
        {
            var previous = queueUi;
            queueUi = null;
            queueWindow = queueToolbar = queueBody = queueFooter = null;
            queueClose = null;
            previous?.Destroy();
        }

        private void DrawQueue(ExportView view = null)
        {
            queueRevision = RendererController.Queue.Revision;
            view = view ?? session.View(queueWindow: true);
            queueToolbar.Clear();
            queueBody.Clear();
            queueFooter.Clear();
            queueToolbar.Add(UiToolkit.Text(Find(view.controls, "queue-heading").label, "queue-count"));
            var addActions = UiToolkit.Div("queue-actions");
            queueToolbar.Add(addActions);
            addActions.Add(QueueButton(Find(view.controls, ExportActions.QueueAddFull)));
            addActions.Add(QueueButton(Find(view.controls, ExportActions.QueueAddSelection)));
            if (!string.IsNullOrEmpty(view.message))
                queueToolbar.Add(UiToolkit.Text(view.message, view.messageIsError ? "queue-error" : "note"));

            var empty = Find(view.controls, "queue-empty");
            if (empty != null) queueBody.Add(UiToolkit.Text(empty.label, "queue-empty"));
            foreach (var item in view.queue) DrawQueueItem(queueBody, view, item);

            var run = Find(view.controls, ExportActions.QueueStart) ?? Find(view.controls, ExportActions.QueuePause);
            var runActions = UiToolkit.Div("queue-actions");
            runActions.Add(QueueButton(Find(view.controls, ExportActions.QueueClear)));
            runActions.Add(QueueButton(run));
            queueFooter.Add(runActions);
        }

        private Button QueueButton(ExportControl control) => QueueButton(control.label, control.action, control.disabled);

        private Button QueueButton(string label, string action, bool disabled = false, string id = null)
        {
            var button = UiToolkit.Button(label, () => {
                session.Dispatch(JsonConvert.SerializeObject(new { action, id }));
                if (pending != null) return;
                var view = session.View(queueWindow: true);
                if (view.messageIsError && (action == ExportActions.QueueAddFull || action == ExportActions.QueueAddSelection))
                    Draw();
                DrawQueue(view);
            }, action == ExportActions.QueueStart);
            button.SetEnabled(!disabled);
            return button;
        }

        private void DrawQueueItem(VisualElement scroll, ExportView view, ExportQueueRow item)
        {
            var entry = UiToolkit.Div("queue-item"); scroll.Add(entry);
            entry.Add(UiToolkit.Text(item.caption, "queue-caption"));
            if (!string.IsNullOrEmpty(item.error)) entry.Add(UiToolkit.Text(item.error, "queue-error"));
            var buttons = UiToolkit.Div("queue-actions"); entry.Add(buttons);
            if (item.canMoveUp || item.canMoveDown)
            {
                buttons.Add(QueueButton(view.queueLabels[0], ExportActions.QueueUp, !item.canMoveUp, item.id));
                buttons.Add(QueueButton(view.queueLabels[1], ExportActions.QueueDown, !item.canMoveDown, item.id));
            }
            if (item.removable) buttons.Add(QueueButton(view.queueLabels[2], ExportActions.QueueRemove, id: item.id));
            if (item.canOpen) buttons.Add(QueueButton(view.queueLabels[3], ExportActions.QueueOpen, id: item.id));
        }

        private void DrawOutputFooters(VisualElement footer, ExportView view)
        {
            var folder = Find(view.footer, "OutputDirectory"); var browse = Find(view.footer, "browse-output");
            var name = Find(view.footer, "FileNameFormat"); var container = Find(view.footer, "Container");
            var folderRow = FooterRow(footer);
            if (folder != null)
            {
                var field = UiToolkit.Div("footer-field");
                if (UiToolkit.Folder != null)
                    field.Add(new Image { image = UiToolkit.Folder, scaleMode = ScaleMode.ScaleToFit }.With("footer-icon"));
                field.Add(BoundText(folder, "footer-text"));
                folderRow.Add(field);
            }
            if (browse != null) folderRow.Add(ActionButton(browse.label, browse.action, browse.disabled).With("footer-button"));
            AddError(footer, folder);
            var nameRow = FooterRow(footer);
            if (name != null) nameRow.Add(BoundText(name, "footer-input"));
            if (container != null) nameRow.Add(SelectField(container).With("footer-select"));
            AddError(footer, name); AddError(footer, container);
        }

        private void DrawActionFooter(VisualElement card, ExportView view)
        {
            var footer = Footer(card);
            if (view.tab == 0) DrawOutputFooters(footer, view);
            if (!view.messageIsError && !string.IsNullOrEmpty(view.message)) footer.Add(UiToolkit.Text(view.message, "message"));
            var top = FooterRow(footer);
            var render = view.actions[0];
            top.Add(ActionButton(render.label, render.action, render.disabled).With("primary"));
            top.Add(UiToolkit.Button(Localization.Get("queue-open-window"), OpenQueue));
            var bottom = FooterRow(footer);
            if (view.tab != 0)
                bottom.Add(ActionButton(view.actions[1].label, view.actions[1].action, view.actions[1].disabled));
            bottom.Add(new Button(UiToolkitOverlay.Close) { text = view.closeLabel });
        }

        private static VisualElement Footer(VisualElement card) { var footer = UiToolkit.Div("footer"); card.Add(footer); return footer; }
        private static VisualElement FooterRow(VisualElement footer) { var row = UiToolkit.Div("footer-row"); footer.Add(row); return row; }

        private TextField BoundText(ExportControl control, string className)
        {
            var field = new TextField { value = Convert.ToString(control.value) ?? "", name = control.key };
            field.AddToClassList(className);
            field.RegisterValueChangedCallback(e => Edit(control.key, e.newValue));
            return field;
        }

        private static void AddError(VisualElement parent, ExportControl control)
        {
            if (control != null && !string.IsNullOrEmpty(control.error)) parent.Add(UiToolkit.Text(control.error, "error"));
        }

        private static VisualElement LabeledRow(VisualElement labelCell, out VisualElement control)
        {
            var row = UiToolkit.Div("row");
            row.Add(labelCell);
            control = UiToolkit.Div("row-control"); row.Add(control);
            return row;
        }

        private static VisualElement LabeledRow(string label, out VisualElement control) =>
            LabeledRow(UiToolkit.Text(label, "row-label"), out control);

        private void AddSizeRow(VisualElement parent, ExportControl width, ExportControl height)
        {
            var row = LabeledRow(width.label + " / " + height.label, out var control);
            control.Add(BoundText(width, "size-input"));
            control.Add(UiToolkit.Text("×", "size-x"));
            control.Add(BoundText(height, "size-input"));
            parent.Add(row);
            AddError(parent, width); AddError(parent, height);
        }

        private static float DbToPercent(float db) => db <= RendererSettings.MinAudioGainDb ? 0f : Mathf.Pow(10f, db / 20f) * 100f;
        private static string PercentText(float db) => DbToPercent(db).ToString("0.#", CultureInfo.InvariantCulture);

        private void AddVolumeRow(VisualElement parent, ExportControl slider, ExportControl preview)
        {
            var cell = UiToolkit.Div("row-label volume-label");
            cell.Add(UiToolkit.Text(slider.label, "volume-title"));
            if (preview != null)
            {
                var play = new Button(() => Send(new { action = preview.action })); play.AddToClassList("volume-play");
                var icon = UiToolkit.Div("volume-icon"); icon.pickingMode = PickingMode.Ignore;
                icon.style.backgroundImage = new StyleBackground(UiIcons.Play);
                play.Add(icon); play.SetEnabled(!preview.disabled);
                play.RegisterCallback<PointerEnterEvent>(_ => ShowTooltip(play, preview.label));
                play.RegisterCallback<PointerLeaveEvent>(_ => HideTooltip());
                cell.Add(play);
            }
            var row = LabeledRow(cell, out var control);
            var field = new Slider(slider.min, slider.max) { value = Convert.ToSingle(slider.value) }; field.AddToClassList("volume-slider");
            var input = new TextField { value = PercentText(Convert.ToSingle(slider.value)), name = "AudioGainPercent" }; input.AddToClassList("volume-percent");
            field.RegisterValueChangedCallback(e => {
                Edit(slider.key, e.newValue);
                input.SetValueWithoutNotify(PercentText(e.newValue));
            });
            // Typing a percentage converts to dB; the box is reformatted from the clamped result on blur.
            input.RegisterValueChangedCallback(e => {
                if (!float.TryParse(e.newValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount < 0f) return;
                var db = amount <= 0f ? RendererSettings.MinAudioGainDb : RendererSettings.ClampAudioGainDb(20f * Mathf.Log10(amount / 100f));
                Edit(slider.key, db);
                field.SetValueWithoutNotify(db);
            });
            input.RegisterCallback<FocusOutEvent>(_ => input.SetValueWithoutNotify(PercentText(field.value)));
            control.Add(field); control.Add(input); control.Add(UiToolkit.Text("%", "volume-unit"));
            parent.Add(row);
        }

        private void ShowTooltip(VisualElement target, string text)
        {
            HideTooltip();
            tooltip = UiToolkit.Text(text, "tooltip"); tooltip.pickingMode = PickingMode.Ignore;
            var bounds = target.worldBound;
            tooltip.style.left = bounds.x - 4; tooltip.style.top = bounds.yMax + 4;
            root.Add(tooltip);
        }

        private void HideTooltip() { tooltip?.RemoveFromHierarchy(); tooltip = null; }

        private void AddRadioRow(VisualElement parent, ExportControl control)
        {
            var row = LabeledRow(control.label, out var host);
            foreach (var option in control.options)
            {
                var choice = option;
                var radio = UiToolkit.Button(choice.label,
                    () => Send(new { action = ExportActions.Field, key = control.key, value = choice.id })).With("radio");
                radio.SetEnabled(!control.disabled);
                if (choice.id == Convert.ToString(control.value)) radio.AddToClassList("selected");
                host.Add(radio);
            }
            parent.Add(row);
            AddError(parent, control);
        }

        private OrbitDropdown SelectField(ExportControl control)
        {
            var items = control.options.Select(o => new OrbitDropdown.Item(o.id, o.label, o.group)).ToList();
            if (control.key == "Preset")
            {
                items.Add(new OrbitDropdown.Item("__save", Localization.Get("user-preset-save-title"), null, true));
                if (session.SelectedUserPreset != null)
                    items.Add(new OrbitDropdown.Item("__delete", Localization.Get("user-preset-delete"), null, true));
            }
            else if (control.key == "EncoderChoice")
                items.Add(new OrbitDropdown.Item("__action", Localization.Get("refresh-encoders"), null, true));
            var dropdown = new OrbitDropdown(items, Convert.ToString(control.value), item => {
                if (item.IsAction)
                {
                    if (item.Id == "__save") OpenPresetModal();
                    else if (item.Id == "__delete") ConfirmDeletePreset();
                    else Send(new { action = ExportActions.RefreshEncoders });
                    return;
                }
                Send(new { action = ExportActions.Field, key = control.key, value = item.Id });
            });
            dropdown.name = control.key;
            dropdown.SetEnabled(!control.disabled || control.key == "EncoderChoice");
            return dropdown;
        }

        private void AddControl(VisualElement parent, ExportControl control)
        {
            if (control.kind == "note") { parent.Add(UiToolkit.Text(control.label, "note")); return; }
            if (control.kind == "button") { parent.Add(ActionButton(control.label, control.action, control.disabled).With("stacked-button")); return; }
            if (control.key == "AudioCodec" && control.kind == "select") { AddRadioRow(parent, control); return; }
            if (control.kind == "toggle")
            {
                var field = new Toggle { text = control.label, value = Convert.ToBoolean(control.value), name = control.key };
                field.AddToClassList("setting-toggle");
                field.Q(className: "unity-toggle__checkmark")?.Add(UiToolkit.Div("setting-switch-thumb").WithPicking(PickingMode.Ignore));
                field.RegisterValueChangedCallback(e => Send(new { action = ExportActions.Field, key = control.key, value = e.newValue }));
                field.SetEnabled(!control.disabled);
                parent.Add(field);
            }
            else if (control.kind == "select")
            {
                var row = LabeledRow(control.label, out var host);
                host.Add(SelectField(control));
                parent.Add(row);
            }
            else if (control.kind == "slider")
            {
                var row = LabeledRow(control.label, out var host);
                var field = new Slider(control.min, control.max) { value = Convert.ToSingle(control.value), name = control.key };
                field.AddToClassList("volume-slider");
                field.RegisterValueChangedCallback(e => Edit(control.key, e.newValue));
                host.Add(field);
                parent.Add(row);
            }
            else
            {
                var row = LabeledRow(control.label, out var host);
                host.Add(BoundText(control, "row-input"));
                parent.Add(row);
            }
            AddError(parent, control);
        }

        private static string SectionFor(string key, ExportView view)
        {
            if (key == "Preset" || key == "PresetName" || key == "preset-save") return view.sectionLabels[0];
            if (key.StartsWith("Audio") || key == "CaptureAudio" || key.StartsWith("audio-")) return view.sectionLabels[2];
            if (key == "Width" || key == "Height" || key == "Fps" || key == "VideoFps" || key == "BitrateMbps" || key == "preset-output"
                || key == "EncoderChoice" || key == "encoder-state" || key == "refresh-encoders" || key == "ProResProfile"
                || key == "prores-profile-note" || key == "Encoding" || key == "BitDepth"
                || key == "HdrTest" || key.StartsWith("hdr-test-")) return view.sectionLabels[1];
            if (key == "OutputDirectory" || key == "browse-output" || key == "output-folder-help" || key == "storage"
                || key == "FileNameFormat" || key == "Container" || key == "filename-preview") return view.sectionLabels[3];
            if (key == "recover-audio") return view.sectionLabels[9];
            if (key == "ShowRenderPreview" || key == "OpenOutputFolder") return view.sectionLabels[6];
            return view.tabs[view.tab];
        }

        // The shared modal keeps preset saving identical to every other dialog.
        private void OpenPresetModal()
        {
            PresetSaveModal.Open(name => {
                session.Dispatch(JsonConvert.SerializeObject(new { action = ExportActions.Field, key = "PresetName", value = name }));
                session.Dispatch(JsonConvert.SerializeObject(new { action = ExportActions.PresetSave }));
                var view = session.View();
                if (view.messageIsError) return view.message;
                redrawAfterModal = true;
                return null;
            });
        }

        private void ConfirmDeletePreset()
        {
            var name = session.SelectedUserPreset;
            if (name == null) return;
            ModalDialog dialog = null;
            dialog = ModalDialog.Create("PresetDelete", Localization.Get("user-preset-delete-confirm"), 480f);
            dialog.AddText(Localization.Format("user-preset-delete-question", name));
            dialog.AddAction(Localization.Get("cancel"), () => dialog.Close());
            dialog.AddAction(Localization.Get("user-preset-delete"), () => {
                Send(new { action = ExportActions.PresetDelete });
                dialog.Close();
            }, true);
            dialog.Show();
        }

        private void Update()
        {
            if (!Main.Enabled || !Main.IsEditorOverlayScene) { UiToolkitOverlay.Close(); return; }
            if (pending != null) { var action = pending; pending = null; UiToolkitOverlay.Close(); action(); return; }
            if (queueUi != null && queueRevision != RendererController.Queue.Revision) DrawQueue();
            // Let a modal or an open dropdown consume Escape instead of closing the whole window.
            if (ModalDialog.IsAnyOpen || ModalDialog.ClosedThisFrame) return;
            if (OrbitDropdown.EscapeHandled()) return;
            if (queueUi != null && Input.GetKeyDown(KeyCode.Escape)
                && (ContainsPointer(queueWindow) || queueUi.Root.focusController?.focusedElement != null))
            {
                CloseQueue();
                return;
            }
            if (redrawAfterModal) { redrawAfterModal = false; Draw(); }
            if (Time.unscaledTime >= nextEncoderRefresh)
            {
                nextEncoderRefresh = Time.unscaledTime + .5f;
                var view = session.View();
                var encoder = view.controls.FirstOrDefault(c => c.key == "EncoderChoice");
                var signature = encoder == null ? "" : string.Join("|", encoder.options.Select(o => o.id));
                if (Find(view.controls, "hdr-test-note") != null) signature += "|hdrify-unavailable";
                if (encoderSignature != signature || actionSignature != view.actions[0].action)
                {
                    encoderSignature = signature; Draw();
                    if (queueUi != null) DrawQueue();
                }
            }
            if (Time.frameCount > openedFrame && (Input.GetKeyDown(KeyCode.Escape) || Main.Settings.IsExportHotkeyDown()))
                UiToolkitOverlay.Close();
        }

        private void OnDestroy() { CloseQueue(); session?.Dispose(); }
    }
}
