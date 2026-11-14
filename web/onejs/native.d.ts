export {};

declare global {
  namespace JSX {
    interface Foldout {
      text?: string;
      value?: boolean;
      onValueChanged?: (event: { newValue: boolean }) => void;
    }
  }
}
