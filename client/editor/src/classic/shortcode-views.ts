// 经典编辑器短代码可视化 NodeView 与 6 项编辑器交互边界：
// 1. 跳出容器（末段空段 Enter / Mod-Enter / Mod-Shift-Enter）
// 2. 首段开头 Backspace 防误删付费内容
// 3. 完整撤销/重做栈（closeHistory 离散边界）
// 4. 选中正文原地包裹（保留富文本、跨块拆分、防嵌套）
// 5. 粘贴与拖放防嵌套（在容器内剥除内层容器外壳）
// 6. 剪贴板纯文本序列化与 NodeView 选区/IME 隔离。

import { __ } from "@netpress/editor-sdk";
import { GapCursor } from "prosemirror-gapcursor";
import { closeHistory } from "prosemirror-history";
import { Fragment, Slice, type Node as PmNode, type ResolvedPos } from "prosemirror-model";
import { NodeSelection, Selection, TextSelection, type Command, type EditorState } from "prosemirror-state";
import { findWrapping } from "prosemirror-transform";
import type { EditorView, NodeView, NodeViewConstructor, ViewMutationRecord } from "prosemirror-view";
import { serializeFragment } from "./html";
import { schema } from "./schema";
import {
  formatShortcodeAtom,
  getRegisteredShortcodeSpec,
  normalizeShortcodeAttrs,
  shortcodeAttrsEqual,
  type ClassicEditorHandle,
  type ClassicShortcodeActionResult,
  type ClassicShortcodeAtomView,
  type ClassicShortcodeContainerHeaderView,
  type ClassicShortcodeRenderContext,
  type ClassicShortcodeViewSpec,
} from "./shortcodes";

/** NodeView 与命令需要的编辑器宿主桥接。 */
export interface ShortcodeViewHost {
  getView(): EditorView | null;
  getHandle(): ClassicEditorHandle;
  isReadonly(): boolean;
  trackView(refresh: () => void): () => void;
}

const STOP_BUBBLE = (event: Event): void => {
  event.stopPropagation();
};

function formatAttrSummary(
  attrs: Readonly<Record<string, string>>,
  args: readonly string[],
): string {
  const parts: string[] = [];
  for (const arg of args) {
    if (arg) parts.push(arg);
  }
  for (const [k, v] of Object.entries(attrs)) {
    parts.push(`${k}="${v}"`);
  }
  return parts.join(" ");
}

function isInteractiveElement(target: EventTarget | null): boolean {
  return (
    target instanceof Element &&
    target.closest("button, a, input, select, textarea, [role='button'], [data-np-sc-interactive]") !==
      null
  );
}

