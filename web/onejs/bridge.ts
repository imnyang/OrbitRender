export interface Option {
  id: string;
  label: string;
}
export interface Control {
  key: string;
  kind: "text" | "toggle" | "select" | "slider" | "note" | "button";
  label: string;
  value: string | number | boolean | null;
  error: string;
  action: string;
  disabled: boolean;
  options: Option[];
  min: number;
  max: number;
}
export interface QueueRow {
  id: string;
  caption: string;
  error: string | null;
  output: string | null;
  movable: boolean;
  removable: boolean;
  canOpen: boolean;
}
export interface ExportView {
  tab: number;
  revision: number;
  focusSerial: number;
  focusField: string;
  focusCursor: number;
  title: string;
  summary: string;
  selectionHint: string;
  closeLabel: string;
  message: string;
  messageIsError: boolean;
  tabs: string[];
  sectionLabels: string[];
  controls: Control[];
  footer: Control[];
  actions: Control[];
  queue: QueueRow[];
  queueLabels: string[];
  filenameHelp: boolean;
  variableLabel: string;
  variables: Option[];
  filenameHelpText: string[];
}
export interface Command {
  action: string;
  key?: string;
  value?: string | number | boolean;
  id?: string;
  start?: number;
  end?: number;
}
declare const orbitRender: {
  GetView(): string;
  Dispatch(json: string): string;
  Close(): void;
};
export const readView = (): ExportView => JSON.parse(orbitRender.GetView());
export const dispatch = (command: Command): ExportView =>
  JSON.parse(orbitRender.Dispatch(JSON.stringify(command)));
export const closeOverlay = () => orbitRender.Close();
