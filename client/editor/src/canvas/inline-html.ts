/** 区块源码在文档中的原位置编辑。草稿按区块 ID 保存，正文只接收可表示的修改。 */
import { __ } from "@netpress/editor-sdk";
import { NodeSelection, Plugin, PluginKey, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { findById } from "../serialize/ids";
import type { Codec } from "../serialize/json";
import { applyBlockHtml, blockHtmlSource } from "./block-html";

interface Draft {
  readonly original: string;
  readonly clean: string;
  readonly source: string;
  readonly composing: boolean;
  readonly error: "invalid" | "conflict" | null;
}

const key = new PluginKey<ReadonlyMap<string, Draft>>("np-inline-html");

export function htmlDraft(state: EditorState, id: string): Draft | undefined {
  return key.getState(state)?.get(id);
}

export function hasPendingHtml(state: EditorState): boolean {
  return Array.from(key.getState(state)?.values() ?? []).some(
    (draft) => draft.source !== draft.clean || draft.composing,
  );
}

function setDraft(view: EditorView, id: string, draft: Draft | null): void {
  view.dispatch(view.state.tr.setMeta(key, { id, draft }).setMeta("addToHistory", false));
}

export function htmlField(view: EditorView, id: string): HTMLElement | null {
  return (
    Array.from(view.dom.querySelectorAll<HTMLElement>("[data-np-html-for]")).find(
      (el) => el.dataset.npHtmlFor === id,
    ) ?? null
  );
}

function focusSource(view: EditorView, id: string): void {
  const input = htmlField(view, id)?.querySelector("textarea");
  input?.focus({ preventScroll: true });
  input?.scrollIntoView?.({ block: "nearest", inline: "nearest" });
}

function commit(view: EditorView, codec: Codec, id: string): boolean {
  const draft = htmlDraft(view.state, id);
  if (!draft) return true;
  if (draft.composing) return false;
  if (draft.source === draft.clean) return true;
  const result = applyBlockHtml(view, codec, id, draft.original, draft.source);
  if (result !== "ok") {
    if (draft.error !== result) setDraft(view, id, { ...draft, error: result });
    return false;
  }
  const target = findById(view.state.doc, id);
  const original = target && blockHtmlSource(codec, target.node);
  if (original == null) return false;
  setDraft(view, id, { ...draft, original, clean: draft.source, error: null });
  return true;
}

/** 保存、发布和模式切换都先提交源码。错误时把作者带回保留的草稿。 */
export function flushBlockHtml(view: EditorView, codec: Codec, focusError = true): boolean {
  for (const id of key.getState(view.state)?.keys() ?? []) {
    if (!commit(view, codec, id)) {
      if (focusError) focusSource(view, id);
      return false;
    }
  }
  return true;
}

function visual(view: EditorView, id: string): void {
  setDraft(view, id, null);
  const target = findById(view.state.doc, id);
  if (target)
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, target.pos)));
  view.focus();
}

export function toggleBlockHtml(view: EditorView, codec: Codec, id: string): void {
  if (htmlDraft(view.state, id)) {
    if (commit(view, codec, id)) visual(view, id);
    else focusSource(view, id);
    return;
  }
  const target = findById(view.state.doc, id);
  if (!target) return;
  const source = blockHtmlSource(codec, target.node);
  if (source == null) return;
  const draft: Draft = { original: source, clean: source, source, composing: false, error: null };
  view.dispatch(
    view.state.tr
      .setMeta(key, { id, draft })
      .setSelection(NodeSelection.create(view.state.doc, target.pos))
      .setMeta("addToHistory", false),
  );
  queueMicrotask(() => focusSource(view, id));
}

function resize(input: HTMLTextAreaElement): void {
  input.style.height = "auto";
  input.style.height = `${input.scrollHeight}px`;
}

const observers = new WeakMap<HTMLElement, ResizeObserver>();

