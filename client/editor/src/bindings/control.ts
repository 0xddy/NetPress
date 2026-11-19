import type { BindingEditor, BindingEditorContext } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { Transaction } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import type { PluginSupport } from "../canvas/views/types";
import { queryContext } from "../canvas/query";
import { blockOf, type Codec } from "../serialize/json";
import { bindingsOf } from "./service";
import { customTextSource } from "./custom-text";
import {
  bindingFieldOmitted,
  bindingFieldEmpty,
  bindingFieldValue,
  FieldEdit,
  fieldChanges,
  readableTextField,
  textField,
} from "./field-edits";
import type { BoundTextSource } from "./field-text";
import type { QueryFieldTarget } from "./query-field-drafts";
import { blockEditingMode } from "../canvas/editing-mode";

export interface BindingControlHost {
  readonly view: EditorView;
  readonly codec: Codec;
  readonly plugins?: PluginSupport | null | undefined;
  readonly bindingForm?: HTMLFormElement | null | undefined;
}

/** 无 setter 的只读来源仍允许其他原生操作更新区块的回退属性。 */
export interface AttributeBindingControl extends BoundTextSource {
  readonly hasSetter: boolean;
  readonly richTextKey?: string;
  isOmitted(): boolean;
  isCleared(): boolean;
}

const modules = new WeakMap<EditorView, Map<string, BindingEditor | null>>();
export const BINDING_CONTROL_READY = "np-binding-control-ready";

function loadedModule(host: BindingControlHost, source: string) {
  let cache = modules.get(host.view);
  if (!cache) modules.set(host.view, (cache = new Map()));
  if (!cache.has(source)) {
    cache.set(source, null);
    void host.plugins?.bindingModules
      ?.load(source)
      ?.then((editor) => {
        if (!editor || host.view.isDestroyed) return;
        cache.set(source, editor);
        host.view.dom.dispatchEvent(new Event(BINDING_CONTROL_READY));
        host.view.dispatch(host.view.state.tr.setMeta(BINDING_CONTROL_READY, source));
      })
      .catch(() => {});
  }
  return cache.get(source);
}

/** 控件读写的是当前目标的来源字段。换目标或解除绑定后，已打开的弹窗不再有权写入。 */
export function bindingControl(
  host: BindingControlHost,
  node: Node,
  getPos: () => number | undefined,
  attribute: string,
  operation: "edit" | "media-reset" = "edit",
  queryOwner?: Pick<QueryFieldTarget, "id" | "type">,
): AttributeBindingControl | undefined {
  const binding = bindingsOf(node)[attribute];
  const form = host.bindingForm;
  const plugins = host.plugins;
  if (!binding || !form || !plugins?.host.contentType) return;
  const signature = JSON.stringify(binding);
  const current = () => {
    if (host.view.isDestroyed) return;
    const pos = getPos();
    const { doc } = host.view.state;
    if (
      pos === undefined ||
      pos < 0 ||
      pos >= doc.content.size ||
      (queryContext(host.view.state, pos) &&
        (!queryOwner || queryOwner.id !== plugins.host.contentId || queryOwner.type !== plugins.host.contentType))
    )
      return;
    const live = doc.nodeAt(pos);
    if (
      !live ||
      live.type !== node.type ||
      live.attrs.id !== node.attrs.id ||
      JSON.stringify(bindingsOf(live)[attribute]) !== signature
    )
      return;
    const preview = plugins.preview.getContext?.();
    if (
      (preview?.contentId != null && preview.contentId !== plugins.host.contentId) ||
      (preview?.contentType != null && preview.contentType !== plugins.host.contentType)
    )
      return;
    return live;
  };
  if (!current()) return;
  const key = binding.args?.key;
  if (binding.source === "core/field" && typeof key === "string") {
    const richText = readableTextField(form, key)?.dataset.npBindingRichtext === "true";
    if (richText && !(
      node.type.name === "core_image" && attribute === "caption" ||
      attribute === "text" && ["core_paragraph", "core_heading", "core_list_item", "core_button"].includes(node.type.name)
    )) return;
    return {
      hasSetter: true,
      ...(richText ? { richTextKey: key } : {}),
      read: () => {
        if (!current()) return;
        const value = bindingFieldValue(form, key);
        return richText && value === "" && !bindingFieldEmpty(form, key) ? undefined : value;
      },
      isOmitted: () => !!current() && bindingFieldOmitted(form, key),
      isCleared: () => !!current() && (bindingFieldOmitted(form, key) || bindingFieldEmpty(form, key)),
      editable: () => {
        const pos = getPos();
        return !!(host.view.editable && current() && textField(form, key) &&
          (!richText || (pos !== undefined && blockEditingMode(host.view.state, pos) !== "disabled")));
      },
      edits: (value) => ({ [key]: value }),
      resetEdits: () => ({ [key]: undefined }),
    };
  }
  if (binding.source.startsWith("core/")) return;
  const editor = loadedModule(host, binding.source);
  if (!editor) return;
  const context = (observe?: (key: string) => void): BindingEditorContext | undefined => {
    const live = current();
    if (!live) return;
    return {
      block: blockOf(host.codec, live),
      binding,
      attribute,
      contentType: plugins.host.contentType!,
      contentId: plugins.host.contentId ?? null,
      getField: (name) => {
        if (typeof name !== "string" || !current()) return;
        if (readableTextField(form, name)?.dataset.npBindingRichtext === "true") return;
        observe?.(name);
        return bindingFieldValue(form, name);
      },
    };
  };
  const cleared = (includeEmpty: boolean) => {
    let omitted = false;
    let empty = false;
    const ctx = context((name) => {
      omitted ||= bindingFieldOmitted(form, name);
      empty ||= bindingFieldEmpty(form, name);
    });
    if (!ctx) return false;
    try {
      const value = editor.getValues(ctx);
      return (omitted && (value === undefined || value === "")) || (includeEmpty && empty && value === "");
    } catch {
      return false;
    }
  };
  const isOmitted = () => cleared(false);
  // WP 的按钮高级选项和媒体重置直接调用来源 setter；canUserEditValue 控制普通编辑入口。
  // 仍由当前区块校验、宿主可编辑状态和字段事务校验限制实际写入。
  const directOptionWrite =
    (node.type.name === "core_button" && (attribute === "target" || attribute === "rel")) ||
    (operation === "media-reset" &&
      node.type.name === "core_image" &&
      (attribute === "src" || attribute === "alt"));
  const source = customTextSource(editor, context, isOmitted, directOptionWrite);
  return {
    ...source,
    hasSetter: typeof editor.setValues === "function",
    editable: () => host.view.editable && source.editable(),
    isOmitted,
    isCleared: () => cleared(true),
  };
}

/** 同一次替换可同时包含字段和未绑定的区块属性。调用者在整次操作有效时才派发事务。 */
export function stageBindingValue(
  tr: Transaction,
  form: HTMLFormElement | null | undefined,
  source: (BoundTextSource & Pick<AttributeBindingControl, "richTextKey">) | undefined,
  value: string | undefined,
): boolean {
  if (!form || !source?.editable()) return false;
  const staged = new Map<string, FieldEdit>();
  for (const step of tr.steps) {
    if (step instanceof FieldEdit && step.target === "field") staged.set(step.key, step);
  }
  const edits =
    value === undefined && source.resetEdits ? source.resetEdits() : source.edits(value ?? "");
  const changes = fieldChanges(form, edits, staged, value === undefined && !!source.resetEdits, source.richTextKey);
  if (!changes) return false;
  for (const change of changes) tr.step(change);
  return true;
}
