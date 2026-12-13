// 经典编辑器模块入口（@netpress/editor/classic）：负责挂载页面实例，并对外导出短代码可视化扩展 API。

import { ClassicEditor, sendToEditor } from "./editor";
import {
  getClassicEditor,
  onClassicEditorReady,
  publishClassicApi,
  registerClassicShortcodeView,
} from "./shortcodes";

export { ClassicEditor, sendToEditor };
export {
  getClassicEditor,
  onClassicEditorReady,
  registerClassicShortcodeView,
  type ClassicEditorHandle,
  type ClassicShortcodeActionReason,
  type ClassicShortcodeActionResult,
  type ClassicShortcodeApi,
  type ClassicShortcodeAtomView,
  type ClassicShortcodeContainerHeaderView,
  type ClassicShortcodeKind,
  type ClassicShortcodeRenderContext,
  type ClassicShortcodeViewSpec,
} from "./shortcodes";

/** 挂载点 ctx（服务端写在 script[data-np-ctx] 里）。 */
interface ClassicContext {
  /** 编辑器外壳（.npc-wrap）的选择器。 */
  wrap?: string;
  /** 服务端已登记的短代码标签清单，供字数统计在视图插件注册前保持口径一致。 */
  shortcodes?: readonly string[];
}

publishClassicApi({
  registerClassicShortcodeView,
  getClassicEditor,
  onClassicEditorReady,
});

/** 挂载：返回卸载函数。 */
export default function mount(_el: HTMLElement, ctx: ClassicContext): () => void {
  const wrap = document.querySelector<HTMLElement>(ctx.wrap ?? ".npc-wrap");
  const textarea = wrap?.querySelector<HTMLTextAreaElement>("textarea.npc-area");
  const container = wrap?.querySelector<HTMLElement>(".npc-container");
  if (!wrap || !textarea || !container) {
    return () => {};
  }

  const editor = new ClassicEditor(
    wrap,
    container,
    textarea,
    false,
    Array.isArray(ctx.shortcodes) ? ctx.shortcodes : [],
  );
  return () => editor.destroy();
}
