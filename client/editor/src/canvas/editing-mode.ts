/** 仅内容区段的编辑模式；设计编辑是画布瞬态，不写正文、偏好或撤销记录。 */
import type { Node } from "prosemirror-model";
import { isHistoryTransaction } from "prosemirror-history";
import { EditorState, NodeSelection, Plugin, PluginKey, Selection, TextSelection, type Command } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { Decoration, DecorationSet } from "prosemirror-view";
import { EXTRA_ATTRS, nodeName } from "../schema/schema";
import "./editing-mode.css";

export type EditingContext = Node | { readonly doc: Node; readonly editingState?: EditorState };
export type BlockEditingMode = "default" | "contentOnly" | "disabled";
export interface EditingSection { readonly id: string; readonly node: Node; readonly pos: number }
interface ModeState { readonly sectionId: string | null; readonly isolated: boolean; readonly inlinePatterns: boolean; readonly hasSections: boolean; readonly partContentOnly: boolean; readonly patternFields?: ReadonlySet<string> | undefined }
export const editingModeKey = new PluginKey<ModeState>("npe.editing-mode");
/** 批注面板已获整篇编辑权限；解决/删除只清注解，可更新当前设计范围外的同篇标记。 */
export const NOTE_MARKERS_META = "npe.note-markers";
export function editingDocument(context: EditingContext): Node { return "doc" in context ? context.doc : context; }
function localState(context: EditingContext): ModeState | undefined {
  const state = context instanceof EditorState ? context : "doc" in context ? context.editingState : undefined;
  return state ? editingModeKey.getState(state) : undefined;
}
export function editedSectionId(context: EditingContext): string | null { return localState(context)?.sectionId ?? null; }
export function isTemplatePartContentOnly(context: EditingContext): boolean {
  return localState(context)?.partContentOnly === true;
}
export function setTemplatePartContentOnly(view: EditorView, enabled: boolean): void {
  if (view.isDestroyed || isTemplatePartContentOnly(view.state) === enabled) return;
  view.dispatch(view.state.tr.setMeta(editingModeKey, { partContentOnly: enabled }).setMeta("addToHistory", false));
}
export function sectionMetadata(node: Node): Record<string, unknown> {
  const value: unknown = node.attrs.metadata ?? node.attrs[EXTRA_ATTRS]?.metadata;
  return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : {};
}
function candidate(node: Node, isolated: boolean, inlinePatterns = !isolated): boolean {
  const patternName = sectionMetadata(node).patternName;
  return node.attrs.templateLock === "contentOnly" ||
    !isolated && node.type.name === nodeName("core/template-part") ||
    inlinePatterns && typeof patternName === "string" && !!patternName;
}
export function templateEditingLock(context: EditingContext, node: Node): boolean {
  const active = editedSectionId(context);
  return node.attrs.templateLock === "contentOnly" && (!active || node.attrs.id !== active);
}
function chain(context: EditingContext, pos: number): EditingSection[] {
  const doc = editingDocument(context);
  if (pos < 0 || pos >= doc.content.size) return [];
  // 位置在块之前；向内加一会跳过不含子节点的动态块。
  const resolved = doc.resolve(pos);
  const entries: EditingSection[] = [];
  for (let depth = 1; depth <= resolved.depth; depth++) {
    const node = resolved.node(depth);
    if (node.type.spec.npeBlock || typeof node.attrs.id === "string" && !!node.attrs.id)
      entries.push({ node, pos: resolved.before(depth), id: String(node.attrs.id ?? "") });
  }
  const target = resolved.nodeAfter;
  if (target && (target.type.spec.npeBlock || typeof target.attrs.id === "string" && !!target.attrs.id))
    entries.push({ node: target, pos, id: String(target.attrs.id ?? "") });
  return entries;
}
export function hasExplicitEditingLock(context: EditingContext, pos: number): boolean {
  return chain(context, pos).some(entry => entry.node.attrs.lock?.editing === true);
}
/** 引用内的日期和链接工具只改当前实例的块属性。 */
export function isPatternInstance(state: EditorState): boolean { return !!localState(state)?.patternFields; }
export function editingSection(context: EditingContext, pos: number): EditingSection | null {
  const mode = localState(context);
  return chain(context, pos).find(entry => candidate(entry.node, mode?.isolated ?? false, mode?.inlinePatterns)) ?? null;
}
/** false 模板锁不能解除祖先的内容编辑范围；显式编辑锁仍在设计编辑中生效。 */
export function blockEditingMode(context: EditingContext, pos: number): BlockEditingMode {
  const patternFields = localState(context)?.patternFields;
  const entries = chain(context, pos);
  if (!entries.length) return editedSectionId(context) ? "disabled" : "default";
  if (entries.some(entry => entry.node.attrs.lock?.editing === true)) return "disabled";
  if (patternFields) {
    const entry = entries.at(-1)!;
    const parent = entries.at(-2);
    // 列表项的文字在画布上是第一段，保存时仍属于列表项的内容属性。
    const listText = parent?.node.type.name === nodeName("core/list-item") &&
      entry.node.type.name === nodeName("core/paragraph") && entry.pos === parent.pos + 1;
    return patternFields.has(listText ? parent.id : entry.id) ? "contentOnly" : "disabled";
  }
  const active = editedSectionId(context);
  if (active) return entries.some(entry => entry.id === active) ? "default" : "disabled";
  const mode = localState(context);
  if (mode?.partContentOnly) return entries.at(-1)!.node.type.spec.contentRole === true ? "contentOnly" : "disabled";
  const section = entries.findIndex(entry => candidate(entry.node, mode?.isolated ?? false, mode?.inlinePatterns));
  if (section < 0 || section === entries.length - 1) return "default";
  return entries[entries.length - 1]!.node.type.spec.contentRole === true ? "contentOnly" : "disabled";
}
function byId(doc: Node, id: string): EditingSection | null {
  let found: EditingSection | null = null;
  doc.descendants((node, pos) => {
    if (node.attrs.id === id) found = { id, node, pos };
    return found === null;
  });
  return found;
}
export function hasEditingRestrictions(context: EditingContext): boolean {
  const value = localState(context);
  if (value) return value.hasSections || value.sectionId !== null || value.partContentOnly;
  let found = false;
  editingDocument(context).descendants(node => { found ||= candidate(node, false); return !found; });
  return found;
}
/** 只从外层区段自身进入；同步样板和模板部件继续使用自己的实体编辑入口。 */
export function enterDesignEditing(id: string): Command {
  return (state, dispatch, view) => {
    const target = byId(state.doc, id);
    if (!target || view?.editable === false || isTemplatePartContentOnly(state) || editedSectionId(state) || blockEditingMode(state, target.pos) === "disabled" ||
      [nodeName("core/pattern-ref"), nodeName("core/template-part")].includes(target.node.type.name) || editingSection(state, target.pos)?.id !== id) return false;
    dispatch?.(state.tr.setMeta(editingModeKey, { sectionId: id }).setMeta("addToHistory", false));
    return true;
  };
}
export const exitDesignEditing: Command = (state, dispatch) => {
  if (!editedSectionId(state)) return false;
  dispatch?.(state.tr.setMeta(editingModeKey, { sectionId: null }).setMeta("addToHistory", false));
  return true;
};
function includesSections(doc: Node, isolated: boolean, inlinePatterns: boolean): boolean {
  let found = false;
  doc.descendants(node => { found ||= candidate(node, isolated, inlinePatterns) || node.attrs.lock?.editing === true; return !found; });
  return found;
}
/** 模式只限制作者操作；内容角色是原生块级角色，不凭属性类型发明强写入白名单。 */
export function editingModePlugin(isolated = false, patternFields?: ReadonlySet<string>, inlinePatterns = !isolated, partContentOnly = false): Plugin {
  return new Plugin<ModeState>({
    key: editingModeKey,
    state: {
      init: (_, state) => ({ sectionId: null, isolated, inlinePatterns, patternFields, partContentOnly, hasSections: !!patternFields || includesSections(state.doc, isolated, inlinePatterns) }),
      apply(tr, previous, oldState) {
        const request = tr.getMeta(editingModeKey) as { sectionId?: string | null; partContentOnly?: boolean } | undefined;
        const partMode = request?.partContentOnly ?? previous.partContentOnly;
        let sectionId = partMode ? null : request?.sectionId !== undefined ? request.sectionId : previous.sectionId;
        if (sectionId) {
          const after = byId(tr.doc, sectionId);
          const before = byId(oldState.doc, sectionId);
          if (!after || before && before.node.type !== after.node.type) sectionId = null;
        }
        return { ...previous, sectionId, partContentOnly: partMode, hasSections: !!patternFields || (tr.docChanged ? includesSections(tr.doc, isolated, inlinePatterns) : previous.hasSections) };
      },
    },
    appendTransaction(transactions, _before, state) {
      if (!isTemplatePartContentOnly(state) || !transactions.some(tr => tr.selectionSet || tr.getMeta(editingModeKey))) return null;
      const { selection, doc } = state;
      const at = selection instanceof TextSelection && selection.$from.depth ? selection.$from.before() : selection.from;
      if (blockEditingMode(state, at) !== "disabled") return null;
      let nearest: { node: Node; pos: number } | undefined;
      doc.descendants((node, pos) => {
        if (!node.type.spec.npeBlock || blockEditingMode(state, pos) !== "contentOnly") return;
        if ((!node.isTextblock && !NodeSelection.isSelectable(node)) ||
            nearest && Math.abs(at - nearest.pos) <= Math.abs(at - pos)) return;
        nearest = { node, pos };
      });
      if (!nearest) return null;
      const { node, pos } = nearest;
      const next = node.isTextblock ? Selection.near(doc.resolve(pos + 1), 1) : NodeSelection.create(doc, pos);
      return state.tr.setSelection(next).setMeta("addToHistory", false);
    },
    props: {
      handleKeyDown(view, event) {
        if (event.key === "Escape" && !event.ctrlKey && !event.metaKey && !event.altKey && !event.shiftKey && !event.isComposing && !view.composing && view.hasFocus() && editedSectionId(view.state))
          return exitDesignEditing(view.state, view.dispatch, view);
        return false;
      },
      decorations(state) {
        if (!hasEditingRestrictions(state)) return null;
        const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (!node.type.spec.npeBlock && !(node.isBlock && node.inlineContent)) return;
          const mode = blockEditingMode(state, pos);
          const activeId = editedSectionId(state);
          const active = activeId !== null && node.attrs.id === activeId;
          let inactiveSubtree = mode === "disabled";
          if (inactiveSubtree) node.descendants((child, offset) => {
            if ((child.type.spec.npeBlock || child.inlineContent) && blockEditingMode(state, pos + 1 + offset) !== "disabled") inactiveSubtree = false;
            return inactiveSubtree;
          });
          if (mode !== "default" || active) decorations.push(Decoration.node(pos, pos + node.nodeSize,
            { "data-npe-editing-mode": mode, ...(active ? { "data-npe-edited-section": "true" } : {}),
              ...(mode === "disabled" && node.inlineContent ? { contenteditable: "false", "aria-readonly": "true" } : {}),
              ...(inactiveSubtree ? { inert: "" } : {}) }));
        });
        return DecorationSet.create(state.doc, decorations);
      },
    },
    filterTransaction(tr, state) {
      if (!tr.docChanged || isHistoryTransaction(tr) || tr.getMeta(NOTE_MARKERS_META) === true || !hasEditingRestrictions(state)) return true;
      const after = new Map<string, Node>();
      tr.doc.descendants(node => { if (typeof node.attrs.id === "string" && node.attrs.id) after.set(node.attrs.id, node); });
      let allowed = true;
      state.doc.descendants((node, pos) => {
        if (!allowed) return false;
        if ((!node.type.spec.npeBlock && !node.inlineContent) || blockEditingMode(state, pos) !== "disabled") return;
        const next = typeof node.attrs.id === "string" && node.attrs.id ? after.get(node.attrs.id) : tr.doc.nodeAt(tr.mapping.map(pos, 1));
        // 父区段整体删除仍由父块的结构锁判定，不把内部 disabled 状态反向升级成父块锁。
        if (!next) return;
        if (!node.sameMarkup(next) || (node.inlineContent || node.isAtom) && !node.content.eq(next.content)) allowed = false;
        return allowed;
      });
      return allowed;
    },
  });
}
