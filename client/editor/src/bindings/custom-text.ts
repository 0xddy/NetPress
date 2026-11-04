/** 自定义来源只读当前文章的暂存字段，返回值仍经通用字段事务整体校验。 */
import type { BindingEditor, BindingEditorContext } from "@netpress/editor-sdk";
import type { BoundTextSource } from "./field-text";

export function customTextSource(
  editor: BindingEditor,
  context: () => BindingEditorContext | undefined,
  isOmitted: () => boolean,
  directOptionWrite = false,
): BoundTextSource {
  return {
    ...(editor.resetValues
      ? {
          resetEdits() {
            try {
              const current = context();
              if (current) return editor.resetValues!(current);
            } catch {
              // 与普通写入一致，模块异常时放弃整次操作。
            }
            return undefined;
          },
        }
      : {}),
    read() {
      try {
        const current = context();
        const value = current && editor.getValues(current);
        return typeof value === "string" ? value : undefined;
      } catch {
        return undefined;
      }
    },
    editable() {
      try {
        const current = context();
        return (
          !!current &&
          typeof editor.setValues === "function" &&
          (directOptionWrite || editor.canUserEditValue?.(current) === true) &&
          (directOptionWrite || typeof editor.getValues(current) === "string" || isOmitted())
        );
      } catch {
        return false;
      }
    },
    edits(value) {
      try {
        const current = context();
        if (current && this.editable()) return editor.setValues!(current, value);
      } catch {
        // 模块异常不得留下半次写入。
      }
      return undefined;
    },
  };
}
