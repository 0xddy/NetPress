/** 文章字段借用父画布历史；步骤不改变正文树。 */
import { closeHistory, redo, undo } from "prosemirror-history";
import type { EditorState } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { FieldEdit } from "../bindings/field-edits";
import type { PostTextEditor, PostTextField } from "../post-text";

let sequence = 0;
const groups = new WeakMap<EditorView, { key: string; token: string; time: number; state: EditorState }>();
/** 字段或焦点切换后不把下一次输入并入旧组。 */
export function closePostTextHistory(view: EditorView): void { groups.delete(view); }

export function editPostText(view: EditorView, store: PostTextEditor | undefined, field: PostTextField, value: string): boolean {
  const snapshot = store?.get();
  if (view.isDestroyed || !view.editable || !store || !snapshot || !snapshot[field === "title" ? "editableTitle" : "editableExcerpt"]) return false;
  if (typeof value !== "string") return false;
  if (field === "title") value = value.replace(/[\r\n]+/gu, " ");
  const before = snapshot[field];
  if (before === value) return true;
  const key = store.key + ":" + field;
  const previous = groups.get(view);
  const time = performance.now();
  const same = previous?.key === key && previous.state === view.state && time - previous.time < 500;
  const token = same ? previous.token : `post-text:${++sequence}`;
  let tr = view.state.tr.step(new FieldEdit(key, before, value, "post"));
  if (!same) tr = closeHistory(tr);
  // 本地 history 实现按 composition 合并无正文范围的步骤；字符串令牌与原生 IME 数字标识隔离。
  view.dispatch(tr.setMeta("composition", token));
  groups.set(view, { key, token, time, state: view.state });
  return store.get()?.[field] === value;
}

/** 焦点在宿主文字控件时仍使用文章与正文的共同历史，避免浏览器私有撤销栈分叉。 */
export function postTextHistoryKey(view: EditorView, event: KeyboardEvent): boolean {
  if (view.isDestroyed || event.isComposing || event.keyCode === 229 || event.altKey || !(event.ctrlKey || event.metaKey)) return false;
  const key = event.key.toLowerCase();
  if (key !== "z" && key !== "y") return false;
  event.preventDefault(); event.stopPropagation();
  closePostTextHistory(view);
  (key === "y" || event.shiftKey ? redo : undo)(view.state, view.dispatch, view);
  return true;
}
