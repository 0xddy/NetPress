import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { definitionOf } from "../canvas/blocks";
import { bindingsOf } from "../bindings/service";
import { isColorSlug, isCustomColor } from "../schema/colors";
import { parseGradient } from "../schema/gradient";
import type { EditorStore } from "../ui/store";

type RowId = "background" | "gradient" | "margin";
type Values = Partial<
  Record<"backgroundColor" | "gradient" | "marginTop" | "marginBottom", string>
>;
interface ThemeState {
  theme: string;
  version: number;
  values: Values;
  inherited?: Values;
}
export interface SeparatorReviewRow {
  id: RowId;
  current: string;
  next: string;
}

const fields = {
  background: ["backgroundColor", "customBackgroundColor"],
  gradient: ["gradient", "customGradient"],
  margin: ["marginTop", "customMarginTop", "marginBottom", "customMarginBottom"],
} as const;
const sides = ["Top", "Bottom"] as const;
const length = /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const cssKeys = {
  backgroundColor: "background-color",
  gradient: "background-image",
  marginTop: "margin-top",
  marginBottom: "margin-bottom",
} as const;
const rowIds: RowId[] = ["gradient", "background", "margin"];
let previewInstance = 0;

function rowValues(node: Node, id: RowId): Values | null {
  const attrs = node.attrs,
    bindings = bindingsOf(node);
  if (fields[id].some((key) => bindings[key])) return null;
  if (id === "background") {
    if (isColorSlug(attrs.backgroundColor))
      return { backgroundColor: `var(--np-color-${attrs.backgroundColor})` };
    if (isCustomColor(attrs.customBackgroundColor))
      return { backgroundColor: attrs.customBackgroundColor };
  }
  if (id === "gradient") {
    if (isColorSlug(attrs.gradient))
      return { gradient: `var(--wp--preset--gradient--${attrs.gradient})` };
    if (parseGradient(attrs.customGradient)) return { gradient: attrs.customGradient };
  }
  if (id === "margin") {
    const values: Values = {};
    for (const side of sides) {
      const name = `margin${side}` as const,
        custom = attrs[`customMargin${side}`];
      if (isColorSlug(attrs[name])) values[name] = `var(--np-spacing-${attrs[name]})`;
      else if (typeof custom === "string" && length.test(custom)) values[name] = custom;
    }
    if (Object.keys(values).length) return { marginTop: "", marginBottom: "", ...values };
  }
  return null;
}

export function hasSeparatorChanges(node: Node): boolean {
  return rowIds.some((id) => rowValues(node, id) !== null);
}

