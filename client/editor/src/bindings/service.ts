/** 动态属性绑定：字段发现走服务端，绑定声明与原始属性分别保存。 */
import { apiFetch, type Block, type BlockBinding } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { NodeSelection, type Command } from "prosemirror-state";
import type { AttributeSchema, AttributeType, BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR, EXTRA_ATTRS } from "../schema/schema";
import { consumedAttribute } from "../schema/canvas";
import { blockOf } from "../serialize/json";
import type { BlockTarget } from "../canvas/blocks";
import type { EditorStore } from "../ui/store";
import { queryContext } from "../canvas/query";

export interface BindingField {
  readonly name: string;
  readonly label: string;
  readonly type: AttributeType;
  readonly args?: Readonly<Record<string, unknown>>;
  readonly value?: unknown;
}

export interface BindingSource {
  readonly name: string;
  readonly label: string;
  readonly fields: readonly BindingField[];
}

export function bindingsOf(node: Node): NonNullable<Block["bindings"]> {
  return (node.attrs[BINDINGS_ATTR] as Block["bindings"]) ?? {};
}

export function hasBindings(node: Node): boolean {
  return Object.keys(bindingsOf(node)).length > 0;
}

/** WordPress 属性面板和保存注释使用同一个键，编辑器命令仍使用本站 schema。 */
export function bindingAttributeLabel(block: string, attribute: string): string {
  if (
    (block === "core/paragraph" || block === "core/heading" || block === "core/list-item") &&
    attribute === "text"
  )
    return "content";
  if (block === "core/image" && attribute === "src") return "url";
  if (block === "core/image" && attribute === "media") return "id";
  if (block === "core/button" && attribute === "target") return "linkTarget";
  return attribute;
}

/** 仅面板读取 WXR 的惰性声明；不把第三方来源注册成可执行绑定。 */
export function panelBindingsOf(
  node: Node,
  definition: BlockDefinition,
): NonNullable<Block["bindings"]> {
  const declarations: unknown = node.attrs[EXTRA_ATTRS]?.wpBindingDeclarations;
  const bindings = { ...bindingsOf(node) };
  if (!declarations || typeof declarations !== "object" || Array.isArray(declarations))
    return bindings;
  for (const [attribute, schema] of Object.entries(definition.attributes)) {
    if (!schema.bindable || bindings[attribute]) continue;
    const declaration: unknown = (declarations as Record<string, unknown>)[
      bindingAttributeLabel(definition.name, attribute)
    ];
    if (!declaration || typeof declaration !== "object" || Array.isArray(declaration)) continue;
    const value = declaration as Record<string, unknown>;
    if (typeof value.source !== "string" || !value.source) continue;
    bindings[attribute] = value as unknown as BlockBinding;
  }
  return bindings;
}

/** 标量只和同类属性匹配；URL / 富文本 / 颜色都是字符串，媒体引用保留专用类型。 */
export function bindingMatches(attribute: AttributeSchema, field: BindingField): boolean {
  const kind = (type: AttributeType) => {
    if (["richtext", "url", "color"].includes(type)) return "string";
    if (type === "integer") return "number";
    return type;
  };
  // 媒体 ID 允许连接整数来源，也接受媒体引用字段。
  if (attribute.type === "media") return field.type === "media" || field.type === "integer";
  return attribute.type !== "enum" && kind(attribute.type) === kind(field.type);
}

export function boundContent(node: Node, definition: BlockDefinition): boolean {
  const attribute = consumedAttribute(definition) ?? definition.content.attribute;
  return !!attribute && !!bindingsOf(node)[attribute];
}

export async function loadBindingSources(
  store: EditorStore,
  target: BlockTarget,
  signal?: AbortSignal,
): Promise<readonly BindingSource[]> {
  if (!store.context) return [];
  const query = queryContext(store.canvas.view.state, target.pos);
  // 模板绑定的是查询结果，字段定义应来自查询类型，不能拿编辑页的草稿值冒充结果。
  const context = query
    ? { contentType: String(query.node.attrs.postType ?? "post") }
    : store.canvas.plugins?.preview.getContext?.();
  const response = await apiFetch<{ items: readonly BindingSource[] }>(
    store.context,
    `${store.context.apiBase}/blocks/bindings`,
    {
      body: {
        block: blockOf(store.canvas.codec, target.node),
        context,
      },
      signal,
    },
  );
  return query
    ? response.items.map((source) =>
        source.name === "core/content" || source.name === "core/field"
          ? { ...source, fields: source.fields.map(({ value: _value, ...field }) => field) }
          : source,
      )
    : response.items;
}

/** 按稳定 ID 修改绑定，不覆盖值，也不抢画布焦点。null 解除一项，属性名 null 清空全部。 */
export function setBinding(
  id: string,
  attribute: string | null,
  binding: BlockBinding | null,
  nativeSlot?: string,
): Command {
  return (state, dispatch) => {
    let pos: number | null = null;
    let node: Node | null = null;
    state.doc.descendants((current, position) => {
      if (pos !== null) return false;
      if (current.attrs.id === id) {
        pos = position;
        node = current;
        return false;
      }
      return true;
    });
    if (pos === null || node === null) return false;
    const found = node as Node;
    const bindings = attribute === null ? {} : { ...bindingsOf(found) };
    if (attribute !== null) {
      if (binding) bindings[attribute] = binding;
      else delete bindings[attribute];
    }
    if (dispatch) {
      // 显式替换或清除绑定后，导出时不能再次还原被替换的第三方声明。
      const extra = { ...found.attrs[EXTRA_ATTRS] };
      if (
        extra.wpBindingDeclarations &&
        (attribute === null ||
          (nativeSlot && Object.hasOwn(extra.wpBindingDeclarations, nativeSlot)))
      ) {
        const remaining = { ...extra.wpBindingDeclarations };
        if (nativeSlot) delete remaining[nativeSlot];
        if (attribute === null || !Object.keys(remaining).length)
          delete extra.wpBindingDeclarations;
        else extra.wpBindingDeclarations = remaining;
      }
      const tr = state.tr.setNodeMarkup(pos, undefined, {
        ...found.attrs,
        [EXTRA_ATTRS]: Object.keys(extra).length ? extra : null,
        [BINDINGS_ATTR]: Object.keys(bindings).length > 0 ? bindings : null,
      });
      tr.setSelection(NodeSelection.create(tr.doc, pos));
      dispatch(closeHistory(tr));
    }
    return true;
  };
}