function createActionHelpers(
  host: ShortcodeViewHost,
  expectedTypeName: "shortcode_atom" | "shortcode_container",
  getNode: () => PmNode,
  getPos: () => number | undefined,
  focusBody?: () => boolean,
) {
  const resolveTarget = (): { view: EditorView; pos: number; live: PmNode } | null => {
    const view = host.getView();
    const pos = getPos();
    if (view === null || pos === undefined || host.isReadonly()) {
      return null;
    }

    const live = view.state.doc.nodeAt(pos);
    if (!live || live.type.name !== expectedTypeName) {
      return null;
    }

    return { view, pos, live };
  };

  const updateAttrs = (nextAttrs: Readonly<Record<string, string | null | undefined>>): boolean => {
    const target = resolveTarget();
    if (!target) {
      return false;
    }

    const current = (target.live.attrs["attrs"] as Record<string, string>) ?? {};
    const merged: Record<string, string | null | undefined> = { ...current };
    for (const [rawKey, value] of Object.entries(nextAttrs)) {
      const key = rawKey.trim().toLowerCase();
      if (!/^[\p{L}\p{N}_-]+$/u.test(key)) continue;
      if (value === null || value === undefined) delete merged[key];
      else merged[key] = value;
    }

    const clean = normalizeShortcodeAttrs(merged);
    if (shortcodeAttrsEqual(current, clean)) {
      return true;
    }

    const { view, pos, live } = target;
    const nextNodeAttrs =
      expectedTypeName === "shortcode_atom"
        ? { ...live.attrs, attrs: clean, raw: "" }
        : { ...live.attrs, attrs: clean, openRaw: "" };

    view.dispatch(closeHistory(view.state.tr).setNodeMarkup(pos, undefined, nextNodeAttrs));
    view.dispatch(closeHistory(view.state.tr));
    return true;
  };

  const unwrap = (): boolean => {
    const target = resolveTarget();
    if (!target || expectedTypeName !== "shortcode_container") {
      return false;
    }

    const { view, pos, live } = target;
    const tr = closeHistory(view.state.tr).replaceWith(pos, pos + live.nodeSize, live.content);
    const anchor = Math.min(pos + 1, tr.doc.content.size);
    tr.setSelection(Selection.near(tr.doc.resolve(anchor), 1));
    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr));
    view.focus();
    return true;
  };

  const remove = (): boolean => {
    const target = resolveTarget();
    if (!target) {
      return false;
    }

    const { view, pos, live } = target;
    const paragraphType = schema.nodes["paragraph"]!;
    let tr = closeHistory(view.state.tr);
    if (view.state.doc.childCount === 1 && pos === 0) {
      tr = tr.replaceWith(0, live.nodeSize, paragraphType.create());
      tr.setSelection(TextSelection.create(tr.doc, 1));
    } else {
      tr = tr.delete(pos, pos + live.nodeSize);
      const safePos = Math.min(pos, tr.doc.content.size);
      tr.setSelection(Selection.near(tr.doc.resolve(safePos), 1));
    }

    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr));
    view.focus();
    return true;
  };

  const selectNode = (): boolean => {
    const view = host.getView();
    const pos = getPos();
    if (view === null || pos === undefined) {
      return false;
    }

    const live = view.state.doc.nodeAt(pos);
    if (!live || live.type.name !== expectedTypeName) {
      return false;
    }

    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    view.focus();
    return true;
  };

  const makeContext = (): ClassicShortcodeRenderContext => {
    const node = getNode();
    return {
      tag: String(node.attrs["tag"] ?? ""),
      kind: expectedTypeName === "shortcode_atom" ? "atom" : "container",
      attrs: { ...((node.attrs["attrs"] as Record<string, string>) ?? {}) },
      args: [...((node.attrs["args"] as string[]) ?? [])],
      ...(expectedTypeName === "shortcode_atom"
        ? { raw: String(node.attrs["raw"] ?? "") }
        : { openRaw: String(node.attrs["openRaw"] ?? "") }),
      editor: host.getHandle(),
      readonly: host.isReadonly(),
      updateAttrs,
      unwrap,
      remove,
      selectNode,
      focusContent: focusBody ?? selectNode,
    };
  };

  return { makeContext };
}

function buildFallbackAtom(ctx: ClassicShortcodeRenderContext): HTMLElement {
  const card = document.createElement("div");
  card.className = "npc-sc-atom__fallback";
  const badge = document.createElement("span");
  badge.className = "npc-sc-badge";
  badge.textContent = `[${ctx.tag}]`;
  const summary = document.createElement("span");
  summary.className = "npc-sc-summary";
  summary.textContent = formatAttrSummary(ctx.attrs, ctx.args);
  card.append(badge, summary);

  if (!ctx.readonly) {
    const actions = document.createElement("div");
    actions.className = "npc-sc-actions";
    const del = document.createElement("button");
    del.type = "button";
    del.className = "npc-sc-action npc-sc-action--danger";
    del.textContent = __("Common.Delete");
    del.addEventListener("click", (event) => {
      event.preventDefault();
      ctx.remove();
    });
    actions.append(del);
    card.append(actions);
  }

  return card;
}

function buildFallbackContainerHeader(ctx: ClassicShortcodeRenderContext): HTMLElement {
  const row = document.createElement("div");
  row.className = "npc-sc-container__fallback";
  const meta = document.createElement("div");
  meta.className = "npc-sc-container__meta";
  const badge = document.createElement("span");
  badge.className = "npc-sc-badge";
  badge.textContent = `[${ctx.tag}]`;
  const summary = document.createElement("span");
  summary.className = "npc-sc-summary";
  summary.textContent = formatAttrSummary(ctx.attrs, ctx.args);
  meta.append(badge, summary);

  const actions = document.createElement("div");
  actions.className = "npc-sc-actions";

  const unwrapBtn = document.createElement("button");
  unwrapBtn.type = "button";
  unwrapBtn.className = "npc-sc-action";
  unwrapBtn.dataset["npScAction"] = "unwrap";
  unwrapBtn.textContent = __("BlockToolbar.Ungroup");
  unwrapBtn.disabled = ctx.readonly;
  unwrapBtn.addEventListener("click", (event) => {
    event.preventDefault();
    ctx.unwrap();
  });

  const delBtn = document.createElement("button");
  delBtn.type = "button";
  delBtn.className = "npc-sc-action npc-sc-action--danger";
  delBtn.dataset["npScAction"] = "remove";
  delBtn.textContent = __("Common.Delete");
  delBtn.disabled = ctx.readonly;
  delBtn.addEventListener("click", (event) => {
    event.preventDefault();
    ctx.remove();
  });

  actions.append(unwrapBtn, delBtn);
  row.append(meta, actions);
  return row;
}