interface Applied {
  blockId: string;
  attrs: Record<string, unknown>;
  previous: Values;
}
class SeparatorGlobals {
  private baseline: ThemeState | null = null;
  private changes: Values = {};
  private applied: Applied[] = [];
  private listeners = new Set<() => void>();
  private overlay: HTMLStyleElement | null = null;
  private reviewRequest = 0;
  private reviewState: {
    blockId: string;
    version: number;
    rows: Map<SeparatorReviewRow, Values>;
  } | null = null;
  busy = false;
  onApply: (() => void) | undefined;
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
    return `${this.store.context!.apiBase}/admin/themes/active/separator-styles`;
  }

  private display(id: RowId, values: Values): string {
    const palette = this.store.palette;
    const display = (value: string | undefined) => {
      if (!value) return "—";
      const preset = /^var\(--(np-color-|np-spacing-|wp--preset--gradient--)([a-z0-9-]+)\)$/.exec(
        value,
      );
      if (!preset) return value;
      const entries =
        preset[1] === "np-color-"
          ? palette.colors
          : preset[1] === "np-spacing-"
            ? palette.spacing
            : palette.gradients;
      return entries?.find((item) => item.slug === preset[2])?.value ?? value;
    };
    if (id === "margin")
      return values.marginTop || values.marginBottom
        ? [display(values.marginTop), "—", display(values.marginBottom), "—"].join(" ")
        : "—";
    return display(id === "background" ? values.backgroundColor : values.gradient);
  }

  async review(node: Node): Promise<readonly SeparatorReviewRow[]> {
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
    const current = { ...state.values };
    for (const [key, value] of Object.entries(this.changes)) {
      const name = key as keyof Values;
      current[name] = value || state.inherited?.[name] || "";
    }
    const rows = new Map<SeparatorReviewRow, Values>();
    for (const id of rowIds) {
      const values = rowValues(node, id);
      if (values)
        rows.set(
          {
            id,
            current: this.display(id, current),
            next: this.display(id, values),
          },
          values,
        );
    }
    this.reviewState = { blockId: node.attrs.id, version: state.version, rows };
    return [...rows.keys()];
  }

  private find(id: string) {
    let found: { node: Node; pos: number } | undefined;
    this.store.state.doc.descendants((node, pos) => {
      if (
        node.attrs.id === id &&
        definitionOf(this.store.canvas.codec, node.type)?.name === "core/separator"
      )
        found = { node, pos };
      return !found;
    });
    return found;
  }

  apply(blockId: string, rows: readonly SeparatorReviewRow[]): boolean {
    const target = this.find(blockId),
      review = this.reviewState;
    if (
      this.busy ||
      !target ||
      !review ||
      review.blockId !== blockId ||
      !rows.length ||
      review.version !== this.baseline?.version
    )
      return false;
    const attrs: Record<string, unknown> = {},
      patch: Values = {};
    const tr = this.store.state.tr.setMeta("addToHistory", false);
    for (const row of rows) {
      const values = review.rows.get(row);
      if (!values || JSON.stringify(rowValues(target.node, row.id)) !== JSON.stringify(values))
        return false;
      Object.assign(patch, values);
      for (const key of fields[row.id]) {
        attrs[key] = target.node.attrs[key];
        if (attrs[key] != null) tr.setNodeAttribute(target.pos, key, null);
      }
    }
    this.applied.push({ blockId, attrs, previous: { ...this.changes } });
    Object.assign(this.changes, patch);
    this.reviewState = null;
    this.store.canvas.view.dispatch(tr);
    this.preview();
    this.notify();
    this.onApply?.();
    return true;
  }

  undo(): boolean {
    if (this.busy) return false;
    const step = this.applied.pop();
    if (!step) return false;
    this.changes = step.previous;
    const target = this.find(step.blockId);
    if (target) {
      const tr = this.store.state.tr.setMeta("addToHistory", false),
        bindings = bindingsOf(target.node);
      for (const id of rowIds) {
        if (fields[id].some((name) => bindings[name] || target.node.attrs[name] != null)) continue;
        for (const name of fields[id])
          if (step.attrs[name] != null) tr.setNodeAttribute(target.pos, name, step.attrs[name]);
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
    const scope = `[data-npe-global-preview="${token}"] .np-block-separator`;
    const style = document.createElement("style");
    style.nonce = document.querySelector<HTMLScriptElement>("script[nonce]")?.nonce ?? "";
    // 临时主题预览与已保存的类规则一样，让兄弟区块自己的预设优先。
    const except = {
      backgroundColor: '[class*="-background-color"]',
      gradient: '[class*="-gradient-background"]',
      marginTop: '[class*="has-margin-top-"]',
      marginBottom: '[class*="has-margin-bottom-"]',
    };
    style.textContent = Object.entries(this.changes)
      .map(([key, value]) => {
        const name = key as keyof Values;
        const inherited = this.baseline?.inherited?.[name];
        if (!value && this.baseline?.values[name] === inherited) return "";
        const next = value || inherited || "revert";
        return `${scope}:not(${except[name]}){${cssKeys[name]}:${next}}`;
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
      if (link) {
        const url = new URL(link.href);
        url.searchParams.set("version", String(this.baseline!.version));
        link.addEventListener("load", () => overlay?.remove(), { once: true });
        link.href = url.href;
      } else overlay?.remove();
    } finally {
      this.busy = false;
      this.notify();
    }
  }

  destroy() {
    this.reviewRequest++;
    this.overlay?.remove();
    this.listeners.clear();
    this.onApply = undefined;
  }
}

const stores = new WeakMap<EditorStore, SeparatorGlobals>();
export function separatorGlobals(store: EditorStore): SeparatorGlobals {
  let state = stores.get(store);
  if (!state) {
    state = new SeparatorGlobals(store);
    stores.set(store, state);
  }
  return state;
}
