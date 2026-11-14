import { ScaleMode, Vector2 } from "UnityEngine";
import { PickingMode } from "UnityEngine/UIElements";
import { type ComponentChildren, h, render } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import {
  type Command,
  type Control,
  closeOverlay,
  dispatch,
  readView,
} from "./bridge";
import styles from "./overlay.uss";
import darkStyles from "./overlay-dark.uss";

type Handle = { focus(): void; ve: CS.UnityEngine.UIElements.VisualElement };
type Handles = Record<string, Handle | null>;

function ActionButton(props: {
  class: string;
  text: string;
  disabled?: boolean;
  tooltip?: string;
  onClick: () => void;
}) {
  return (
    <button
      {...props}
      onNavigationSubmit={(event) => {
        event.StopPropagation();
        if (!props.disabled) props.onClick();
      }}
    />
  );
}

function Field({
  control,
  send,
  handles,
}: {
  control: Control;
  send: (command: Command) => void;
  handles: Handles;
}) {
  const field = control;
  const ref = (node: Handle | null) => {
    handles[field.key] = node;
  };
  const change = (value: string | number | boolean) =>
    send({ action: "field", key: field.key, value });
  const classes = `orbit-field orbit-${field.kind}${field.error ? " orbit-invalid" : ""}`;
  let input: ComponentChildren = null;
  if (field.kind === "note")
    return field.label ? (
      <label
        class={`orbit-note orbit-note-${field.key}`}
        text={field.label}
        enable-rich-text={false}
      />
    ) : null;
  if (field.kind === "button")
    return (
      <ActionButton
        class={`orbit-action orbit-tool orbit-command-${field.key}`}
        text={field.label}
        disabled={field.disabled}
        onClick={() => send({ action: field.action })}
      />
    );
  if (field.kind === "toggle") {
    input = (
      <toggle
        ref={ref}
        name={field.key}
        class={classes}
        label={field.label}
        value={Boolean(field.value)}
        disabled={field.disabled}
        onValueChanged={(event) => {
          if (event.newValue !== Boolean(field.value)) change(event.newValue);
        }}
      />
    );
  } else if (field.kind === "select") {
    const current = field.options.find(
      (option) => option.id === String(field.value),
    );
    input = (
      <dropdownfield
        ref={ref}
        name={field.key}
        class={classes}
        label={field.label}
        disabled={field.disabled}
        choices={
          field.options.length
            ? field.options.map((option) => option.label)
            : ["…"]
        }
        value={current?.label ?? field.options[0]?.label ?? "…"}
        onValueChanged={(event) => {
          const option = field.options.find(
            (item) => item.label === event.newValue,
          );
          if (option && option.id !== String(field.value)) change(option.id);
        }}
      />
    );
  } else if (field.kind === "slider") {
    input = (
      <slider
        ref={ref}
        name={field.key}
        class={classes}
        label={field.label}
        low-value={field.min}
        high-value={field.max}
        value={Number(field.value)}
        onValueChanged={(event) => {
          if (event.newValue !== Number(field.value)) change(event.newValue);
        }}
      />
    );
  } else {
    input = (
      <textfield
        ref={ref}
        name={field.key}
        class={classes}
        label={field.label}
        value={String(field.value ?? "")}
        onBlur={() => {
          if (field.key === "OutputDirectory") send({ action: "output-save" });
        }}
        onValueChanged={(event) => {
          if (event.newValue !== String(field.value ?? ""))
            change(event.newValue);
        }}
      />
    );
  }
  return (
    <div class={`orbit-control orbit-control-${field.key}`}>
      {input}
      {field.error && (
        <label
          class="orbit-error"
          text={field.error}
          enable-rich-text={false}
        />
      )}
    </div>
  );
}