/** 创建 `shortcode_atom` 的宿主 NodeView 构造器。 */
export function createShortcodeAtomNodeView(host: ShortcodeViewHost): NodeViewConstructor {
  return (initial, _view, getPos): NodeView => {
    let node = initial;
    let rendered: ClassicShortcodeAtomView | null = null;
    let renderedTag = "";
    let mountedSpec: ClassicShortcodeViewSpec | undefined;
    let lastReadonly = host.isReadonly();

    const dom = document.createElement("div");
    dom.className = "npc-sc-atom";
    dom.contentEditable = "false";
    dom.dataset["npScAtom"] = "";
    dom.dataset["npScTag"] = String(node.attrs["tag"] ?? "");
    dom.addEventListener("input", STOP_BUBBLE);
    dom.addEventListener("change", STOP_BUBBLE);

    const { makeContext } = createActionHelpers(host, "shortcode_atom", () => node, getPos);

    const mountInner = (): void => {
      rendered?.destroy?.();
      rendered = null;
      const ctx = makeContext();
      const spec = getRegisteredShortcodeSpec(ctx.tag);
      mountedSpec = spec;
      renderedTag = ctx.tag;
      lastReadonly = ctx.readonly;
      dom.dataset["npScTag"] = ctx.tag;
      if (spec?.kind === "atom" && spec.renderAtom) {
        rendered = spec.renderAtom(ctx);
        dom.replaceChildren(rendered.dom);
      } else {
        dom.replaceChildren(buildFallbackAtom(ctx));
      }
    };

    const syncInner = (): void => {
      const ctx = makeContext();
      if (rendered?.update && renderedTag === ctx.tag && rendered.update(ctx)) {
        lastReadonly = ctx.readonly;
        return;
      }
      mountInner();
    };

    mountInner();
    const untrack = host.trackView(() => {
      const currentSpec = getRegisteredShortcodeSpec(String(node.attrs["tag"] ?? ""));
      const currentReadonly = host.isReadonly();
      if (currentSpec === mountedSpec && currentReadonly === lastReadonly) {
        return;
      }
      mountInner();
    });

    return {
      dom,
      update(next: PmNode) {
        if (next.type !== node.type || next.attrs["tag"] !== node.attrs["tag"]) {
          return false;
        }

        const changed =
          next.attrs["raw"] !== node.attrs["raw"] ||
          next.attrs["paired"] !== node.attrs["paired"] ||
          !shortcodeAttrsEqual(
            next.attrs["attrs"] as Record<string, string>,
            node.attrs["attrs"] as Record<string, string>,
          ) ||
          JSON.stringify(next.attrs["args"]) !== JSON.stringify(node.attrs["args"]) ||
          host.isReadonly() !== lastReadonly;
        node = next;
        if (changed) {
          syncInner();
        }
        return true;
      },
      selectNode() {
        dom.classList.add("ProseMirror-selectednode");
      },
      deselectNode() {
        dom.classList.remove("ProseMirror-selectednode");
      },
      stopEvent: (event: Event) => isInteractiveElement(event.target),
      ignoreMutation: () => true,
      destroy() {
        untrack();
        rendered?.destroy?.();
        rendered = null;
      },
    };
  };
}

