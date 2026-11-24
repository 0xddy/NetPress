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
            } catch (error) {
              console.error("[editor] 重置绑定字段失败", error); // i18n: ignore — 开发者诊断。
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
      } catch (error) {
        console.error("[editor] 读取绑定字段失败", error); // i18n: ignore — 开发者诊断。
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
      } catch (error) {
        console.error("[editor] 检查绑定字段可编辑性失败", error); // i18n: ignore — 开发者诊断。
        return false;
      }
    },
    edits(value) {
      try {
        const current = context();
        if (current && this.editable()) return editor.setValues!(current, value);
      } catch (error) {
        console.error("[editor] 写入绑定字段失败", error); // i18n: ignore — 开发者诊断。
      }
      return undefined;
    },
  };
}