const sections = [
  [
    { label: 0, keys: ["Preset"] },
    {
      label: 1,
      keys: [
        ["Width", "Height"],
        "preset-output",
        "BitrateMbps",
        ["Fps", "VideoFps"],
        "help-fps",
      ],
    },
    {
      label: 2,
      keys: [
        "CaptureAudio",
        "AudioCodec",
        ["AudioGainDb", "audio-percent"],
        "AudioGainSlider",
        "audio-preview",
        "help-audio",
      ],
    },
  ],
  [
    { label: 8, keys: ["EndDelaySeconds", "BgaMode"] },
    {
      label: 4,
      keys: [
        "ShowPlanetRings",
        "ShowSongTitle",
        "ShowCountdown",
        "ShowResultText",
        "ShowHitJudgments",
        "ShowModOverlay",
        "ShowAllGameplayHud",
      ],
    },
  ],
  [
    {
      label: 5,
      keys: [
        ["EncoderChoice", "refresh-encoders"],
        "encoder-state",
        "ProResProfile",
        "prores-profile-note",
        ["Encoding", "BitDepth"],
        "help-prores",
        "help-ffv1",
        "help-bit-depth",
        "help-encoder",
        "help-compatibility",
      ],
    },
    {
      label: 6,
      keys: [
        "BufferPolicy",
        "frame-buffer-estimate",
        "ShowRenderPreview",
        "OpenOutputFolder",
      ],
    },
    { label: 9, keys: ["recover-audio"] },
  ],
  [
    {
      label: 7,
      keys: [
        "queue-heading",
        "queue-help",
        ["queue-start", "queue-pause"],
        "queue-clear",
        "queue-empty",
      ],
    },
  ],
  [],
] satisfies { label: number; keys: (string | string[])[] }[][];

