/**
 * 区块的 JS 编辑模块（docs/design/18「JS 编辑模块」、38 决定 7）。
 * 区块定义的 `editor` 指向插件 wwwroot 下的 ES 模块，默认导出 `defineBlockEditor({...})`；
 * 编辑器在画布里第一次遇到这种区块时动态 import 它。没有编辑模块的区块是「自动生成的检查器 + 服务端预览」。
 *
 * ```ts
 * import { defineBlockEditor, InspectorPanel, ToggleControl } from "@netpress/editor-sdk";
 * export default defineBlockEditor<{ showMap: boolean }>({
 *   inspector: ({ attrs, setAttrs }) => (
 *     <InspectorPanel title="地图">
 *       <ToggleControl id="map" label="显示地图" value={attrs.showMap} onChange={(v) => setAttrs({ showMap: v })} />
 *     </InspectorPanel>
 *   ),
 * });
 * ```
 */
import type { ComponentChildren } from "preact";
import type { Block, BlockAttributes } from "./blocks.js";

/** 编辑模块拿到的宿主信息：后台挂载上下文里的那几样 + 正在编辑的内容。 */
export interface BlockEditContext {
  /** API 基址（`/api/v1`）。 */
  readonly apiBase: string;
  /** 防伪令牌：写请求带上这个头。 */
  readonly csrf: { readonly header: string; readonly token: string };
  readonly locale: string;
  readonly user: {
    readonly id: number;
    readonly name: string;
    readonly capabilities: readonly string[];
  };
  /** 正在编辑的内容；新建时 contentId 为 null。 */
  readonly contentId: number | null;
  readonly contentType: string | null;
}

/** 一个属性的 schema（GET /api/v1/blocks 里的形状；编辑模块按它取缺省值、范围）。 */
export interface AttributeSchemaInfo {
  /** content 为作者内容，local 为编辑器局部值；未声明时为空。 */
  readonly role?: "content" | "local" | null | undefined;
  /** string / integer / number / boolean / enum / array / object / richtext / media / ref / color / url。 */
  readonly type: string;
  readonly title?: string | undefined;
  readonly default?: unknown;
  readonly values?: readonly string[] | undefined;
  readonly min?: number | undefined;
  readonly max?: number | undefined;
  readonly maxLength?: number | null | undefined;
  readonly pattern?: string | null | undefined;
  readonly required?: boolean | undefined;
  readonly items?: string | null | undefined;
  readonly to?: string | null | undefined;
}

/** 区块定义里编辑模块用得到的那部分（完整定义见 GET /api/v1/blocks）。 */
export interface BlockDefinitionInfo {
  readonly name: string;
  readonly title: string;
  readonly icon: string;
  readonly pluginId?: string | undefined;
  /** 属性 schema（名 → schema）。 */
  readonly attributes: Readonly<Record<string, AttributeSchemaInfo>>;
}

/** 编辑模块的 edit / inspector / toolbar 收到的参数。 */
export interface BlockEditProps<TAttrs extends BlockAttributes = BlockAttributes> {
  /** 区块 id。 */
  readonly id: string;
  /** 区块类型名。 */
  readonly name: string;
  readonly attrs: TAttrs;
  /** 改属性（只给改了的那几个）；进撤销历史。 */
  readonly setAttrs: (patch: Partial<TAttrs>) => void;
  /** 这块现在是不是选中的。 */
  readonly selected: boolean;
  /** 服务端渲染的预览（POST /api/v1/blocks/render，防抖 300 ms、按属性缓存）：当成元素放进你的界面里。 */
  readonly preview: () => ComponentChildren;
  readonly context: BlockEditContext;
  readonly definition: BlockDefinitionInfo;
  /** 子区块（容器型区块才有）。 */
  readonly children?: readonly Block[] | undefined;
}

/** 一个区块的编辑模块。 */
export interface BlockEditorDefinition<TAttrs extends BlockAttributes = BlockAttributes> {
  /** 画布里这块长什么样（可选）。省略时默认沿用服务端预览 `props.preview()`。 */
  readonly edit?: ((props: BlockEditProps<TAttrs>) => ComponentChildren) | undefined;
  /** 画布区域是否由编辑模块自行处理交互输入。省略 `edit` 时默认 `false`；提供 `edit` 时默认 `true`，仅作只读展示时可设为 `false` 以便点击整块选中。 */
  readonly canvasInteractive?: boolean | undefined;
  /** 检查器里追加的面板（排在自动生成的属性控件后面）。 */
  readonly inspector?: ((props: BlockEditProps<TAttrs>) => ComponentChildren) | undefined;
  /** 区块工具栏中间那一段追加的按钮。 */
  readonly toolbar?: ((props: BlockEditProps<TAttrs>) => ComponentChildren) | undefined;
  /** 缺省生成属性控件。false 关闭整组；属性映射中值为 false 的键由插件自行呈现。 */
  readonly autoInspector?:
    boolean | Readonly<Partial<Record<keyof TAttrs & string, boolean>>> | undefined;
}

/** 声明一个区块编辑模块（给类型推断用，原样返回）。 */
export function defineBlockEditor<TAttrs extends BlockAttributes = BlockAttributes>(
  definition: BlockEditorDefinition<TAttrs>,
): BlockEditorDefinition<TAttrs> {
  return definition;
}

/** 动态 import 回来的东西是不是一个编辑模块（默认导出须至少包含一个有效的插槽函数）。 */
export function isBlockEditor(value: unknown): value is BlockEditorDefinition {
  if (typeof value !== "object" || value === null) return false;
  const candidate = value as Record<string, unknown>;
  const validSlot = (key: "edit" | "inspector" | "toolbar") =>
    candidate[key] === undefined || typeof candidate[key] === "function";
  if (!validSlot("edit") || !validSlot("inspector") || !validSlot("toolbar")) return false;
  if (
    candidate.canvasInteractive !== undefined &&
    typeof candidate.canvasInteractive !== "boolean"
  ) {
    return false;
  }
  if (
    candidate.autoInspector !== undefined &&
    typeof candidate.autoInspector !== "boolean" &&
    (typeof candidate.autoInspector !== "object" ||
      candidate.autoInspector === null ||
      Array.isArray(candidate.autoInspector))
  ) {
    return false;
  }
  return (
    typeof candidate.edit === "function" ||
    typeof candidate.inspector === "function" ||
    typeof candidate.toolbar === "function"
  );
}
