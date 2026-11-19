import type { Block, BlockBinding } from "./blocks.js";

/** 绑定模块读取当前文章暂存的文本字段；未提供的字段返回 undefined。 */
export interface BindingEditorContext {
  readonly block: Block;
  readonly attribute: string;
  readonly binding: BlockBinding;
  readonly contentId: number | null;
  readonly contentType: string;
  getField(key: string): string | undefined;
}

/** 一个属性的一次编辑可以同时改动多个字段；编辑器把这些改动合为一个可撤销步骤。 */
export interface BindingEditor {
  getValues(context: BindingEditorContext): string | undefined;
  canUserEditValue?(context: BindingEditorContext): boolean;
  setValues?(context: BindingEditorContext, value: string): Readonly<Record<string, string>>;
  /** 图片重置时可将字段暂存为 undefined，保存保留原值。空字符串仍表示普通字段清空。 */
  resetValues?(context: BindingEditorContext): Readonly<Record<string, string | undefined>>;
}

/** 绑定来源编辑模块的默认导出。返回的字段更改随文章一起提交并经过服务端校验。 */
export function defineBindingEditor(source: BindingEditor): BindingEditor {
  return source;
}