/** 创建 `shortcode_container` 的宿主 NodeView 构造器（顶栏隔离 + 正文 contentDOM 直编）。 */
export function createShortcodeContainerNodeView(host: ShortcodeViewHost): NodeViewConstructor {
  return (initial, _view, getPos): NodeView => {
    let node = initial;
    let headerView: ClassicShortcodeContainerHeaderView | null = null;
    let mountedSpec: ClassicShortcodeViewSpec | undefined;
    let appliedClasses: string[] = [];
    let lastReadonly = host.isReadonly();

    const dom = document.createElement("div");
    dom.className = "npc-sc-container";
    dom.dataset["npScContainer"] = "";
    dom.dataset["npScTag"] = String(node.attrs["tag"] ?? "");

    const head = document.createElement("div");
    head.className = "npc-sc-container__head";
    head.contentEditable = "false";
    head.addEventListener("input", STOP_BUBBLE);
    head.addEventListener("change", STOP_BUBBLE);

    const body = document.createElement("div");
    body.className = "npc-sc-container__body";
    body.dataset["npScBody"] = "";

    dom.append(head, body);

    const applyCustomClasses = (rawClassName?: string): void => {
      for (const cls of appliedClasses) {
        dom.classList.remove(cls);
      }
      appliedClasses = (rawClassName ?? "")
        .split(/\s+/)
        .map((c) => c.trim())
        .filter((c) => c.length > 0 && c !== "npc-sc-container" && c !== "ProseMirror-selectednode");
      for (const cls of appliedClasses) {
        dom.classList.add(cls);
      }
    };

    const focusBody = (): boolean => {
      const view = host.getView();
      const pos = getPos();
      if (view === null || pos === undefined) {
        return false;
      }

      const live = view.state.doc.nodeAt(pos);
      if (!live || live.type !== schema.nodes["shortcode_container"]) {
        return false;
      }

      const targetPos = Math.min(pos + 2, pos + live.nodeSize - 1);
      view.dispatch(
        view.state.tr.setSelection(Selection.near(view.state.doc.resolve(targetPos), 1)),
      );
      view.focus();
      return true;
    };

    const { makeContext } = createActionHelpers(
      host,
      "shortcode_container",
      () => node,
      getPos,
      focusBody,
    );

    const mountHeader = (): void => {
      headerView?.destroy?.();
      headerView = null;
      const ctx = makeContext();
      const spec = getRegisteredShortcodeSpec(ctx.tag);
      mountedSpec = spec;
      lastReadonly = ctx.readonly;
      dom.dataset["npScTag"] = ctx.tag;
      if (spec?.kind === "container" && spec.renderContainerHeader) {
        headerView = spec.renderContainerHeader(ctx);
        applyCustomClasses(headerView.className);
        head.replaceChildren(headerView.dom);
      } else {
        applyCustomClasses(undefined);
        head.replaceChildren(buildFallbackContainerHeader(ctx));
      }
    };

    const syncHeader = (): void => {
      const ctx = makeContext();
      if (headerView?.update && headerView.update(ctx)) {
        applyCustomClasses(headerView.className);
        lastReadonly = ctx.readonly;
        return;
      }
      mountHeader();
    };

    mountHeader();
    const untrack = host.trackView(() => {
      const currentSpec = getRegisteredShortcodeSpec(String(node.attrs["tag"] ?? ""));
      const currentReadonly = host.isReadonly();
      if (currentSpec === mountedSpec && currentReadonly === lastReadonly) {
        return;
      }
      mountHeader();
    });

    return {
      dom,
      contentDOM: body,
      update(next: PmNode) {
        if (next.type !== node.type || next.attrs["tag"] !== node.attrs["tag"]) {
          return false;
        }

        const headerChanged =
          next.attrs["openRaw"] !== node.attrs["openRaw"] ||
          !shortcodeAttrsEqual(
            next.attrs["attrs"] as Record<string, string>,
            node.attrs["attrs"] as Record<string, string>,
          ) ||
          JSON.stringify(next.attrs["args"]) !== JSON.stringify(node.attrs["args"]) ||
          host.isReadonly() !== lastReadonly;

        node = next;
        if (headerChanged) {
          syncHeader();
        }
        return true;
      },
      selectNode() {
        dom.classList.add("ProseMirror-selectednode");
      },
      deselectNode() {
        dom.classList.remove("ProseMirror-selectednode");
      },
      stopEvent: (event: Event) => event.target instanceof Node && head.contains(event.target),
      ignoreMutation(mutation: ViewMutationRecord) {
        if (mutation.type === "selection") {
          return mutation.target instanceof Node && head.contains(mutation.target);
        }

        return mutation.target !== body && !body.contains(mutation.target);
      },
      destroy() {
        untrack();
        headerView?.destroy?.();
        headerView = null;
      },
    };
  };
}

// ───────── 位置判断与 6 项交互边界命令 ─────────

const CONTAINER_NAME = "shortcode_container";
const ATOM_NAME = "shortcode_atom";

/** 判断解析位置是否位于 `shortcode_container` 内部，返回其 depth（通常为 1）或 0。 */
export function containerDepthAt($pos: ResolvedPos): number {
  const containerType = schema.nodes[CONTAINER_NAME]!;
  for (let d = $pos.depth; d >= 1; d--) {
    if ($pos.node(d).type === containerType) {
      return d;
    }
  }
  return 0;
}

