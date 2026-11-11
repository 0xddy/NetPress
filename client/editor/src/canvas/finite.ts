/** 有限容器的局部展开态及原子结构命令；浏览选择不进入正文属性。 */
import { __ } from "@netpress/editor-sdk";
import { Fragment, type Node, type Schema } from "prosemirror-model";
import { Plugin, PluginKey, TextSelection, type Command, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { closeHistory, isHistoryTransaction } from "prosemirror-history";
import type { BlockDefinition } from "../schema/definitions";
import { wrapperAttrs } from "../schema/supports";
import { nodeName } from "../schema/schema";
import { DETAILS_SUMMARY, TAB_LABEL } from "../schema/canvas";
import { findById, newId } from "../serialize/ids";
import { parseInline, serializeInline } from "../serialize/inline";
import { bindingsOf } from "../bindings/service";
import { setBlockMarkup } from "./blocks";
import { canInsertByTemplateLock, canInsertChildren, canMoveBlock, canRemoveBlock, hasFixedChildren } from "./locks";
import { blockEditingMode, editingDocument, templateEditingLock, type EditingContext } from "./editing-mode";

interface LocalState { readonly open: ReadonlyMap<string, boolean>; readonly tabs: ReadonlyMap<string, number> }
export const finiteKey = new PluginKey<LocalState>("finite");
const is = (node: Node, name: string) => node.type.name === nodeName(`core/${name}`);
const hasTabPanels = (root: Node) => root.content.content.some(child => is(child, "tab-panels") && child.childCount > 0);
export function finiteBlocked(context: EditingContext, pos: number, structure = false): boolean {
  const doc = editingDocument(context);
  const mode = blockEditingMode(context, pos);
  if (mode === "disabled" || structure && mode === "contentOnly") return true;
  const $pos = doc.resolve(pos + 1);
  for (let depth = $pos.depth; depth > 0; depth--) {
    const node = $pos.node(depth);
    if (node.attrs.lock?.editing === true || structure && templateEditingLock(context, node)) return true;
  }
  return false;
}
export function finiteAncestor(state: EditorState, name: string): { node: Node; pos: number } | null {
  const selected = state.selection;
  const at = state.doc.nodeAt(selected.from);
  if (at && is(at, name)) return { node: at, pos: selected.from };
  for (let d = selected.$from.depth; d > 0; d--) if (is(selected.$from.node(d), name)) return { node: selected.$from.node(d), pos: selected.$from.before(d) };
  return null;
}
export function activeFiniteTab(state: EditorState, root: Node): number {
  let count = 0;
  root.forEach(child => { if (is(child, "tab-panels")) count = child.childCount; });
  const index = finiteKey.getState(state)?.tabs.get(root.attrs.id) ?? root.attrs.activeTabIndex ?? 0;
  return Math.max(0, Math.min(Number.isSafeInteger(index) ? index : 0, Math.max(0, count - 1)));
}
/** 默认项按面板的真实位置读取，不能把编辑器临时浏览的标签误写成默认项。 */
export function finiteTabParent(state: EditorState, id: string): { root: Node; index: number } | null {
  const target = findById(state.doc, id);
  if (!target || !is(target.node, "tab-panel")) return null;
  const $pos = state.doc.resolve(target.pos);
  if ($pos.depth < 2 || !is($pos.parent, "tab-panels")) return null;
  const root = $pos.node($pos.depth - 1);
  return is(root, "tabs") ? { root, index: $pos.index() } : null;
}
/** 默认复选框和重置共用一条历史；执行时重新核对面板归属、绑定和编辑权限。 */
export function finiteDefaultTab(id: string, checked: boolean): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    const parent = finiteTabParent(state, id);
    if (!target || !parent || finiteBlocked(state, target.pos)) return false;
    return finiteAttrs(parent.root.attrs.id, { activeTabIndex: checked ? parent.index : 0 })(state, dispatch, view);
  };
}
/** 按稳定 ID 更新属性；结构锁不阻止普通内容与设置编辑。 */
export function finiteAttrs(id: string, patch: Record<string, unknown>): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (!target || view?.editable === false || finiteBlocked(state, target.pos)) return false;
    if (Object.keys(patch).some(key => bindingsOf(target.node)[key])) return false;
    if (dispatch) {
      const tr = setBlockMarkup(closeHistory(state.tr), target.pos, { ...target.node.attrs, ...patch });
      const level = patch.headingLevel;
      if (is(target.node, "accordion") && typeof level === "number") {
        target.node.forEach((item, itemOffset) => item.forEach((heading, headingOffset) => {
          const pos = target.pos + itemOffset + headingOffset + 2;
          if (is(heading, "accordion-heading") && heading.attrs.level !== level && !bindingsOf(heading).level && !finiteBlocked(state, pos))
            setBlockMarkup(tr, pos, { ...heading.attrs, level });
        }));
      }
      dispatch(tr);
    }
    return true;
  };
}
export function selectFiniteTab(id: string, index: number): Command {
  return (state, dispatch) => {
    if (!findById(state.doc, id)) return false;
    dispatch?.(state.tr.setMeta(finiteKey, { tab: id, index }).setMeta("addToHistory", false));
    return true;
  };
}
export function toggleFinite(id: string): Command {
  return (state, dispatch) => {
    const target = findById(state.doc, id);
    if (!target) return false;
    const local = finiteKey.getState(state)?.open;
    const open = !(local?.get(id) ?? (is(target.node, "details") ? target.node.attrs.showContent === true : target.node.attrs.openByDefault === true));
    const changes: [string, boolean][] = [[id, open]];
    const $pos = state.doc.resolve(target.pos);
    const parent = $pos.parent;
    if (open && is(target.node, "details") && target.node.attrs.name) state.doc.descendants(node => {
      if (is(node, "details") && node.attrs.id !== id && node.attrs.name === target.node.attrs.name) changes.push([node.attrs.id, false]);
    });
    if (is(parent, "accordion") && parent.attrs.autoclose) parent.forEach(item => { if (item.attrs.id !== id) changes.push([item.attrs.id, false]); });
    dispatch?.(state.tr.setMeta(finiteKey, { open: changes }).setMeta("addToHistory", false));
    return true;
  };
}
/** 只用于新插入，导入空容器保持空结构。 */
export function finiteTemplate(schema: Schema, name: string, attrs?: Record<string, unknown> | null): Node | null {
  const make = (name: string, children?: readonly Node[], patch?: Record<string, unknown>) => schema.nodes[nodeName(`core/${name}`)]!.create({ id: newId(), ...patch }, children);
  const paragraph = () => make("paragraph");
  const panel = () => make("tab-panel", [paragraph()]);
  const item = () => make("accordion-item", [make("accordion-heading"), make("accordion-panel", [paragraph()])]);
  if (name === "core/details") return make("details", [schema.nodes[DETAILS_SUMMARY]!.create(), paragraph()], attrs ?? undefined);
  if (name === "core/accordion") return make("accordion", [item()], attrs ?? undefined);
  if (name === "core/accordion-item") { const node = item(); return node.type.create({ ...node.attrs, ...attrs }, node.content); }
  if (name === "core/tabs") return make("tabs", [make("tab-list", [schema.nodes[TAB_LABEL]!.create(), schema.nodes[TAB_LABEL]!.create()]), make("tab-panels", [panel(), panel()])], attrs ?? undefined);
  return null;
}
export type FiniteAction = "add" | "insert-after" | "remove" | "before" | "after";
/** 标签和正文按身份一起移动；一次替换产生一笔撤销，未知属性与绑定随原节点保留。 */
export function finiteStructure(id: string, action: FiniteAction): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (!target || view?.editable === false || finiteBlocked(state, target.pos, true)) return false;
    const root = target.node;
    const tabs = is(root, "tabs");
    if (!tabs && !is(root, "accordion")) return false;
    const children: Node[] = []; root.forEach(child => children.push(child));
    let listIndex = children.findIndex(child => is(child, "tab-list"));
    let panelsIndex = children.findIndex(child => is(child, "tab-panels"));
    const adding = action === "add" || action === "insert-after";
    const completing = tabs && (listIndex < 0 || panelsIndex < 0);
    if (completing) {
      if (!adding || !canInsertByTemplateLock(state, target.pos)) return false;
      if (listIndex < 0) {
        listIndex = panelsIndex < 0 ? children.length : panelsIndex;
        children.splice(listIndex, 0, state.schema.nodes[nodeName("core/tab-list")]!.create({ id: newId() }));
        if (panelsIndex >= 0) panelsIndex++;
      }
      if (panelsIndex < 0) {
        panelsIndex = listIndex + 1;
        children.splice(panelsIndex, 0, state.schema.nodes[nodeName("core/tab-panels")]!.create({ id: newId() }));
      }
    }
    const list = children[listIndex]; const panels = children[panelsIndex];
    if (tabs && bindingsOf(list!).tabs) return false;
    const items: Node[] = []; (tabs ? panels! : root).forEach(child => items.push(child));
    const labels: Node[] = []; list?.forEach(child => labels.push(child));
    // 不齐的旧结构补齐展示配对，已有节点及内容绝不丢弃。
    if (tabs) {
      while (items.length < labels.length) items.push(state.schema.nodes[nodeName("core/tab-panel")]!.create({ id: newId() }));
      while (labels.length < items.length) { const type = state.schema.nodes[TAB_LABEL]!; labels.push(type.create(null, parseInline(state.schema, String(items[labels.length]!.attrs.label ?? ""), type.create()))); }
    }
    let index = tabs ? Math.min(activeFiniteTab(state, root), Math.max(0, items.length - 1)) : items.findIndex(item => { const selected = finiteAncestor(state, "accordion-item"); return selected?.node.attrs.id === item.attrs.id; });
    if (index < 0) index = Math.max(0, items.length - 1);
    const containerPos = tabs ? target.pos + 1 + children.slice(0, panelsIndex).reduce((sum, n) => sum + n.nodeSize, 0) : target.pos;
    const itemPos = containerPos + 1 + items.slice(0, index).reduce((sum, n) => sum + n.nodeSize, 0);
    if (adding) {
      if (!completing && !canInsertChildren(state, containerPos)) return false;
      const item = tabs ? state.schema.nodes[nodeName("core/tab-panel")]!.create({ id: newId() }, state.schema.nodes[nodeName("core/paragraph")]!.create()) : finiteTemplate(state.schema, "core/accordion-item")!;
      const insertIndex = action === "add" ? items.length : Math.min(index + 1, items.length);
      items.splice(insertIndex, 0, item); if (tabs) labels.splice(insertIndex, 0, state.schema.nodes[TAB_LABEL]!.create()); index = insertIndex;
    } else if (action === "remove") {
      if ((tabs && items.length <= 1) || !items[index] || !canRemoveBlock(state, itemPos) || !canInsertChildren(state, containerPos)) return false;
      items.splice(index, 1); if (tabs) labels.splice(index, 1); index = Math.min(index, Math.max(0, items.length - 1));
    } else {
      const next = index + (action === "before" ? -1 : 1);
      const nextPos = containerPos + 1 + items.slice(0, next).reduce((sum, n) => sum + n.nodeSize, 0);
      if (!items[next] || !canMoveBlock(state, itemPos) || !canMoveBlock(state, nextPos)) return false;
      [items[index], items[next]] = [items[next]!, items[index]!];
      if (tabs) [labels[index], labels[next]] = [labels[next]!, labels[index]!]; index = next;
    }
    let replacement: Node;
    if (tabs) {
      children[listIndex] = list!.copy(Fragment.fromArray(labels));
      children[panelsIndex] = panels!.copy(Fragment.fromArray(items));
      const defaultId = panels!.maybeChild(root.attrs.activeTabIndex ?? 0)?.attrs.id;
      const activeTabIndex = Math.max(0, items.findIndex(item => item.attrs.id === defaultId));
      replacement = root.type.create({ ...root.attrs, activeTabIndex }, children);
    } else replacement = root.copy(Fragment.fromArray(items));
    if (dispatch) {
      const tr = closeHistory(state.tr).replaceWith(target.pos, target.pos + root.nodeSize, replacement).setMeta("finiteStructure", id);
      if (tabs) tr.setMeta(finiteKey, { tab: id, index });
      const focus = tabs ? target.pos + 2 + children.slice(0, listIndex).reduce((sum, n) => sum + n.nodeSize, 0) + labels.slice(0, index).reduce((sum, n) => sum + n.nodeSize, 0) + 1 : target.pos + 1 + items.slice(0, index).reduce((sum, n) => sum + n.nodeSize, 0) + 2;
      tr.setSelection(TextSelection.near(tr.doc.resolve(Math.min(focus, tr.doc.content.size))));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

export function finitePlugin(definitions: readonly BlockDefinition[]): Plugin {
  return new Plugin<LocalState>({
    key: finiteKey,
    state: {
      init: () => ({ open: new Map(), tabs: new Map() }),
      apply(tr, previous) {
        const meta = tr.getMeta(finiteKey);
        const open = new Map(previous.open); const tabs = new Map(previous.tabs);
        if (meta?.open) for (const [id, value] of meta.open) open.set(id, value);
        if (meta?.tab) tabs.set(meta.tab, meta.index);
        if (!meta?.tab && tr.selectionSet) {
          const $from = tr.selection.$from;
          for (let d = 1; d <= $from.depth; d++) if (is($from.node(d), "tabs") && d + 1 <= $from.depth) {
            const child = $from.node(d + 1);
            if (is(child, "tab-list") || is(child, "tab-panels")) tabs.set($from.node(d).attrs.id, $from.index(d + 1));
          }
        }
        // 删除节点后清理局部状态，撤销仍按存储默认项展示。
        if (tr.docChanged) for (const map of [open, tabs]) for (const id of map.keys()) if (!findById(tr.doc, id)) map.delete(id);
        return { open, tabs };
      },
    },
    props: {
      decorations(state) {
        const local = finiteKey.getState(state)!; const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (node.attrs.id && ["details", "accordion", "accordion-item", "accordion-heading", "accordion-panel", "tabs", "tab-list", "tab-panels", "tab-panel"].some(name => is(node, name)) && finiteBlocked(state, pos)) decorations.push(Decoration.node(pos, pos + node.nodeSize, { contenteditable: "false" }));
          if (is(node, "details") && node.firstChild) decorations.push(Decoration.node(pos + 1, pos + 1 + node.firstChild.nodeSize, { "data-placeholder": node.attrs.placeholder || __("Finite.SummaryPlaceholder"), "aria-label": __("Finite.SummaryHelp") }));
          if (is(node, "details") && bindingsOf(node).summary && node.firstChild) decorations.push(Decoration.node(pos + 1, pos + 1 + node.firstChild.nodeSize, { contenteditable: "false" }));
          if (is(node, "details") || is(node, "accordion-item")) {
            const fallback = is(node, "details") ? node.attrs.showContent : node.attrs.openByDefault;
            const selected = state.selection.from >= pos + 1 + (node.firstChild?.nodeSize ?? 0) && state.selection.to < pos + node.nodeSize;
            const expanded = selected || (local.open.get(node.attrs.id) ?? fallback === true);
            decorations.push(Decoration.node(pos, pos + node.nodeSize, { "data-npe-expanded": String(expanded) }));
          }
          if (is(node, "accordion-heading")) {
            const $pos = state.doc.resolve(pos);
            let accordion: Node | undefined;
            for (let depth = $pos.depth; depth > 0; depth--) {
              const ancestor = $pos.node(depth);
              if (is(ancestor, "accordion")) {
                accordion = ancestor;
                break;
              }
            }
            decorations.push(Decoration.node(pos, pos + node.nodeSize, {
              "data-placeholder": __("Finite.HeadingPlaceholder"),
              "data-icon-position": String(accordion?.attrs.iconPosition ?? node.attrs.iconPosition ?? "right"),
              "data-show-icon": String(accordion?.attrs.showIcon ?? node.attrs.showIcon ?? true),
            }, { accordionHeadingLevel: accordion?.attrs.headingLevel ?? node.attrs.level ?? 3 }));
          }
          if (is(node, "tabs")) {
            const active = activeFiniteTab(state, node);
            node.forEach((child, offset) => {
              if (is(child, "tab-panels")) child.forEach((panel, inner, index) => decorations.push(Decoration.node(pos + offset + inner + 2, pos + offset + inner + 2 + panel.nodeSize, { "data-npe-active": String(index === active) })));
              if (is(child, "tab-list")) {
                const definition = definitions.find(item => item.name === "core/tab-list");
                const appearance = definition ? wrapperAttrs(definition, child.attrs) : null;
                const style = appearance?.style ?? "";
                const classes = (appearance?.class ?? "").split(/\s+/).filter(name => /^has-(?:.*color|background|border)$/.test(name)).join(" ");
                const targetStyle = style.split(";").filter(part => /^\s*(?:color|background|border|padding|box-shadow)/.test(part)).join(";");
                child.forEach((label, inner, index) => decorations.push(Decoration.node(pos + offset + inner + 2, pos + offset + inner + 2 + label.nodeSize, { "class": `wp-block-tab-list__tab ${classes}`, "aria-selected": String(index === active), "data-placeholder": __("Finite.TabTitle"), ...(targetStyle ? { style: targetStyle } : {}), ...(bindingsOf(child).tabs || finiteBlocked(state, pos + offset + 1) ? { contenteditable: "false" } : {}) })));
              }
            });
          }
        });
        return DecorationSet.create(state.doc, decorations);
      },
      handleClick(view, pos, event) {
        const label = event.target instanceof Element ? event.target.closest<HTMLElement>('[role="tab"]') : null;
        if (!label || event.shiftKey) return false;
        const { state } = view;
        const $label = state.doc.resolve(view.posAtDOM(label, 0));
        if ($label.parent.type.name !== TAB_LABEL) return false;
        if (view.editable && label.isContentEditable) {
          // 切换预览和安放光标共用选区，避免先更新装饰时恢复到旧位置。
          const caret = Math.max($label.start(), Math.min(pos, $label.end()));
          view.dispatch(state.tr.setSelection(TextSelection.create(state.doc, caret)).setMeta("addToHistory", false));
          view.focus();
          return true;
        }
        const tabs = $label.node($label.depth - 2);
        selectFiniteTab(tabs.attrs.id, $label.index($label.depth - 1))(state, view.dispatch, view);
        return false;
      },
      handleKeyDown(view, event) {
        const { state } = view; const parent = state.selection.$from.parent;
        if (view.composing || event.isComposing) return false;
        if (parent.type.name === TAB_LABEL && parent.content.size === 0 && (event.key === "Backspace" || event.key === "Delete")) {
          const root = finiteAncestor(state, "tabs");
          if (root) finiteStructure(root.node.attrs.id, "remove")(state, view.dispatch, view);
          return true;
        }
        if (event.key !== "Enter") return false;
        if (is(parent, "accordion-heading")) return true;
        if (parent.type.name === TAB_LABEL) {
          const root = finiteAncestor(state, "tabs");
          if (root && state.selection.$from.parentOffset === parent.content.size) finiteStructure(root.node.attrs.id, "insert-after")(state, view.dispatch, view);
          return true;
        }
        if (parent.type.name !== DETAILS_SUMMARY) return false;
        const details = finiteAncestor(state, "details"); if (!details) return false;
        if (event.shiftKey) return false;
        toggleFinite(details.node.attrs.id)(state, view.dispatch, view); return true;

      },
    },
    filterTransaction(tr, state) {
      if (!tr.docChanged || tr.getMeta("finiteSync")) return true;
      const history = isHistoryTransaction(tr);
      let allowed = true;
      state.doc.descendants((node, pos) => {
        if (!["details", "accordion", "accordion-item", "accordion-heading", "accordion-panel", "tabs", "tab-list", "tab-panels", "tab-panel"].some(name => is(node, name))) return;
        const next = findById(tr.doc, node.attrs.id)?.node;
        if (!history && next?.type === node.type && hasFixedChildren(node) && tr.getMeta("finiteStructure") !== node.attrs.id &&
            (node.childCount !== next.childCount || node.content.content.some((child, index) => {
              const after = next.child(index);
              return after.type !== child.type || after.attrs.id !== child.attrs.id;
            }))) allowed = false;
        // 保留仍存在的标签组的最后一个面板；整组删除、旧空容器和历史恢复仍可用。
        if (!history && next && is(node, "tabs") && is(next, "tabs") && hasTabPanels(node) && !hasTabPanels(next)) allowed = false;
        if (next && !node.content.eq(next.content) && finiteBlocked(state, pos)) allowed = false;
        if (!is(node, "tab-list")) return;
        if (next && !node.content.eq(next.content) && (bindingsOf(node).tabs || finiteBlocked(state, pos))) allowed = false;
      });
      return allowed;
    },
    appendTransaction(transactions, oldState, state) {
      if (!transactions.some(tr => tr.docChanged) || transactions.some(tr => tr.getMeta("finiteSync"))) return null;
      const tr = state.tr;
      state.doc.descendants((root, pos) => {
        if (is(root, "accordion-heading")) root.forEach((inline, offset) => {
          if (inline.type.name === "hard_break") {
            const from = tr.mapping.map(pos + offset + 1);
            tr.replaceWith(from, from + inline.nodeSize, state.schema.text(" "));
          }
        });
        if (!is(root, "tabs")) return;
        let list: Node | null = null; let panels: Node | null = null; let panelsPos = 0;
        root.forEach((child, offset) => { if (is(child, "tab-list")) list = child; if (is(child, "tab-panels")) { panels = child; panelsPos = pos + offset + 1; } });
        if (!list || !panels) return;
        let labels = list as Node;
        const currentPanels = panels as Node;
        const oldRoot = findById(oldState.doc, root.attrs.id)?.node;
        let oldList: Node | null = null; let oldPanels: Node | null = null;
        oldRoot?.forEach(child => { if (is(child, "tab-list")) oldList = child; if (is(child, "tab-panels")) oldPanels = child; });
        if (oldList && oldPanels && !transactions.some(transaction => transaction.getMeta("finiteStructure"))) {
          const before = oldPanels as Node; const previousLabels = oldList as Node;
          const ids = (node: Node) => { const result: unknown[] = []; node.forEach(child => result.push(child.attrs.id)); return result; };
          if (JSON.stringify(ids(before)) !== JSON.stringify(ids(currentPanels))) {
            const helpers: Node[] = [];
            currentPanels.forEach((panel) => {
              let oldIndex = -1; before.forEach((previous, _inner, i) => { if (previous.attrs.id === panel.attrs.id) oldIndex = i; });
              const oldLabel = oldIndex < 0 ? null : previousLabels.maybeChild(oldIndex);
              const helper = state.schema.nodes[TAB_LABEL]!;
              helpers.push(oldLabel ?? helper.create(null, parseInline(state.schema, String(panel.attrs.label ?? ""), helper.create())));
            });
            const replacement = labels.copy(Fragment.fromArray(helpers));
            if (!labels.content.eq(replacement.content)) {
              const location = findById(tr.doc, labels.attrs.id);
              if (location) tr.replaceWith(location.pos + 1, location.pos + labels.nodeSize - 1, replacement.content);
              labels = replacement;
            }
            const previousDefault = before.maybeChild(oldRoot!.attrs.activeTabIndex ?? 0)?.attrs.id;
            let defaultIndex = 0; currentPanels.forEach((panel, _inner, i) => { if (panel.attrs.id === previousDefault) defaultIndex = i; });
            const location = findById(tr.doc, root.attrs.id);
            if (location && root.attrs.activeTabIndex !== defaultIndex) tr.setNodeMarkup(location.pos, undefined, { ...location.node.attrs, activeTabIndex: defaultIndex });
          }
        }
        currentPanels.forEach((panel, offset, index) => {
          const label = labels.maybeChild(index); if (!label || bindingsOf(panel).label) return;
          const html = serializeInline(state.schema, label.content);
          if (panel.attrs.label !== html) tr.setNodeMarkup(tr.mapping.map(panelsPos + offset + 1), undefined, { ...panel.attrs, label: html });
        });
      });
      return tr.docChanged ? tr.setMeta("finiteSync", true) : null;
    },
  });
}
