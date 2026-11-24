import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { definitionOf } from "../canvas/blocks";
import { bindingsOf } from "../bindings/service";
import { isColorSlug, isCustomColor } from "../schema/colors";
import { parseGradient } from "../schema/gradient";
import { buttonGapValue, buttonWidthStyle, buttonWidthValue } from "../schema/layout";
import {
  elementColor,
  elementTextColor,
  elementSelectors,
  setElementTextColor,
} from "../schema/elements";
import { borderRecord } from "../schema/border";
import {
  backgroundSetting,
  backgroundCssValue,
  normalizeBackgroundImage,
} from "../schema/background";
import type { EditorStore } from "../ui/store";

import {
  borderCss,
  borderFields,
  borderReviewValues,
  borderRows,
  describeBorder,
  isBorderRow,
  type BorderKey,
  type BorderRow,
} from "./border-review";

type RowId =
  | BorderRow
  | "background"
  | "gradient"
  | "linkColor"
  | "headingColor"
  | "backgroundImage"
  | "backgroundSize"
  | "color"
  | "fontFamily"
  | "fontSize"
  | "fontStyle"
  | "fontWeight"
  | "lineHeight"
  | "blockGap"
  | "width"
  | "minHeight"
  | "margin"
  | "padding"
  | "textAlign"
  | "textDecoration"
  | "textTransform"
  | "letterSpacing";
const blockTypes = [
  "core/paragraph",
  "core/heading",
  "core/code",
  "core/list",
  "core/quote",
  "core/buttons",
  "core/button",
  "core/separator",
] as const;
type BlockType = (typeof blockTypes)[number];
type Values = Partial<
  Record<
    | BorderKey
    | "backgroundColor"
    | "gradient"
    | "linkColor"
    | "headingColor"
    | "backgroundImage"
    | "backgroundSize"
    | "color"
    | "fontSize"
    | "lineHeight"
    | "blockGap"
    | "width"
    | "minHeight"
    | "rowGap"
    | "columnGap"
    | "marginTop"
    | "marginRight"
    | "marginBottom"
    | "marginLeft"
    | "fontFamily"
    | "fontStyle"
    | "fontWeight"
    | "paddingTop"
    | "paddingRight"
    | "paddingBottom"
    | "paddingLeft"
    | "textAlign"
    | "textDecoration"
    | "textTransform"
    | "letterSpacing",
    string
  >
>;
type BlockValues = Partial<Record<BlockType, Values>>;
interface ThemeState {
  theme: string;
  version: number;
  values: BlockValues;
  inherited?: BlockValues;
}
export interface GlobalStyleReviewRow {
  id: RowId;
  current: string;
  next: string;
}

