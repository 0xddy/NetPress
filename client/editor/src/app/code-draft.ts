import type { UiStore } from "./ui";

type CodeDraft = { apply: (focusError: boolean) => boolean; pending: () => boolean };
const drafts = new WeakMap<UiStore, CodeDraft>();

/** 同一个编辑器的代码视图与保存、预览和模式切换共用当前输入。 */
export function registerCodeDraft(ui: UiStore, draft: CodeDraft): () => void {
  drafts.set(ui, draft);
  return () => { if (drafts.get(ui) === draft) drafts.delete(ui); };
}

export function flushCodeDraft(ui: UiStore): boolean {
  return drafts.get(ui)?.apply(true) ?? true;
}

export function hasCodeDraft(ui: UiStore): boolean {
  return drafts.get(ui)?.pending() ?? false;
}