/** 判断选区是否触及或处于任意 `shortcode_container` 内部。 */
export function selectionTouchesContainer(state: EditorState): boolean {
  const containerType = schema.nodes[CONTAINER_NAME]!;
  const { selection, doc } = state;
  if (selection instanceof NodeSelection && selection.node.type === containerType) {
    return true;
  }

  if (containerDepthAt(selection.$from) > 0 || containerDepthAt(selection.$to) > 0) {
    return true;
  }

  let found = false;
  doc.nodesBetween(selection.from, selection.to, (node) => {
    if (node.type === containerType) {
      found = true;
      return false;
    }
    return true;
  });
  return found;
}

function insideList($pos: ResolvedPos): boolean {
  const listItem = schema.nodes["list_item"]!;
  for (let d = $pos.depth; d >= 1; d--) {
    if ($pos.node(d).type === listItem) {
      return true;
    }
  }
  return false;
}

/** 边界 1a：在容器末段空段落按 Enter 时跳出容器并在下方建立新段。 */
export const exitShortcodeContainerOnEnter: Command = (state, dispatch, view) => {
  if (view?.composing || !(state.selection instanceof TextSelection) || !state.selection.empty) {
    return false;
  }

  const { $from } = state.selection;
  const depth = containerDepthAt($from);
  if (depth === 0 || insideList($from) || $from.depth !== depth + 1) {
    return false;
  }

  const container = $from.node(depth);
  const paragraphType = schema.nodes["paragraph"]!;
  if (
    $from.parent.type !== paragraphType ||
    $from.parent.content.size > 0 ||
    $from.index(depth) !== container.childCount - 1
  ) {
    return false;
  }

  if (dispatch) {
    let tr = state.tr;
    const afterContainer = $from.after(depth);
    if (container.childCount > 1) {
      tr = tr.delete($from.before($from.depth), $from.after($from.depth));
    }

    const insertPos = tr.mapping.map(afterContainer);
    tr = tr.insert(insertPos, paragraphType.create());
    tr = tr.setSelection(TextSelection.create(tr.doc, insertPos + 1));
    dispatch(tr.scrollIntoView());
  }

  return true;
};

/** 边界 1b：Mod-Enter 从容器任意位置跳出到容器后方新段落。 */
export const exitShortcodeContainerAfter: Command = (state, dispatch) => {
  const { $from } = state.selection;
  const depth = containerDepthAt($from);
  if (depth === 0) {
    return false;
  }

  if (dispatch) {
    const insertPos = $from.after(depth);
    const tr = state.tr.insert(insertPos, schema.nodes["paragraph"]!.create());
    tr.setSelection(TextSelection.create(tr.doc, insertPos + 1));
    dispatch(tr.scrollIntoView());
  }

  return true;
};

/** 边界 1c：Mod-Shift-Enter 从容器任意位置在容器上方新建普通段落。 */
export const exitShortcodeContainerBefore: Command = (state, dispatch) => {
  const { $from } = state.selection;
  const depth = containerDepthAt($from);
  if (depth === 0) {
    return false;
  }

  if (dispatch) {
    const insertPos = $from.before(depth);
    const tr = state.tr.insert(insertPos, schema.nodes["paragraph"]!.create());
    tr.setSelection(TextSelection.create(tr.doc, insertPos + 1));
    dispatch(tr.scrollIntoView());
  }

  return true;
};

/** 边界 2：容器首个段落最开头按 Backspace 时仅在空容器时删除整块，否则阻止误删边界。 */
export const guardShortcodeContainerBackspace: Command = (state, dispatch, view) => {
  if (!(state.selection instanceof TextSelection) || !state.selection.empty) {
    return false;
  }

  const { $from } = state.selection;
  const depth = containerDepthAt($from);
  if (
    depth === 0 ||
    $from.depth !== depth + 1 ||
    $from.index(depth) !== 0 ||
    $from.parent.type !== schema.nodes["paragraph"] ||
    $from.parentOffset !== 0
  ) {
    return false;
  }

  const container = $from.node(depth);
  if (container.childCount === 1 && container.firstChild!.content.size === 0) {
    if (dispatch) {
      const start = $from.before(depth);
      const end = $from.after(depth);
      let tr = closeHistory(state.tr);
      if (state.doc.childCount === 1) {
        tr = tr.replaceWith(start, end, schema.nodes["paragraph"]!.create());
        tr = tr.setSelection(TextSelection.create(tr.doc, 1));
      } else {
        tr = tr.delete(start, end);
        const safePos = Math.max(0, Math.min(start, tr.doc.content.size));
        tr = tr.setSelection(Selection.near(tr.doc.resolve(safePos), -1));
      }
      dispatch(tr.scrollIntoView());
      if (view) {
        view.dispatch(closeHistory(view.state.tr));
      }
    }
    return true;
  }

  // 非空容器首段开头：消费 Backspace，防止一次误按把受保护首段移出或删掉整块。
  return true;
};