const fields = {
  ...borderFields,
  background: ["backgroundColor", "customBackgroundColor"],
  gradient: ["gradient", "customGradient"],
  linkColor: ["elements"],
  headingColor: ["elements"],
  backgroundImage: ["backgroundImage"],
  backgroundSize: ["backgroundSize"],
  color: ["textColor", "customTextColor"],
  fontSize: ["fontSize", "customFontSize"],
  lineHeight: ["lineHeight"],
  blockGap: ["blockGap", "customBlockGap"],
  width: ["buttonWidth"],
  minHeight: ["minHeight"],
  fontFamily: ["fontFamily"],
  fontStyle: ["fontStyle"],
  fontWeight: ["fontWeight"],
  padding: [
    "padding",
    "paddingTop",
    "customPaddingTop",
    "paddingRight",
    "customPaddingRight",
    "paddingBottom",
    "customPaddingBottom",
    "paddingLeft",
    "customPaddingLeft",
  ],
  textAlign: ["align"],
  textDecoration: ["textDecoration"],
  textTransform: ["textTransform"],
  letterSpacing: ["letterSpacing"],
  margin: [
    "marginTop",
    "customMarginTop",
    "marginRight",
    "customMarginRight",
    "marginBottom",
    "customMarginBottom",
    "marginLeft",
    "customMarginLeft",
  ],
} as const;
const sides = ["Top", "Right", "Bottom", "Left"] as const;
const length = /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const cssKeys = {
  ...borderCss,
  backgroundColor: "background-color",
  gradient: "background-image",
  linkColor: "color",
  headingColor: "color",
  backgroundImage: "background-image",
  backgroundSize: "background-size",
  color: "color",
  fontSize: "font-size",
  lineHeight: "line-height",
  blockGap: "--np-child-block-gap",
  width: "width",
  rowGap: "row-gap",
  columnGap: "column-gap",
  minHeight: "min-height",
  fontFamily: "font-family",
  fontStyle: "font-style",
  fontWeight: "font-weight",
  paddingTop: "padding-top",
  paddingRight: "padding-right",
  paddingBottom: "padding-bottom",
  paddingLeft: "padding-left",
  textAlign: "text-align",
  textDecoration: "text-decoration",
  textTransform: "text-transform",
  letterSpacing: "letter-spacing",
  marginRight: "margin-right",
  marginLeft: "margin-left",
  marginTop: "margin-top",
  marginBottom: "margin-bottom",
} as const;
function rowIds(node: Node): RowId[] {
  if (node.type.name === "core_buttons") return ["blockGap"];
  return node.type.name === "core_separator"
    ? ["gradient", "background", "margin"]
    : [
        "gradient",
        ...(node.type.name === "core_quote" ? (["linkColor", "headingColor"] as const) : []),
        ...(node.type.name === "core_quote"
          ? (["backgroundImage", "backgroundSize"] as const)
          : []),
        "background",
        "color",
        "fontFamily",
        ...(node.type.name === "core_quote" ? (["blockGap"] as const) : []),
        "fontSize",
        "fontStyle",
        "fontWeight",
        "lineHeight",
        ...(node.type.name === "core_button" ? (["width"] as const) : []),
        ...(node.type.name === "core_quote" ? (["minHeight"] as const) : []),
        ...(node.type.name === "core_button" ? [] : (["margin"] as const)),
        "padding",
        ...(["core_paragraph", "core_heading"].includes(node.type.name)
          ? (["textAlign"] as const)
          : []),
        "textDecoration",
        "textTransform",
        "letterSpacing",
        ...borderRows,
      ];
}
function blockType(node: Node): BlockType {
  return `core/${node.type.name.replace(/^core_/, "")}` as BlockType;
}
function rowFields(node: Node, id: RowId): readonly string[] {
  if (id === "blockGap" && node.type.name === "core_buttons") return ["buttonGap"];
  return id === "margin" && !("marginLeft" in node.attrs)
    ? ["marginTop", "customMarginTop", "marginBottom", "customMarginBottom"]
    : fields[id];
}
let previewInstance = 0;

