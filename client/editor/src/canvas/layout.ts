import { Plugin, type EditorState, type Transaction } from "prosemirror-state";
import type { Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import { isHistoryTransaction } from "prosemirror-history";
import { blockTarget, definitionOf } from "./blocks";
import { effectiveLayout, gridItemCss, layoutStyle, readGridSpan } from "../schema/layout";
import { scopedBlockCss } from "../schema/block-css";
import { scopedElements } from "../schema/elements";
import { viewportStyleCss, type ViewportCssSettings } from "../schema/viewport-css";
import type { Codec } from "../serialize/json";
import { canvasFontSizeProperty, fluidFontSize } from "../schema/typography";
import { canvasViewportCss } from "../schema/canvas-css";

const MAX_TRACK = 2147483647;
const record = (value: unknown): Record<string, unknown> =>
  value && typeof value === "object" && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : {};
const count = (value: unknown): number =>
  typeof value === "number" && Number.isInteger(value) && value > 0 && value <= MAX_TRACK
    ? value
    : 0;
interface Rect {
  column: number;
  row: number;
  right: number;
  bottom: number;
}
function rect(node: Node): Rect | null {
  const position = record(node.attrs.gridPosition);
  const span = record(node.attrs.gridSpan);
  const column = count(position.columnStart),
    row = count(position.rowStart);
  return column && row
    ? {
        column,
        row,
        right: column + (count(span.columnSpan) || 1) - 1,
        bottom: row + (count(span.rowSpan) || 1) - 1,
      }
    : null;
}

/** 按矩形边界跳过已占区间，复杂度与子块数有关，不遍历用户声明的网格面积。 */
function place(
  occupied: readonly Rect[],
  columns: number,
  width: number,
  height: number,
  column = 1,
  row = 1,
): Rect | null {
  while (row <= MAX_TRACK - height + 1) {
    const firstColumn = column;
    const active = occupied.filter((r) => r.row <= row + height - 1 && r.bottom >= row);
    const intervals = active
      .map((r) => [Math.max(1, r.column - width + 1), r.right] as const)
      .sort((a, b) => a[0] - b[0]);
    for (const [left, right] of intervals) {
      if (right < column) continue;
      if (left > column) break;
      column = right + 1;
    }
    // WordPress 限定起始列；跨度可越过最后一列，保留原生行为。
    if (column <= columns && column <= MAX_TRACK - width + 1)
      return { column, row, right: column + width - 1, bottom: row + height - 1 };
    if (firstColumn > 1) {
      row++;
      column = 1;
      continue;
    }
    const next = active.reduce((minimum, r) => Math.min(minimum, r.bottom + 1), Infinity);
    if (!Number.isFinite(next)) return null;
    row = next;
    column = 1;
  }
  return null;
}

// ProseMirror 复用未改的子树。普通段落输入时不必重建上一版本所有区块的索引。
const gridSubtrees = new WeakMap<Node, boolean>();
function hasGridData(node: Node): boolean {
  const layout = node.attrs.layout;
  if (
    node.attrs.gridPosition ||
    node.attrs.gridSpan ||
    (layout?.type === "grid" && (layout.isManualPlacement === true || layout.rowCount != null))
  )
    return true;
  if (node.isTextblock || !node.childCount) return false;
  const cached = gridSubtrees.get(node);
  if (cached !== undefined) return cached;
  const found = node.content.content.some(hasGridData);
  gridSubtrees.set(node, found);
  return found;
}

/** 编辑态载入及事务后同步手动网格；纯序列化和访客渲染不调用此函数。 */
export function syncGridLayout(
  codec: Codec,
  state: EditorState,
  previous?: EditorState,
): Transaction | null {
  let tr: Transaction | null = null;
  state.doc.descendants((node, pos, parent) => {
    if (definitionOf(codec, node.type)?.name !== "core/spacer") return;
    const layout = record(parent?.attrs.layout);
    const flex = record(node.attrs.flexItem);
    const vertical = layout.type === "flex" ? layout.orientation === "vertical" : layout.orientation !== "horizontal";
    const axis = vertical ? "height" : "width";
    const patch: Record<string, unknown> = {};
    if (layout.type === "flex") {
      if (flex.flexSize === undefined) {
        patch[axis] = "0px";
        patch.flexItem = { ...flex, selfStretch: "fixed", flexSize: node.attrs[axis] || "100px" };
      } else if ((flex.selfStretch === "fit" || flex.selfStretch === "fill") && node.attrs[axis] != null) {
        patch[axis] = null;
      }
    } else if (flex.selfStretch) {
      patch[axis] = flex.flexSize ?? null;
      const extension = { ...flex };
      delete extension.selfStretch;
      delete extension.flexSize;
      patch.flexItem = Object.keys(extension).length ? extension : null;
    }
    for (const [key, value] of Object.entries(patch)) {
      tr ??= state.tr;
      tr.setNodeAttribute(pos, key, value);
    }
  });
  if (!hasGridData(state.doc)) return tr;
  const before = new Map<string, { node: Node; parent: Node }>();
  previous?.doc.descendants((node, _pos, parent) => {
    const manual =
      node.attrs.layout?.type === "grid" && node.attrs.layout.isManualPlacement === true;
    if (node.attrs.id && parent && (manual || parent.attrs.layout?.isManualPlacement === true))
      before.set(node.attrs.id, { node, parent });
    return hasGridData(node);
  });
  const patch = (pos: number, name: string, value: unknown) => {
    tr ??= state.tr;
    tr.setNodeAttribute(pos, name, value);
  };
  const clearPosition = (node: Node, pos: number) => {
    const { columnStart: _column, rowStart: _row, ...extension } = record(node.attrs.gridPosition);
    if (_column != null || _row != null)
      patch(pos, "gridPosition", Object.keys(extension).length ? extension : null);
  };
  const selected = previous && blockTarget(previous);
  const anchor = selected && rect(selected.node);
  state.doc.descendants((node, pos, parent) => {
    if (!hasGridData(node)) return false;
    const old = before.get(node.attrs.id);
    if (
      old &&
      old.parent.attrs.layout?.type === "grid" &&
      old.parent.attrs.layout.isManualPlacement === true &&
      parent &&
      parent.attrs.id !== old.parent.attrs.id &&
      parent.attrs.layout?.type !== "grid"
    ) {
      clearPosition(node, pos);
      const { columnSpan, rowSpan, ...extension } = record(node.attrs.gridSpan);
      if (columnSpan != null || rowSpan != null)
        patch(pos, "gridSpan", Object.keys(extension).length ? extension : null);
    }
    const layout = record(node.attrs.layout);
    if (layout.type !== "grid" || !definitionOf(codec, node.type)?.supports?.layout) return;
    if (layout.isManualPlacement !== true) {
      if (layout.rowCount != null) {
        const rest = { ...layout };
        delete rest.rowCount;
        patch(pos, "layout", rest);
      }
      if (
        old?.node.attrs.layout?.type === "grid" &&
        old.node.attrs.layout.isManualPlacement === true
      )
        node.forEach((child, offset) => clearPosition(child, pos + 1 + offset));
      return;
    }
    const occupied: Rect[] = [];
    node.forEach((child) => {
      const r = rect(child);
      if (r) occupied.push(r);
    });
    node.forEach((child, offset) => {
      if (!("gridPosition" in child.attrs) || rect(child)) return;
      const span = record(child.attrs.gridSpan);
      const sameGrid = selected?.parent.attrs.id === node.attrs.id;
      const placed = place(
        occupied,
        count(layout.columnCount) || 3,
        count(span.columnSpan) || 1,
        count(span.rowSpan) || 1,
        sameGrid && anchor ? anchor.right : 1,
        sameGrid && anchor ? anchor.bottom : 1,
      );
      if (!placed) return;
      occupied.push(placed);
      patch(pos + 1 + offset, "gridPosition", {
        ...record(child.attrs.gridPosition),
        columnStart: placed.column,
        rowStart: placed.row,
      });
    });
    const bottom = occupied.reduce((maximum, r) => Math.max(maximum, r.bottom), 0);
    if (bottom && bottom <= MAX_TRACK && count(layout.rowCount) < bottom)
      patch(pos, "layout", { ...layout, rowCount: bottom });
  });
  return tr;
}

type ResponsivePalette = Omit<ViewportCssSettings, "scope">;
const responsivePalettes = new WeakMap<EditorView, ResponsivePalette>();
const refreshResponsiveCss = new WeakMap<EditorView, () => void>();
let nextResponsiveScope = 0;

/** 更换画布断点和按钮尺寸预设不产生文档交易，也不占用撤销记录。 */
export function setCanvasResponsivePalette(view: EditorView, { viewportBreakpoints, buttonWidths, fluidTypography }: ResponsivePalette): void {
  const previous = responsivePalettes.get(view);
  const previousBreakpoints = previous?.viewportBreakpoints;
  const previousWidths = previous?.buttonWidths;
  const previousFluid = previous?.fluidTypography;
  if ((previousFluid === fluidTypography || previousFluid && fluidTypography &&
       previousFluid.minViewport === fluidTypography.minViewport && previousFluid.maxViewport === fluidTypography.maxViewport &&
       previousFluid.minFontSize === fluidTypography.minFontSize) &&
      (previousBreakpoints === viewportBreakpoints ||
        (previousBreakpoints && viewportBreakpoints && previousBreakpoints.mobile === viewportBreakpoints.mobile &&
         previousBreakpoints.tablet === viewportBreakpoints.tablet)) &&
      (previousWidths === buttonWidths ||
        (previousWidths && buttonWidths && previousWidths.length === buttonWidths.length &&
         previousWidths.every((preset, i) => preset.slug === buttonWidths[i]?.slug && preset.value === buttonWidths[i]?.value))))
    return;
  responsivePalettes.set(view, {
    ...(viewportBreakpoints !== undefined && { viewportBreakpoints }),
    ...(buttonWidths !== undefined && { buttonWidths }),
    ...(fluidTypography !== undefined && { fluidTypography }),
  });
  refreshResponsiveCss.get(view)?.();
}

/** 原生画布中的布局 CSS 独立于正文，随文档更新并在画布卸载时移除。 */
export function layoutPlugin(codec: Codec): Plugin {
  let editable = () => true;
  return new Plugin({
    appendTransaction(transactions, previous, state) {
      if (
        !editable() ||
        !transactions.some((tr) => tr.docChanged) ||
        transactions.some(isHistoryTransaction)
      )
        return null;
      return syncGridLayout(codec, state, previous);
    },
    view(view) {
      editable = () => view.editable;
      const style = view.dom.ownerDocument.createElement("style");
      style.dataset.npLayout = "";
      style.dataset.npBlockCss = "";
      style.nonce =
        view.dom.ownerDocument.querySelector<HTMLElement>("script[nonce], style[nonce]")?.nonce ??
        "";
      view.dom.parentElement!.append(style);
      const scope = ++nextResponsiveScope;
      view.dom.dataset.npeResponsiveCss = String(scope);
      let scopedCache = new Map<string, ReturnType<typeof scopedBlockCss>>();
      let elementsCache = new Map<string, ReturnType<typeof scopedElements>>();
      const update = () => {
        const settings = { ...responsivePalettes.get(view), scope };
        const rules = new Set<string>();
        const fontSizes = new Map<string, string>();
        const nextCache = new Map<string, ReturnType<typeof scopedBlockCss>>();
        const nextElements = new Map<string, ReturnType<typeof scopedElements>>();
        view.state.doc.descendants((node) => {
          const definition = definitionOf(codec, node.type);
          const size: unknown = node.attrs.customFontSize;
          if (settings.fluidTypography && definition?.supports?.fontSize && typeof size === "string") {
            const property = canvasFontSizeProperty(size);
            if (property && !fontSizes.has(property))
              fontSizes.set(property, canvasViewportCss(fluidFontSize(size, settings.fluidTypography)));
          }
          const viewport = definition && viewportStyleCss(definition, node.attrs, settings);
          if (viewport) rules.add(viewport.stylesheet);
          const layout = definition && layoutStyle(definition, node.attrs);
          if (layout) rules.add(`.npe-canvas ${layout.css}`);
          if (definition && layout?.mode === "grid") {
            node.forEach((child) => {
              const span = readGridSpan(child.attrs.gridSpan, child.attrs.gridPosition);
              if (span) rules.add(gridItemCss(layout.className, effectiveLayout(definition, node.attrs)!, span));
            });
          }
          if (definition?.attributes.elements) {
            const raw = JSON.stringify(node.attrs.elements);
            if (!nextElements.has(raw))
              nextElements.set(
                raw,
                elementsCache.has(raw)
                  ? elementsCache.get(raw)!
                  : scopedElements(node.attrs.elements, ".npe-canvas"),
              );
            const elements = nextElements.get(raw);
            if (elements) rules.add(elements.stylesheet);
          }
          const raw: unknown = node.attrs.customCss;
          if (definition?.attributes.customCss && typeof raw === "string") {
            // 只缓存当前文档仍引用的字符串（包括无效结果），同样式区块与普通打字无需重编译。
            if (!nextCache.has(raw))
              nextCache.set(
                raw,
                scopedCache.has(raw) ? scopedCache.get(raw)! : scopedBlockCss(raw, ".npe-canvas"),
              );
            const scoped = nextCache.get(raw);
            if (scoped) rules.add(scoped.stylesheet);
          }
        });
        scopedCache = nextCache;
        elementsCache = nextElements;
        if (fontSizes.size) rules.add(`[data-npe-responsive-css="${scope}"]{${[...fontSizes].map(([property, value]) => `${property}:${value}`).join(";")}}`);
        const stylesheet = [...rules].join("\n");
        if (style.textContent !== stylesheet) style.textContent = stylesheet;
      };
      const refresh = () => {
        update();
        view.dom.dispatchEvent(new Event("npe:layout"));
      };
      refreshResponsiveCss.set(view, refresh);
      update();
      return {
        update(next, previous) {
          if (!next.state.doc.eq(previous.doc)) update();
          // 父级布局、选区与只读状态可能变化，而子区块节点本身未发生变化。
          next.dom.dispatchEvent(new Event("npe:layout"));
        },
        destroy() {
          if (refreshResponsiveCss.get(view) === refresh) {
            refreshResponsiveCss.delete(view);
            delete view.dom.dataset.npeResponsiveCss;
          }
          scopedCache.clear();
          elementsCache.clear();
          style.remove();
        },
      };
    },
  });
}
