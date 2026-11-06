import { Plugin, PluginKey, type EditorState } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";

/** 作者偏好只改变画布交互及插入器，不属于正文或撤销历史。 */
export interface CanvasPreferences {
  readonly keepCaretInsideBlock: boolean;
  readonly allowRightClickOverrides: boolean;
  readonly hiddenBlockTypes: readonly string[];
  readonly mostUsedBlocks: boolean;
  readonly scope: string;
}

const DEFAULTS: CanvasPreferences = { keepCaretInsideBlock: false, allowRightClickOverrides: true, hiddenBlockTypes: [], mostUsedBlocks: false, scope: "" };
const key = new PluginKey<CanvasPreferences>("npe-author-preferences");
export const BLOCK_CONTEXT_MENU_EVENT = "npe:block-context-menu";
export interface BlockContextMenuRequest { readonly left: number; readonly top: number; readonly returnFocus: HTMLElement; }
const DIRECTIONS: Readonly<Record<string, "left" | "right" | "up" | "down">> = { ArrowLeft: "left", ArrowRight: "right", ArrowUp: "up", ArrowDown: "down" };

export function canvasPreferences(state?: EditorState): CanvasPreferences {
  return state ? key.getState(state) ?? DEFAULTS : DEFAULTS;
}

export function setCanvasPreferences(view: EditorView, preferences: CanvasPreferences): void {
  const before = canvasPreferences(view.state);
  if (before.keepCaretInsideBlock === preferences.keepCaretInsideBlock && before.allowRightClickOverrides === preferences.allowRightClickOverrides && before.mostUsedBlocks === preferences.mostUsedBlocks &&
    before.scope === preferences.scope && before.hiddenBlockTypes.length === preferences.hiddenBlockTypes.length &&
    before.hiddenBlockTypes.every((name, index) => name === preferences.hiddenBlockTypes[index])) return;
  view.dispatch(view.state.tr.setMeta(key, preferences).setMeta("addToHistory", false));
}

export function canvasPreferencesPlugin(): Plugin<CanvasPreferences> {
  return new Plugin<CanvasPreferences>({
    key,
    state: { init: () => DEFAULTS, apply: (transaction, previous) => (transaction.getMeta(key) as CanvasPreferences | undefined) ?? previous },
    props: {
      handleKeyDown(view, event) {
        if (!view.editable || view.composing || event.isComposing || event.shiftKey ||
          ((event.ctrlKey || event.metaKey) && event.altKey) || !view.state.selection.empty || !canvasPreferences(view.state).keepCaretInsideBlock) return false;
        const direction = DIRECTIONS[event.key];
        return !!direction && view.state.selection.$head.parent.inlineContent && view.endOfTextblock(direction);
      },
    },
  });
}
