/**
 * `@netpress/editor`：后台 JS 应用页的入口，默认导出 mount(el, ctx)。
 * 第 1 周：只挂画布（内核验证）；宿主把区块树放在 `data-np-body` 指向的 textarea 里，编辑器写回去并触发 input 事件（与第 3 周编辑器的契约相同）。
 */
import type { BlockTree } from "@netpress/editor-sdk";
import { createCanvas, type Canvas } from "./canvas/create";
import { CORE_BLOCKS } from "./schema/definitions";
import "./editor.css";

/** 宿主给的上下文（与 SDK AdminModulePage 的说明一致）。 */
export interface MountContext {
  readonly apiBase: string;
  readonly csrf: { readonly header: string; readonly token: string };
  readonly user: {
    readonly id: number;
    readonly name: string;
    readonly capabilities: readonly string[];
  };
  readonly locale: string;
  readonly page: { readonly url: string; readonly title: string; readonly pluginId: string };
}

function readTree(textarea: HTMLTextAreaElement | null): BlockTree | null {
  if (!textarea || !textarea.value.trim()) return null;
  try {
    return JSON.parse(textarea.value) as BlockTree;
  } catch {
    return null;
  }
}

/** 挂载编辑器；返回卸载函数。 */
export default function mount(element: HTMLElement, _context: MountContext): () => void {
  const selector = element.dataset.npBody ?? "";
  const textarea = selector ? document.querySelector<HTMLTextAreaElement>(selector) : null;
  const canvas: Canvas = createCanvas(element, {
    definitions: CORE_BLOCKS,
    tree: readTree(textarea),
    onChange(tree) {
      if (!textarea) return;
      textarea.value = JSON.stringify(tree);
      textarea.dispatchEvent(new Event("input", { bubbles: true }));
    },
  });
  return () => canvas.destroy();
}

export { createCanvas } from "./canvas/create";
export { CORE_BLOCKS } from "./schema/definitions";
