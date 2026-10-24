/**
 * `@netpress/editor`：后台 JS 应用页的入口，默认导出 mount(el, ctx)。
 * 启动时从 GET {apiBase}/blocks 取区块定义（取不到就用内置的核心区块镜像），再起工具条与画布；
 * 宿主把区块树放在 `data-np-body` 指向的 textarea 里，编辑器写回去并触发 input 事件（与第 3 周编辑器的契约相同）。
 */
import type { BlockTree } from "@netpress/editor-sdk";
import { createCanvas, type Canvas } from "./canvas/create";
import { CORE_BLOCKS, type BlockDefinition } from "./schema/definitions";
import { createBar } from "./ui/bar";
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

/** 取区块定义：GET /blocks 的 items；失败时退回内置镜像（能编辑核心区块，插件区块按未知保留）。 */
export async function loadDefinitions(
  apiBase: string,
  fetcher: typeof fetch = fetch,
): Promise<readonly BlockDefinition[]> {
  try {
    const response = await fetcher(`${apiBase}/blocks`, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const body = (await response.json()) as { items?: BlockDefinition[] };
    if (!body.items || body.items.length === 0) throw new Error("定义列表是空的");
    return body.items;
  } catch (error) {
    console.warn("[editor] 取不到区块定义，先用内置的核心区块", error);
    return CORE_BLOCKS;
  }
}

/** 在挂载点里起编辑器（工具条 + 画布），同步给的定义；供入口与测试用。 */
export function createEditor(
  element: HTMLElement,
  definitions: readonly BlockDefinition[],
  textarea: HTMLTextAreaElement | null,
): Canvas {
  element.classList.add("npe-editor");
  const canvasHost = document.createElement("div");
  const canvas = createCanvas(canvasHost, {
    definitions,
    tree: readTree(textarea),
    onChange(tree) {
      bar.update();
      if (!textarea) return;
      textarea.value = JSON.stringify(tree);
      textarea.dispatchEvent(new Event("input", { bubbles: true }));
    },
    onTransaction(transaction) {
      if (!transaction.docChanged) bar.update();
    },
  });
  const bar = createBar(canvas.view);
  element.append(bar.element, canvasHost);
  const destroy = canvas.destroy;
  return {
    ...canvas,
    destroy() {
      destroy();
      bar.element.remove();
      canvasHost.remove();
      element.classList.remove("npe-editor");
    },
  };
}

/** 挂载编辑器；返回卸载函数。定义是异步取的，卸载早于取回时画布不再创建。 */
export default function mount(element: HTMLElement, context: MountContext): () => void {
  const selector = element.dataset.npBody ?? "";
  const textarea = selector ? document.querySelector<HTMLTextAreaElement>(selector) : null;
  let canvas: Canvas | null = null;
  let disposed = false;
  void loadDefinitions(context.apiBase).then((definitions) => {
    if (disposed) return;
    canvas = createEditor(element, definitions, textarea);
  });
  return () => {
    disposed = true;
    canvas?.destroy();
    canvas = null;
  };
}

export { createCanvas } from "./canvas/create";
export { CORE_BLOCKS } from "./schema/definitions";