/** 在可视化编辑区插入原子短代码卡片。 */
export function insertShortcodeAtomInView(
  view: EditorView,
  tag: string,
  attrs?: Readonly<Record<string, string>>,
  raw?: string,
): boolean {
  const atomType = schema.nodes[ATOM_NAME]!;
  const cleanAttrs = normalizeShortcodeAttrs(attrs);
  const node = atomType.create({
    tag,
    attrs: cleanAttrs,
    args: [],
    raw: raw ?? "",
    paired: false,
    selfClosing: false,
  });

  const { state } = view;
  const { $from, empty } = state.selection;
  const containerD = containerDepthAt($from);
  let tr = closeHistory(state.tr);

  // schema 不允许在列表或引用内部嵌套 shortcode_atom：光标位于嵌套块时，插到所属外层块之后保证可往返。
  if ($from.depth > containerD + 1) {
    const insertAt = $from.after(containerD + 1);
    tr = tr.insert(insertAt, node);
    tr = tr.setSelection(NodeSelection.create(tr.doc, insertAt));
    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr));
    view.focus();
    return true;
  }

  if (
    empty &&
    !(state.selection instanceof GapCursor) &&
    $from.parent.type === schema.nodes["paragraph"] &&
    $from.parent.content.size === 0
  ) {
    const start = $from.before($from.depth);
    const end = $from.after($from.depth);
    tr = tr.replaceWith(start, end, node);
    tr = tr.setSelection(NodeSelection.create(tr.doc, start));
    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr));
    view.focus();
    return true;
  }

  if (!empty && state.selection instanceof NodeSelection) {
    const pos = state.selection.from;
    tr = tr.replaceSelectionWith(node);
    tr = tr.setSelection(NodeSelection.create(tr.doc, Math.min(pos, tr.doc.content.size - node.nodeSize)));
  } else {
    tr = tr.replaceSelectionWith(node);
  }

  view.dispatch(tr.scrollIntoView());
  view.dispatch(closeHistory(view.state.tr));
  view.focus();
  return true;
}