function widget(view: EditorView, codec: Codec, id: string): HTMLElement {
  const wrapper = document.createElement("div");
  wrapper.className = "npe-block-html";
  wrapper.dataset.npHtmlFor = id;
  wrapper.contentEditable = "false";
  const input = document.createElement("textarea");
  input.className = "npe-block-html__source";
  input.setAttribute("aria-label", __("BlockHtml.Edit"));
  input.spellcheck = false;
  input.rows = 1;
  const message = document.createElement("span");
  message.setAttribute("role", "alert");
  const recovery = document.createElement("button");
  recovery.type = "button";
  recovery.textContent = __("BlockHtml.Discard");
  const feedback = document.createElement("div");
  feedback.className = "npe-block-html__feedback";
  feedback.hidden = true;
  feedback.append(message, recovery);
  wrapper.append(input, feedback);
  input.value = htmlDraft(view.state, id)?.source ?? "";
  input.addEventListener("focus", () => {
    const target = findById(view.state.doc, id);
    if (
      target &&
      (!(view.state.selection instanceof NodeSelection) || view.state.selection.from !== target.pos)
    )
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, target.pos)));
  });
  const changed = (composing?: boolean) => {
    const draft = htmlDraft(view.state, id);
    if (!draft) return;
    setDraft(view, id, {
      ...draft,
      source: input.value,
      composing: composing ?? draft.composing,
      error: null,
    });
    resize(input);
  };
  input.addEventListener("input", () => changed());
  input.addEventListener("compositionstart", () => changed(true));
  input.addEventListener("compositionend", () => {
    changed(false);
    if (document.activeElement !== input) commit(view, codec, id);
  });
  input.addEventListener("blur", () => {
    if (!view.isDestroyed && input.isConnected) commit(view, codec, id);
  });
  recovery.addEventListener("click", () => visual(view, id));
  if (typeof ResizeObserver !== "undefined") {
    let width = -1;
    const observer = new ResizeObserver(([entry]) => {
      if (entry && entry.contentRect.width !== width) {
        width = entry.contentRect.width;
        resize(input);
      }
    });
    observers.set(wrapper, observer);
    observer.observe(wrapper);
  }
  queueMicrotask(() => {
    if (input.isConnected) resize(input);
  });
  return wrapper;
}

export function blockHtmlPlugin(codec: Codec): Plugin<ReadonlyMap<string, Draft>> {
  return new Plugin<ReadonlyMap<string, Draft>>({
    key,
    state: {
      init: () => new Map<string, Draft>(),
      apply(tr, previous) {
        const edit = tr.getMeta(key) as { id: string; draft: Draft | null } | undefined;
        if (!edit && (!tr.docChanged || !previous.size)) return previous;
        const next = new Map(previous);
        if (edit) {
          if (edit.draft) next.set(edit.id, edit.draft);
          else next.delete(edit.id);
        }
        if (tr.docChanged)
          for (const [id, draft] of next) {
            const target = findById(tr.doc, id);
            if (!target) {
              next.delete(id);
              continue;
            }
            if (
              draft.composing ||
              draft.source !== draft.clean ||
              target.node === findById(tr.before, id)?.node
            )
              continue;
            const source = blockHtmlSource(codec, target.node);
            if (source === null) next.delete(id);
            else if (source !== draft.original)
              next.set(id, { ...draft, source, original: source, clean: source, error: null });
          }
        return next;
      },
    },
    props: {
      decorations(state) {
        const entries = key.getState(state);
        if (!entries?.size) return DecorationSet.empty;
        const decorations: Decoration[] = [];
        for (const id of entries.keys()) {
          const target = findById(state.doc, id);
          if (!target) continue;
          decorations.push(
            Decoration.node(target.pos, target.pos + target.node.nodeSize, {
              class: "npe-html-original",
            }),
            Decoration.widget(target.pos, (view) => widget(view, codec, id), {
              key: `source-${id}`,
              side: -1,
              ignoreSelection: true,
              stopEvent: () => true,
              destroy(dom) {
                if (dom instanceof HTMLElement) observers.get(dom)?.disconnect();
              },
            }),
          );
        }
        return DecorationSet.create(state.doc, decorations);
      },
    },
    view(view) {
      return {
        update() {
          for (const [id, draft] of key.getState(view.state) ?? []) {
            const wrapper = htmlField(view, id);
            if (!wrapper) continue;
            const target = findById(view.state.doc, id);
            const original = target && view.nodeDOM(target.pos);
            for (const side of ["left", "right", "wide", "full"]) {
              const name = `align${side}`;
              wrapper.classList.toggle(
                name,
                original instanceof Element && original.classList.contains(name),
              );
            }
            wrapper.classList.toggle(
              "npe-source-active",
              target?.pos === view.state.selection.from,
            );
            const input = wrapper.querySelector("textarea")!;
            if (input.value !== draft.source && !draft.composing) {
              input.value = draft.source;
              resize(input);
            }
            input.setAttribute("aria-invalid", String(!!draft.error));
            const feedback = wrapper.querySelector<HTMLElement>(".npe-block-html__feedback")!;
            feedback.hidden = !draft.error;
            if (draft.error) {
              const msg = feedback.querySelector("span")!;
              const text =
                draft.error === "conflict"
                  ? __("BlockHtml.Conflict")
                  : __("BlockHtml.SourceInvalid");
              if (msg.textContent !== text) msg.textContent = text;
            }
          }
        },
      };
    },
  });
}
