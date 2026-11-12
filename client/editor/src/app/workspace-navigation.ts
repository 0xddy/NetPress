import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Canvas } from "../canvas/create";
import { flushBlockHtml } from "../canvas/inline-html";
import { menuBodyKey, type MenuDraft, type NavigationMenus } from "../navigation-menus";
import { treeToDoc } from "../serialize/json";
import type { PostState, PostStore, SavingKind } from "./post";

/** 独立导航画布直接使用引用导航区块的共享草稿及保存版本。 */
export function connectWorkspaceNavigation(menus: NavigationMenus, draft: MenuDraft, canvas: Canvas, base: PostStore) {
  const { view, codec } = canvas;
  let saving: SavingKind = null;
  let error: string | null = null;
  let version = draft.record.version;
  let projectedBody = draft.body;
  const synchronize = () => {
    if (view.isDestroyed) return;
    const bodyChanged = projectedBody !== draft.body;
    // 画布会补齐内部节点的 ID。先记住已接收的正文，再派发可能同步通知订阅者的事务。
    projectedBody = draft.body;
    if (bodyChanged && menuBodyKey(canvas.getTree()) !== menuBodyKey(projectedBody)) {
      const current = view.state.doc;
      const next = treeToDoc(codec, projectedBody);
      const tr = view.state.tr;
      let start = 0;
      let left = 0;
      let right = 0;
      while (left < current.childCount && left < next.childCount && current.child(left).eq(next.child(left)))
        start += current.child(left++).nodeSize;
      let oldEnd = current.content.size;
      let newEnd = next.content.size;
      while (right < current.childCount - left && right < next.childCount - left) {
        const oldChild = current.child(current.childCount - right - 1);
        const newChild = next.child(next.childCount - right - 1);
        if (!oldChild.eq(newChild)) break;
        oldEnd -= oldChild.nodeSize;
        newEnd -= newChild.nodeSize;
        right++;
      }
      if (oldEnd !== start || newEnd !== start) tr.replaceWith(start, oldEnd, next.content.cut(start, newEnd));
      for (const name of Object.keys(next.attrs)) if (current.attrs[name] !== next.attrs[name]) tr.setDocAttribute(name, next.attrs[name]);
      if (tr.docChanged)
        view.dispatch(tr.setMeta("addToHistory", false).setMeta("workspaceNavigationSync", true).setMeta("navigationMenuSync", true));
    }
    if (version !== draft.record.version) {
      version = draft.record.version;
      view.dispatch(closeHistory(view.state.tr));
    }
  };
  const disconnect = menus.subscribe(synchronize);
  const snapshot = (): PostState => {
    const original = base.get();
    return {
      ...original,
      record: { ...original.record, ...draft.record },
      edits: draft.title === undefined ? {} : { title: draft.title },
      bodyDirty: menus.bodyDirty(draft),
      saving: saving ?? (menus.busy ? "save" : null),
      savedAt: draft.savedAt ?? null,
      error: error ?? original.error,
      conflict: (draft.conflict ?? false) || original.conflict,
    };
  };
  const post: PostStore = {
    ...base,
    get: snapshot,
    current: () => ({ ...snapshot().record, title: draft.title ?? draft.record.title, body: draft.body }),
    edit(edits) {
      if (edits.title === undefined) return;
      if (edits.title === draft.record.title) delete draft.title;
      else draft.title = edits.title;
      menus.notify();
    },
    markBodyChanged: () => menus.editDocument(draft, canvas.getTree()),
    isDirty: () => menus.dirty(draft),
    async save(kind, status) {
      if (saving || menus.busy || !flushBlockHtml(view, codec)) return { ok: false };
      saving = kind;
      error = null;
      try {
        await menus.save(draft, status ?? draft.record.status);
        return { ok: true, status: draft.record.status };
      } catch (reason) {
        error = reason instanceof Error ? reason.message : __("Actions.SavingFailed");
        return { ok: false, message: error };
      } finally {
        saving = null;
        menus.notify();
      }
    },
    async trash() {
      if (saving || menus.busy) return { ok: false };
      base.rebase(draft.record.version);
      const outcome = await base.trash();
      if (outcome.ok) {
        draft.record = { ...draft.record, version: base.get().record.version, status: base.get().record.status };
        menus.discard(draft);
      }
      return outcome;
    },
    clearConflict() {
      draft.conflict = false;
      base.clearConflict();
      menus.notify();
    },
    rebase(value) {
      draft.record = { ...draft.record, version: value };
      post.clearConflict();
    },
    subscribe(listener) {
      const stopMenus = menus.subscribe(listener);
      const stopBase = base.subscribe(listener);
      return () => { stopMenus(); stopBase(); };
    },
  };
  return { post, disconnect };
}