/** 边界 3/4：在可视化编辑区插入新容器或原地包裹选中正文。 */
export function insertOrWrapShortcodeContainerInView(
  view: EditorView,
  tag: string,
  attrs?: Readonly<Record<string, string>>,
  fallbackText?: string,
): ClassicShortcodeActionResult {
  const { state } = view;
  if (selectionTouchesContainer(state)) {
    return { ok: false, reason: "nested" };
  }

  const containerType = schema.nodes[CONTAINER_NAME]!;
  const paragraphType = schema.nodes["paragraph"]!;
  const cleanAttrs = normalizeShortcodeAttrs(attrs);
  const nodeAttrs = { tag, attrs: cleanAttrs, args: [], openRaw: "" };

  const { selection } = state;
  if (selection.empty) {
    const contentText = fallbackText ?? "";
    const initialPara = paragraphType.create(
      null,
      contentText.length > 0 ? schema.text(contentText) : undefined,
    );
    const containerNode = containerType.create(nodeAttrs, [initialPara]);
    const { $from } = selection;
    let tr = closeHistory(state.tr);
    let insertedAt = 0;

    if (selection instanceof GapCursor) {
      insertedAt = selection.from;
      tr = tr.insert(insertedAt, containerNode);
    } else if (
      $from.depth === 1 &&
      $from.parent.type === paragraphType &&
      $from.parent.content.size === 0
    ) {
      insertedAt = $from.before(1);
      tr = tr.replaceWith(insertedAt, $from.after(1), containerNode);
    } else if ($from.depth === 1 && $from.parent.isTextblock) {
      if ($from.parentOffset === 0) {
        insertedAt = $from.before(1);
        tr = tr.insert(insertedAt, containerNode);
      } else if ($from.parentOffset === $from.parent.content.size) {
        insertedAt = $from.after(1);
        tr = tr.insert(insertedAt, containerNode);
      } else {
        const splitAt = $from.pos;
        tr = tr.split(splitAt);
        insertedAt = tr.doc.resolve(splitAt).after(1);
        tr = tr.insert(insertedAt, containerNode);
      }
    } else {
      insertedAt = $from.after(1);
      tr = tr.insert(insertedAt, containerNode);
    }

    const caretPos = Math.min(insertedAt + 2 + contentText.length, tr.doc.content.size);
    tr = tr.setSelection(TextSelection.create(tr.doc, caretPos));
    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr));
    view.focus();
    return { ok: true };
  }

  // 非空选区：计算可精确包裹的顶层块范围。
  if (selection instanceof NodeSelection) {
    const { $from, $to, node } = selection;
    if ($from.depth !== 0 || !node.type.spec.group?.includes("container_block")) {
      return { ok: false, reason: "unsupported-selection" };
    }

    const range = $from.blockRange($to);
    const wrapping = range ? findWrapping(range, containerType, nodeAttrs) : null;
    if (!range || !wrapping) {
      return { ok: false, reason: "unsupported-selection" };
    }

    let tr = closeHistory(state.tr).wrap(range, wrapping);
    tr = tr.setSelection(Selection.near(tr.doc.resolve(Math.min($from.pos + 2, tr.doc.content.size)), 1));
    view.dispatch(tr.scrollIntoView());
    view.dispatch(closeHistory(view.state.tr));
    view.focus();
    return { ok: true };
  }

  const fromPos = selection.from;
  let toPos = selection.to;
  const $origTo = state.doc.resolve(toPos);

  // 终点刚好停在下一顶层块开头（offset === 0）时，不拖入下一块。
  if ($origTo.depth === 1 && $origTo.parentOffset === 0 && toPos > fromPos) {
    toPos = $origTo.before(1);
  } else if ($origTo.depth > 1 && $origTo.parentOffset === 0 && toPos > fromPos) {
    const startOfDepth1 = $origTo.start(1) + ($origTo.depth - 1);
    if (toPos === startOfDepth1) {
      toPos = $origTo.before(1);
    }
  }

  if (toPos <= fromPos) {
    return { ok: false, reason: "unsupported-selection" };
  }

  const $from = state.doc.resolve(fromPos);
  const $to = state.doc.resolve(toPos);

  if ($from.depth > 1 && $from.pos !== $from.start(1) + ($from.depth - 1)) {
    return { ok: false, reason: "unsupported-selection" };
  }
  if ($to.depth > 1 && $to.pos !== $to.end(1) - ($to.depth - 1)) {
    return { ok: false, reason: "unsupported-selection" };
  }

  let tr = closeHistory(state.tr);
  let startEdge = fromPos;
  let endEdge = toPos;

  if ($from.depth === 1 && $from.parent.isTextblock) {
    if ($from.parentOffset === 0) {
      startEdge = $from.before(1);
    } else if ($from.parentOffset === $from.parent.content.size) {
      startEdge = $from.after(1);
    } else {
      tr = tr.split(fromPos);
      const mapped = tr.mapping.map(fromPos, 1);
      startEdge = tr.doc.resolve(mapped).before(1);
    }
  } else if ($from.depth > 1) {
    startEdge = $from.before(1);
  }

  const afterStartStep = tr.steps.length;
  const mappedEndRaw = tr.mapping.map(endEdge, -1);
  const $mappedEnd = tr.doc.resolve(mappedEndRaw);
  if ($mappedEnd.depth === 1 && $mappedEnd.parent.isTextblock) {
    if ($mappedEnd.parentOffset === 0) {
      endEdge = $mappedEnd.before(1);
    } else if ($mappedEnd.parentOffset === $mappedEnd.parent.content.size) {
      endEdge = $mappedEnd.after(1);
    } else {
      const splitEndStep = tr.steps.length;
      tr = tr.split(mappedEndRaw);
      const mapped = tr.mapping.slice(splitEndStep).map(mappedEndRaw, -1);
      endEdge = tr.doc.resolve(mapped).after(1);
    }
  } else if ($mappedEnd.depth > 1) {
    endEdge = $mappedEnd.after(1);
  } else {
    endEdge = mappedEndRaw;
  }

  startEdge = tr.mapping.slice(afterStartStep).map(startEdge, 1);
  if (endEdge <= startEdge) {
    return { ok: false, reason: "unsupported-selection" };
  }

  const range = tr.doc.resolve(startEdge).blockRange(tr.doc.resolve(endEdge));
  const wrapping = range && range.depth === 0 ? findWrapping(range, containerType, nodeAttrs) : null;
  if (!range || !wrapping) {
    return { ok: false, reason: "unsupported-selection" };
  }

  tr = tr.wrap(range, wrapping);
  const focusPos = Math.min(startEdge + 2, tr.doc.content.size);
  tr = tr.setSelection(Selection.near(tr.doc.resolve(focusPos), 1));
  view.dispatch(tr.scrollIntoView());
  view.dispatch(closeHistory(view.state.tr));
  view.focus();
  return { ok: true };
}

