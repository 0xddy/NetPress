/** 原版编辑器在 Apple 平台用 Control+Option，在其他平台用 Shift+Alt。 */
export function usesAppleKeyboard(): boolean {
  return typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform);
}

export function isEditorAccessShortcut(event: KeyboardEvent): boolean {
  return event.altKey && !event.metaKey && (usesAppleKeyboard()
    ? event.ctrlKey && !event.shiftKey
    : event.shiftKey && !event.ctrlKey);
}

export function editorAccessKeys(): string {
  return usesAppleKeyboard() ? "Control+Alt" : "Shift+Alt";
}

export function editorAccessLabel(character: string): string {
  return (usesAppleKeyboard() ? "⌃⌥" : "Shift+Alt+") + character;
}