function Overlay() {
  const [view, setView] = useState(readView);
  const [failure, setFailure] = useState("");
  const [presetsOpen, setPresetsOpen] = useState(false);
  const scrollPositions = useRef<Record<number, number>>({});
  const pendingScrollTab = useRef<number | null>(null);
  const handles = useRef<Handles>({});
  const scroll = useRef<{ ve: CS.UnityEngine.UIElements.ScrollView } | null>(
    null,
  );

  function send(command: Command) {
    try {
      if (command.action === "tab" && scroll.current) {
        scrollPositions.current[view.tab] = scroll.current.ve.scrollOffset.y;
        pendingScrollTab.current = Number(command.value);
      }
      setView(dispatch(command));
      setFailure("");
    } catch (error) {
      setFailure(String(error));
    }
  }

  useEffect(() => {
    const timer = setInterval(() => {
      try {
        setView(readView());
      } catch (error) {
        setFailure(String(error));
      }
    }, 1000);
    return () => clearInterval(timer);
  }, []);

  useEffect(() => {
    if (scroll.current)
      scroll.current.ve.scrollOffset = new Vector2(
        0,
        scrollPositions.current[view.tab] ?? 0,
      );
  }, [view.tab]);

  useEffect(() => {
    if (view.focusField === "PresetName" && view.focusSerial)
      setPresetsOpen(true);
  }, [view.focusField, view.focusSerial]);

  useEffect(() => {
    if (!view.focusField || !view.focusSerial) return;
    if (view.focusField === "PresetName" && !presetsOpen) return;
    const field = handles.current[view.focusField];
    if (!field) return;
    field.focus();
    scroll.current?.ve.ScrollTo(field.ve);
    if (view.focusField === "FileNameFormat" && view.focusCursor >= 0) {
      const text = field.ve as CS.UnityEngine.UIElements.TextField;
      text.cursorIndex = view.focusCursor;
      text.selectIndex = view.focusCursor;
    }
  }, [view.focusSerial, view.focusField, view.focusCursor, presetsOpen]);

  function insertVariable(label: string) {
    const option = view.variables.find((item) => item.label === label);
    if (!option) return;
    const input = handles.current.FileNameFormat?.ve as
      | CS.UnityEngine.UIElements.TextField
      | undefined;
    const start = input ? Math.min(input.cursorIndex, input.selectIndex) : 0;
    const end = input ? Math.max(input.cursorIndex, input.selectIndex) : 0;
    send({ action: "insert-variable", value: option.id, start, end });
  }

  function field(control: Control) {
    return (
      <Field
        key={control.key}
        control={control}
        send={send}
        handles={handles.current}
      />
    );
  }

  function row(keys: string[], controls = view.controls) {
    const available = keys
      .map((key) => controls.find((control) => control.key === key))
      .filter((control): control is Control => !!control);
    if (!available.length) return null;
    return (
      <div
        key={keys.join("-")}
        class={available.length > 1 ? "orbit-row" : "orbit-single"}
      >
        {available.map((control, index) => (
          <div
            key={control.key}
            class={`orbit-cell orbit-cell-${control.kind}${index ? " orbit-cell-next" : ""}`}
          >
            {field(control)}
          </div>
        ))}
      </div>
    );
  }

  const output = [
    ...view.controls.filter((control) =>
      [
        "OutputDirectory",
        "browse-output",
        "output-folder-help",
        "storage",
      ].includes(control.key),
    ),
    ...view.footer,
  ];
  const assigned = new Set(
    sections[view.tab].flatMap((section) => section.keys.flat()),
  );
  for (const control of output) assigned.add(control.key);
  assigned.add("help");
  assigned.add("visible-components");
  assigned.add("PresetName");
  assigned.add("preset-save");

  return (
    <div class="orbit-overlay" picking-mode={PickingMode.Ignore}>
      <div class="orbit-panel" picking-mode={PickingMode.Position}>
        <div class="orbit-header">
          <image
            class="orbit-logo"
            image={logo}
            scale-mode={ScaleMode.ScaleToFit}
            picking-mode={PickingMode.Ignore}
          />
          <div class="orbit-heading">
            <label class="orbit-brand" text="OrbitRender" />
            <label
              class="orbit-title"
              text={view.title}
              enable-rich-text={false}
            />
          </div>
          {view.controls.filter((control) => control.key === "help").map(field)}
          <ActionButton
            class="orbit-action orbit-close"
            text={view.closeLabel}
            onClick={closeOverlay}
          />
        </div>
        <div class="orbit-tabs">
          {[0, 1, 4, 2, 3].map((index) => (
            <ActionButton
              key={index}
              class={`orbit-action orbit-tab${index === view.tab ? " orbit-selected" : ""}`}
              text={view.tabs[index]}
              onClick={() => send({ action: "tab", value: index })}
            />
          ))}
        </div>
        <scrollview ref={scroll} class="orbit-content">
          <div
            class="orbit-content-body"
            onGeometryChanged={() => {
              if (pendingScrollTab.current !== view.tab || !scroll.current)
                return;
              setTimeout(() => {
                if (pendingScrollTab.current !== view.tab || !scroll.current)
                  return;
                scroll.current.ve.scrollOffset = new Vector2(
                  0,
                  scrollPositions.current[view.tab] ?? 0,
                );
                pendingScrollTab.current = null;
              }, 0);
            }}
          >
            {sections[view.tab].map((section) => (
              <div key={section.label} class="orbit-section">
                <div class="orbit-section-heading">
                  <label
                    class="orbit-section-title"
                    text={view.sectionLabels[section.label]}
                    enable-rich-text={false}
                  />
                  {section.label === 0 && (
                    <ActionButton
                      class="orbit-action orbit-inline-action orbit-preset-toggle"
                      text={
                        view.controls.find(
                          (control) => control.key === "preset-save",
                        )?.label ?? ""
                      }
                      onClick={() => setPresetsOpen(!presetsOpen)}
                    />
                  )}
                </div>
                {section.keys.map((key) =>
                  row(typeof key === "string" ? [key] : key),
                )}
                {section.label === 0 && presetsOpen && (
                  <div class="orbit-preset-form">
                    {row(["PresetName", "preset-save"])}
                  </div>
                )}
              </div>
            ))}
            {view.controls
              .filter((control) => !assigned.has(control.key))
              .map(field)}
            {view.tab === 3 && (
              <div class="orbit-actions orbit-queue-add">
                {view.actions
                  .filter((action) => action.key.startsWith("queue-add-"))
                  .map(field)}
              </div>
            )}
            {view.queue.map((item) => (
              <div key={item.id} class="orbit-queue-item">
                <label
                  class="orbit-note"
                  text={item.caption}
                  enable-rich-text={false}
                />
                {item.error && (
                  <label
                    class="orbit-error"
                    text={item.error}
                    enable-rich-text={false}
                  />
                )}
                {item.output && (
                  <label
                    class="orbit-note"
                    text={item.output}
                    enable-rich-text={false}
                  />
                )}
                <div class="orbit-actions">
                  <ActionButton
                    class="orbit-action"
                    text={view.queueLabels[0]}
                    disabled={!item.movable}
                    onClick={() => send({ action: "queue-up", id: item.id })}
                  />
                  <ActionButton
                    class="orbit-action"
                    text={view.queueLabels[1]}
                    disabled={!item.movable}
                    onClick={() => send({ action: "queue-down", id: item.id })}
                  />
                  <ActionButton
                    class="orbit-action"
                    text={view.queueLabels[2]}
                    disabled={!item.removable}
                    onClick={() =>
                      send({ action: "queue-remove", id: item.id })
                    }
                  />
                  {item.canOpen && (
                    <ActionButton
                      class="orbit-action"
                      text={view.queueLabels[3]}
                      onClick={() =>
                        send({ action: "queue-open", id: item.id })
                      }
                    />
                  )}
                </div>
              </div>
            ))}
            {view.tab === 4 && (
              <div class="orbit-output">
                <div class="orbit-section">
                  <label
                    class="orbit-section-title"
                    text={view.sectionLabels[3]}
                    enable-rich-text={false}
                  />
                  {row(["Container"], output)}
                  {row(["OutputDirectory", "browse-output"], output)}
                  {row(["output-folder-help"], output)}
                  {row(["FileNameFormat"], output)}
                  {row(["filename-preview"], output)}
                  {row(["filename-help"], output)}
                  {view.filenameHelp && (
                    <div>
                      <dropdownfield
                        key={`variables-${view.revision}`}
                        class="orbit-field orbit-select"
                        label={view.variableLabel}
                        value={view.variableLabel}
                        choices={[
                          view.variableLabel,
                          ...view.variables.map((item) => item.label),
                        ]}
                        onValueChanged={(event) =>
                          insertVariable(event.newValue)
                        }
                      />
                      {view.filenameHelpText.map((text) => (
                        <label
                          key={text}
                          class="orbit-note"
                          text={text}
                          enable-rich-text={false}
                        />
                      ))}
                    </div>
                  )}
                </div>
                <div class="orbit-section">
                  <label
                    class="orbit-section-title"
                    text={view.sectionLabels[11]}
                  />
                  {row(["storage"], output)}
                </div>
                <div class="orbit-section orbit-defaults">
                  <label
                    class="orbit-section-title"
                    text={view.sectionLabels[10]}
                  />
                  {row(["SaveAsDefault"], output)}
                  {view.actions
                    .filter((control) => control.key === "save-default")
                    .map(field)}
                </div>
              </div>
            )}
          </div>
        </scrollview>
        {(failure || view.message) && (
          <label
            class={`${failure || view.messageIsError ? "orbit-error" : "orbit-note"} orbit-message`}
            text={failure || view.message}
            enable-rich-text={false}
          />
        )}
        <div class="orbit-footer">
          <label
            class="orbit-summary"
            text={view.summary ?? ""}
            enable-rich-text={false}
          />
          <div class="orbit-actions orbit-render-actions">
            {view.actions
              .filter((action) => action.key.startsWith("render-"))
              .map((action, index) => (
                <ActionButton
                  key={action.key}
                  class={`orbit-action${index === 0 ? " orbit-primary" : ""}`}
                  text={action.label}
                  disabled={action.disabled}
                  tooltip={
                    action.key === "render-selection" ? view.selectionHint : ""
                  }
                  onClick={() => send({ action: action.action })}
                />
              ))}
          </div>
        </div>
      </div>
    </div>
  );
}

const root = document.body;
if (!root) throw new Error("OrbitRender requires a runtime OneJS UIDocument.");
root.ve.pickingMode = PickingMode.Ignore;
const logo = document._doc.loadImage("logo.png");
if (!logo) throw new Error("OrbitRender logo.png could not be loaded.");
document.addRuntimeUSS(styles);
document.addRuntimeUSS(darkStyles);
render(<Overlay />, root);