/** 边界 5a：判断文档切片中是否包含容器或原子短代码节点。 */
export function sliceContainsShortcode(slice: Slice, kind?: "container" | "atom"): boolean {
  let found = false;
  const walk = (fragment: Fragment): void => {
    fragment.forEach((node) => {
      if (found) return;
      if (
        (kind !== "atom" && node.type.name === CONTAINER_NAME) ||
        (kind !== "container" && node.type.name === ATOM_NAME)
      ) {
        found = true;
        return;
      }
      if (node.content.size > 0) {
        walk(node.content);
      }
    });
  };
  walk(slice.content);
  return found;
}

/** 边界 5b：向容器内部粘贴/拖放时剥除切片中的内层 `shortcode_container` 外壳，保留内部合法块。 */
export function unwrapShortcodeContainersInSlice(slice: Slice): Slice {
  const containerType = schema.nodes[CONTAINER_NAME]!;
  let openStart = slice.openStart;
  let openEnd = slice.openEnd;

  if (openStart > 0 && slice.content.firstChild?.type === containerType) {
    openStart = Math.max(0, openStart - 1);
  }
  if (openEnd > 0 && slice.content.lastChild?.type === containerType) {
    openEnd = Math.max(0, openEnd - 1);
  }

  const unwrapFragment = (fragment: Fragment): Fragment => {
    const items: PmNode[] = [];
    fragment.forEach((node) => {
      if (node.type === containerType) {
        const inner = unwrapFragment(node.content);
        inner.forEach((child) => items.push(child));
      } else if (node.content.size > 0) {
        items.push(node.copy(unwrapFragment(node.content)));
      } else {
        items.push(node);
      }
    });
    return Fragment.fromArray(items);
  };

  return new Slice(unwrapFragment(slice.content), openStart, openEnd);
}

/** 边界 6：复制为纯文本时还原干净的短代码源码（跨段复制保留完整短代码，框内局部选区不泄露外框标签）。 */
export function serializeClipboardText(slice: Slice): string {
  if (!sliceContainsShortcode(slice)) {
    return slice.content.textBetween(0, slice.content.size, "\n\n");
  }

  const containerType = schema.nodes[CONTAINER_NAME]!;
  const atomType = schema.nodes[ATOM_NAME]!;

  const serializeBlocks = (fragment: Fragment, openStart: number, openEnd: number): string => {
    const out: string[] = [];
    const count = fragment.childCount;
    for (let i = 0; i < count; i++) {
      const node = fragment.child(i)!;
      const isOpenLeft = i === 0 && openStart > 0;
      const isOpenRight = i === count - 1 && openEnd > 0;

      if (node.type === containerType) {
        if (isOpenLeft || isOpenRight) {
          const inner = serializeBlocks(
            node.content,
            isOpenLeft ? Math.max(0, openStart - 1) : 0,
            isOpenRight ? Math.max(0, openEnd - 1) : 0,
          );
          if (inner.length > 0) {
            out.push(inner);
          }
        } else {
          out.push(serializeFragment(Fragment.from(node), false));
        }
        continue;
      }

      if (node.type === atomType) {
        out.push(
          formatShortcodeAtom(
            String(node.attrs["tag"] ?? ""),
            (node.attrs["attrs"] as Record<string, string>) ?? {},
            (node.attrs["args"] as string[]) ?? [],
            String(node.attrs["raw"] ?? ""),
            Boolean(node.attrs["paired"]),
            Boolean(node.attrs["selfClosing"]),
          ),
        );
        continue;
      }

      const text = node.isTextblock
        ? node.textBetween(0, node.content.size)
        : Fragment.from(node).textBetween(0, node.nodeSize, "\n\n");
      if (text.length > 0 || node.type.isBlock) {
        out.push(text);
      }
    }

    return out.join("\n\n");
  };

  return serializeBlocks(slice.content, slice.openStart, slice.openEnd);
}