function rowValues(node: Node, id: RowId): Values | null {
  const attrs = node.attrs,
    bindings = bindingsOf(node);
  if (rowFields(node, id).some((key) => bindings[key])) return null;
  if (id === "width") {
    const width = buttonWidthValue(attrs.buttonWidth);
    return width ? { width } : null;
  }
  if (id === "blockGap" && node.type.name === "core_buttons") {
    const gap = borderRecord(attrs.buttonGap);
    const row = buttonGapValue(gap.top);
    const column = buttonGapValue(gap.left);
    return row || column
      ? { ...(row ? { rowGap: row } : {}), ...(column ? { columnGap: column } : {}) }
      : null;
  }
  if (isBorderRow(id)) return borderReviewValues(attrs, id);
  if (id === "linkColor" || id === "headingColor") {
    const value = elementTextColor(attrs.elements, id === "linkColor" ? "link" : "heading");
    return value ? { [id]: value } : null;
  }
  if (id === "backgroundImage" || id === "backgroundSize") {
    const value = backgroundSetting(id, attrs[id]);
    return value === null ? null : { [id]: value };
  }
  if (id === "background") {
    if (isColorSlug(attrs.backgroundColor))
      return { backgroundColor: `var(--np-color-${attrs.backgroundColor})` };
    if (isCustomColor(attrs.customBackgroundColor))
      return { backgroundColor: attrs.customBackgroundColor };
  }
  if (id === "color") {
    if (isColorSlug(attrs.textColor)) return { color: `var(--np-color-${attrs.textColor})` };
    if (isCustomColor(attrs.customTextColor)) return { color: attrs.customTextColor };
  }
  if (id === "fontSize") {
    if (
      typeof attrs.customFontSize === "string" &&
      /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh))$/.test(attrs.customFontSize)
    )
      return { fontSize: attrs.customFontSize };
    if (isColorSlug(attrs.fontSize)) return { fontSize: `var(--np-font-size-${attrs.fontSize})` };
  }
  if (
    id === "lineHeight" &&
    typeof attrs.lineHeight === "string" &&
    /^(?:\d+(?:\.\d+)?|\.\d+)$/.test(attrs.lineHeight)
  )
    return { lineHeight: attrs.lineHeight };
  if (id === "fontFamily" && isColorSlug(attrs.fontFamily))
    return { fontFamily: `var(--np-font-family-${attrs.fontFamily})` };
  const literal = (name: string, valid: RegExp | readonly string[]) => {
    const value: unknown = attrs[name];
    return typeof value === "string" &&
      value === value.trim() &&
      (valid instanceof RegExp ? valid.test(value) : valid.includes(value))
      ? value
      : null;
  };
  const direct = {
    fontStyle: ["normal", "italic"],
    fontWeight: /^(?:normal|bold|[1-9]\d{0,2}|1000)$/,
    textAlign: ["left", "center", "right"],
    textDecoration: ["none", "underline", "line-through"],
    textTransform: ["none", "uppercase", "lowercase", "capitalize"],
    letterSpacing: /^(?:normal|0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/,
  };
  if (id === "minHeight" || id === "blockGap") {
    if (id === "blockGap" && isColorSlug(attrs.blockGap))
      return { blockGap: `var(--np-spacing-${attrs.blockGap})` };
    const value = literal(
      id === "minHeight" ? "minHeight" : "customBlockGap",
      /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/,
    );
    if (value) return { [id]: value };
  }
  if (id in direct) {
    const value = literal(
      id === "textAlign" ? rowFields(node, id)[0]! : id,
      direct[id as keyof typeof direct],
    );
    if (value) return { [id]: value };
  }
  if (id === "padding") {
    const values: Values = {};
    // 先解析旧整体预设，再由每一边的显式预设或有效自定义值覆盖。
    for (const side of sides) {
      const name = `padding${side}` as const;
      const custom = literal(
        `customPadding${side}`,
        /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/,
      );
      values[name] = isColorSlug(attrs[name])
        ? `var(--np-spacing-${attrs[name]})`
        : (custom ?? (isColorSlug(attrs.padding) ? `var(--np-spacing-${attrs.padding})` : ""));
    }
    if (Object.values(values).some(Boolean)) return values;
  }
  if (id === "gradient") {
    if (isColorSlug(attrs.gradient))
      return { gradient: `var(--wp--preset--gradient--${attrs.gradient})` };
    if (parseGradient(attrs.customGradient)) return { gradient: attrs.customGradient };
  }
  if (id === "margin") {
    const values: Values = {};
    const vertical = !("marginLeft" in node.attrs);
    for (const side of vertical ? (["Top", "Bottom"] as const) : sides) {
      const name = `margin${side}` as const,
        custom = attrs[`customMargin${side}`];
      if (isColorSlug(attrs[name])) values[name] = `var(--np-spacing-${attrs[name]})`;
      else if (typeof custom === "string" && length.test(custom)) values[name] = custom;
    }
    if (Object.keys(values).length)
      return {
        marginTop: "",
        marginBottom: "",
        ...(vertical ? {} : { marginRight: "", marginLeft: "" }),
        ...values,
      };
  }
  return null;
}

export function hasGlobalStyleChanges(node: Node): boolean {
  return rowIds(node).some((id) => rowValues(node, id) !== null);
}

interface Applied {
  blockId: string;
  type: BlockType;
  attrs: Record<string, unknown>;
  previous: BlockValues;
  elements?: Partial<Record<"link" | "heading", unknown>>;
}
class BlockGlobals {
  private baseline: ThemeState | null = null;
  private changes: BlockValues = {};
  private applied: Applied[] = [];
  private listeners = new Set<() => void>();
  private overlay: HTMLStyleElement | null = null;
  private reviewRequest = 0;
  private reviewState: {
    blockId: string;
    version: number;
    type: BlockType;
    rows: Map<GlobalStyleReviewRow, Values>;
  } | null = null;
  busy = false;
  onApply: ((title: string) => void) | undefined;
  constructor(private store: EditorStore) {}
  get pending() {
    return this.applied.length > 0;
  }
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };
  private notify() {
    for (const listener of this.listeners) listener();
  }
  private get url() {
    return `${this.store.context!.apiBase}/admin/themes/active/block-styles`;
  }

  private display(id: RowId, values: Values, compactPadding = false): string {
    const palette = this.store.palette;
    if (id === "width") {
      const value = values.width;
      if (!value) return "—";
      const prefix = "var:preset|dimension|";
      return value.startsWith(prefix)
        ? (palette.buttonWidths?.find((item) => item.slug === value.slice(prefix.length))?.name ??
            value.slice(prefix.length))
        : value;
    }
    if (isBorderRow(id)) return describeBorder(id, values, palette);
    if (id === "backgroundImage") {
      const image = normalizeBackgroundImage(values.backgroundImage);
      return image ? JSON.stringify(image) : "—";
    }
    const display = (value: string | undefined) => {
      if (!value) return "—";
      const preset =
        /^var\(--(np-color-|np-spacing-|np-font-size-|np-font-family-|wp--preset--gradient--)([a-z0-9-]+)\)$/.exec(
          value,
        );
      const entries =
        id === "margin" || id === "padding" || id === "blockGap"
          ? palette.spacing
          : id === "fontFamily"
            ? palette.fontFamilies
            : id === "fontSize"
              ? palette.fontSizes
              : id === "gradient"
                ? palette.gradients
                : id === "color" ||
                    id === "background" ||
                    id === "linkColor" ||
                    id === "headingColor"
                  ? palette.colors
                  : [];
      const item = entries?.find((entry) => entry.slug === (preset?.[2] ?? value));
      if (!item) return value;
      return id === "margin" || id === "padding" || id === "blockGap"
        ? item.value
        : item.name || item.slug;
    };
    if (id === "blockGap" && ("rowGap" in values || "columnGap" in values)) {
      const row = display(values.rowGap);
      const column = display(values.columnGap);
      return row === column ? row : row + " - " + column;
    }
    if (id === "margin" || id === "padding") {
      if (!sides.some((side) => values[`${id}${side}`])) return "—";
      const parts = sides.map((side) => display(values[`${id}${side}`]));
      if (compactPadding && id === "padding" && !parts.includes("—")) {
        if (parts[1] === parts[3]) {
          parts.pop();
          if (parts[0] === parts[2]) {
            parts.pop();
            if (parts[0] === parts[1]) parts.pop();
          }
        }
      }
      return parts.join(" ");
    }
    return display(values[id === "background" ? "backgroundColor" : id]);
  }

  /** 主题 API 未覆盖的默认值从无局部属性的画布样本读取，字号不依赖参考站主题。 */
  private computedDefaults(type: "core/quote" | "core/buttons"): Values {
    const owner = this.store.canvas.view.dom;
    const document = owner.ownerDocument;
    const host = owner.cloneNode(false) as HTMLElement;
    host.removeAttribute("id");
    host.removeAttribute("contenteditable");
    host.removeAttribute("data-npe-global-preview");
    host.setAttribute("aria-hidden", "true");
    host.style.cssText = "position:absolute;visibility:hidden;pointer-events:none";
    const sample = document.createElement(type === "core/buttons" ? "div" : "blockquote");
    sample.className = type === "core/buttons" ? "np-block-buttons np-buttons" : "np-block-quote";
    host.append(sample);
    owner.parentElement!.append(host);
    try {
      const computed = document.defaultView!.getComputedStyle(sample);
      if (type === "core/buttons")
        return { rowGap: computed.rowGap, columnGap: computed.columnGap };
      const values: Values = { backgroundSize: "cover" };
      for (const key of [
        "fontSize",
        "minHeight",
        "blockGap",
        "paddingTop",
        "paddingRight",
        "paddingBottom",
        "paddingLeft",
      ] as const) {
        const value = computed.getPropertyValue(cssKeys[key]).trim();
        // 空引用的最小高度在 Chromium 中计算为 0px，审阅中应显示「—」。
        if (
          value &&
          value !== "auto" &&
          value !== "normal" &&
          !(key === "minHeight" && value === "0px")
        )
          values[key] = value;
      }
      return values;
    } finally {
      host.remove();
    }
  }

  async review(node: Node): Promise<readonly GlobalStyleReviewRow[]> {
    const request = ++this.reviewRequest;
    const response = await fetch(this.url, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    if (!response.ok) throw Error(__("SeparatorGlobal.LoadFailed"));
    const state: ThemeState = await response.json();
    if (request !== this.reviewRequest) return [];
    if (
      this.pending &&
      (state.theme !== this.baseline?.theme || state.version !== this.baseline.version)
    )
      throw Error(__("SeparatorGlobal.Conflict"));
    this.baseline = state;
    const type = blockType(node);
    const compactPadding = type === "core/quote" || type === "core/button";
    const fallback =
      type === "core/quote" || type === "core/buttons" ? this.computedDefaults(type) : {};
    const current = { ...fallback, ...state.values[type] };
    for (const [key, value] of Object.entries(this.changes[type] ?? {})) {
      const name = key as keyof Values;
      current[name] = value || state.inherited?.[type]?.[name] || fallback[name] || "";
    }
    const rows = new Map<GlobalStyleReviewRow, Values>();
    for (const id of rowIds(node)) {
      const values = rowValues(node, id);
      if (values)
        rows.set(
          {
            id,
            current: this.display(id, current, compactPadding),
            next: this.display(
              id,
              type === "core/buttons" ? { ...current, ...values } : values,
              compactPadding,
            ),
          },
          values,
        );
    }
    this.reviewState = { blockId: node.attrs.id, version: state.version, type, rows };
    return [...rows.keys()];
  }

  private find(id: string) {
    let found: { node: Node; pos: number } | undefined;
    this.store.state.doc.descendants((node, pos) => {
      if (
        node.attrs.id === id &&
        (blockTypes as readonly string[]).includes(
          definitionOf(this.store.canvas.codec, node.type)?.name ?? "",
        )
      )
        found = { node, pos };
      return !found;
    });
    return found;
  }

  apply(blockId: string, rows: readonly GlobalStyleReviewRow[]): boolean {
    const target = this.find(blockId),
      review = this.reviewState;
    if (
      this.busy ||
      !target ||
      !review ||
      review.blockId !== blockId ||
      review.type !== blockType(target.node) ||
      !rows.length ||
      review.version !== this.baseline?.version
    )
      return false;
    const attrs: Record<string, unknown> = {},
      patch: Values = {};
    const elements: Partial<Record<"link" | "heading", unknown>> = {};
    const tr = this.store.state.tr.setMeta("addToHistory", false);
    for (const row of rows) {
      const values = review.rows.get(row);
      if (!values || JSON.stringify(rowValues(target.node, row.id)) !== JSON.stringify(values))
        return false;
      Object.assign(patch, values);
      if (review.type === "core/buttons" && row.id === "blockGap") {
        const remaining = { ...borderRecord(target.node.attrs.buttonGap) };
        const promoted: Record<string, unknown> = {};
        for (const [axis, key] of [
          ["top", "rowGap"],
          ["left", "columnGap"],
        ] as const) {
          if (values[key] === undefined) continue;
          promoted[axis] = remaining[axis];
          delete remaining[axis];
        }
        attrs.buttonGap = promoted;
        tr.setNodeAttribute(
          target.pos,
          "buttonGap",
          Object.keys(remaining).length ? remaining : null,
        );
        continue;
      }
      if (row.id === "linkColor" || row.id === "headingColor") {
        const name = row.id === "linkColor" ? "link" : "heading";
        const current = tr.doc.nodeAt(target.pos)!.attrs.elements;
        elements[name] = borderRecord(borderRecord(borderRecord(current)[name]).color).text;
        tr.setNodeAttribute(target.pos, "elements", setElementTextColor(current, name, null));
        continue;
      }
      for (const key of rowFields(target.node, row.id)) {
        attrs[key] = target.node.attrs[key];
        if (attrs[key] != null) tr.setNodeAttribute(target.pos, key, null);
      }
    }
    this.applied.push({
      blockId,
      type: review.type,
      attrs,
      elements,
      previous: { ...this.changes },
    });
    this.changes = { ...this.changes, [review.type]: { ...this.changes[review.type], ...patch } };
    this.reviewState = null;
    this.store.canvas.view.dispatch(tr);
    this.preview();
    this.notify();
    this.onApply?.(definitionOf(this.store.canvas.codec, target.node.type)!.title);
    return true;
  }

  undo(): boolean {
    if (this.busy) return false;
    const step = this.applied.pop();
    if (!step) return false;
    this.changes = step.previous;
    const target = this.find(step.blockId);
    if (target && blockType(target.node) === step.type) {
      const tr = this.store.state.tr.setMeta("addToHistory", false),
        bindings = bindingsOf(target.node);
      for (const id of rowIds(target.node)) {
        if (id === "linkColor" || id === "headingColor") continue;
        if (step.type === "core/buttons" && id === "blockGap") {
          if (!bindings.buttonGap && step.attrs.buttonGap) {
            const current = borderRecord(target.node.attrs.buttonGap);
            tr.setNodeAttribute(target.pos, "buttonGap", {
              ...borderRecord(step.attrs.buttonGap),
              ...current,
            });
          }
          continue;
        }
        if (
          rowFields(target.node, id).some(
            (name) => bindings[name] || target.node.attrs[name] != null,
          )
        )
          continue;
        for (const name of rowFields(target.node, id))
          if (step.attrs[name] != null) tr.setNodeAttribute(target.pos, name, step.attrs[name]);
      }
      if (!bindings.elements)
        for (const name of ["link", "heading"] as const) {
          const current = tr.doc.nodeAt(target.pos)!.attrs.elements;
          if (
            step.elements?.[name] != null &&
            borderRecord(borderRecord(borderRecord(current)[name]).color).text == null
          )
            tr.setNodeAttribute(
              target.pos,
              "elements",
              setElementTextColor(current, name, step.elements[name]),
            );
        }
      if (tr.docChanged) this.store.canvas.view.dispatch(tr);
    }
    this.preview();
    this.notify();
    return true;
  }

  private preview() {
    this.overlay?.remove();
    this.overlay = null;
    if (!this.pending) return;
    const container = this.store.canvas.view.dom;
    const token = (container.dataset.npeGlobalPreview ??= String(++previewInstance));
    const style = document.createElement("style");
    style.nonce = document.querySelector<HTMLScriptElement>("script[nonce]")?.nonce ?? "";
    // 临时预览按块类型隔离，并让本地预设继续覆盖主题默认值。
    // 精确排除旧整体内边距类，避免某个单边预设遮掉其他边的主题预览。
    const legacyPadding = new Set(this.store.palette.spacing.map((item) => item.slug));
    this.store.state.doc.descendants((node) => {
      if (isColorSlug(node.attrs.padding)) legacyPadding.add(node.attrs.padding);
    });
    const paddingExcept = (side: string) =>
      [
        `[class*="has-padding-${side}-"]`,
        ...[...legacyPadding].filter(isColorSlug).map((slug) => `[class~="has-padding-${slug}"]`),
      ].join(",");
    const except: Partial<Record<keyof Values, string>> = {
      backgroundColor: '[class*="-background-color"]',
      gradient: '[class*="-gradient-background"]',
      color: '[class~="has-text-color"]',
      fontSize: "",
      lineHeight: "",
      fontFamily: "",
      fontStyle: "",
      fontWeight: "",
      paddingTop: paddingExcept("top"),
      paddingRight: paddingExcept("right"),
      paddingBottom: paddingExcept("bottom"),
      paddingLeft: paddingExcept("left"),
      textAlign: '[class*="has-text-align-"]',
      textDecoration: "",
      textTransform: "",
      letterSpacing: "",
      marginTop: '[class*="has-margin-top-"]',
      marginRight: '[class*="has-margin-right-"]',
      marginBottom: '[class*="has-margin-bottom-"]',
      marginLeft: '[class*="has-margin-left-"]',
    };
    style.textContent = Object.entries(this.changes)
      .flatMap(([type, changes]) => {
        const scope = `[data-npe-global-preview="${token}"] .np-block-${type.slice(5)}`;
        const baseline = this.baseline?.values[type as BlockType];
        const inherited = this.baseline?.inherited?.[type as BlockType];
        return Object.entries(changes)
          .sort(
            ([a], [b]) =>
              (a === "gradient" ? -1 : a === "backgroundImage" ? 1 : 0) -
              (b === "gradient" ? -1 : b === "backgroundImage" ? 1 : 0),
          )
          .map(([key, value]) => {
            const name = key as keyof Values;
            if (!value && baseline?.[name] === inherited?.[name]) return "";
            let next = value || inherited?.[name] || "revert";
            if (name === "width") {
              const dimensions = buttonWidthStyle(
                next,
                this.store.palette.buttonWidths,
                true,
                true,
              );
              return dimensions ? `${scope}-box{${dimensions}}` : "";
            }
            if (name === "linkColor" || name === "headingColor")
              next = elementColor(next) ?? "revert";
            if (name === "backgroundImage" || name === "backgroundSize") {
              next = backgroundCssValue(name, next) ?? "revert";
            }
            if (!value && next !== "revert") {
              const preset = name.endsWith("Color")
                ? this.store.palette.colors.find((item) => item.slug === next)
                : undefined;
              if (preset) next = `var(--np-color-${preset.slug})`;
              // 继承值来自主题，按主题样式表同样的声明边界写入临时预览。
              if (name !== "backgroundImage" && /[{};<>\\]|\/\*|url\s*\(/i.test(next))
                next = "revert";
            }
            const selector =
              name === "linkColor" || name === "headingColor"
                ? elementSelectors(scope, name === "linkColor" ? "link" : "heading")
                : `${scope}${except[name] ? `:not(${except[name]})` : ""}`;
            return `${selector}{${cssKeys[name]}:${next}}`;
          });
      })
      .join("\n");
    document.head.appendChild(style);
    this.overlay = style;
  }

  async save(): Promise<void> {
    if (!this.pending) return;
    if (this.busy || !this.baseline) throw Error(__("SeparatorGlobal.SaveFailed"));
    this.busy = true;
    this.notify();
    try {
      const ctx = this.store.context!;
      const response = await fetch(this.url, {
        method: "PATCH",
        credentials: "same-origin",
        headers: { "Content-Type": "application/json", [ctx.csrf.header]: ctx.csrf.token },
        body: JSON.stringify({
          theme: this.baseline.theme,
          version: this.baseline.version,
          changes: this.changes,
        }),
      });
      if (!response.ok)
        throw Error(
          response.status === 409
            ? __("SeparatorGlobal.Conflict")
            : __("SeparatorGlobal.SaveFailed"),
        );
      this.baseline = await response.json();
      this.applied = [];
      this.changes = {};
      this.reviewState = null;
      const overlay = this.overlay;
      this.overlay = null;
      const link = document.querySelector<HTMLLinkElement>("link[data-npe-canvas]");
      if (link && overlay) {
        const url = new URL(link.href);
        url.searchParams.set("version", String(this.baseline!.version));
        const cleanup = () => {
          overlay.remove();
          window.clearTimeout(timer);
          this.pendingStyleCleanup = undefined;
        };
        const controller = new AbortController();
        const timer = window.setTimeout(() => {
          controller.abort();
          cleanup();
        }, 5000);
        this.pendingStyleCleanup = () => {
          controller.abort();
          cleanup();
        };
        link.addEventListener("load", () => { controller.abort(); cleanup(); }, { once: true, signal: controller.signal });
        link.addEventListener("error", () => { controller.abort(); cleanup(); }, { once: true, signal: controller.signal });
        link.href = url.href;
      } else overlay?.remove();
    } finally {
      this.busy = false;
      this.notify();
    }
  }

  private pendingStyleCleanup: (() => void) | undefined;

  destroy() {
    this.reviewRequest++;
    this.pendingStyleCleanup?.();
    this.overlay?.remove();
    this.listeners.clear();
    this.onApply = undefined;
  }
}

const stores = new WeakMap<EditorStore, BlockGlobals>();
export function blockGlobals(store: EditorStore): BlockGlobals {
  let state = stores.get(store);
  if (!state) {
    state = new BlockGlobals(store);
    stores.set(store, state);
  }
  return state;
}
