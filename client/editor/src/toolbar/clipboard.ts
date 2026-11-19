/**
 * 区块的复制：复制成剪贴板（HTML + 纯文本，ProseMirror 自己的格式能原样粘回画布）、复制成前台 HTML（服务端渲染）。
 */
import type { EditorView } from "prosemirror-view";
import type { BlockSpan } from "../canvas/blocks";
import { docToTree } from "../serialize/json";
import type { EditorStore } from "../ui/store";

async function writeClipboard(html: string, text: string): Promise<boolean> {
  try {
    if (typeof ClipboardItem !== "undefined" && navigator.clipboard?.write) {
      await navigator.clipboard.write([
        new ClipboardItem({
          "text/html": new Blob([html], { type: "text/html" }),
          "text/plain": new Blob([text], { type: "text/plain" }),
        }),
      ]);
      return true;
    }
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // 没权限 / 不是安全上下文：下面告诉用户用 Ctrl C
  }
  return false;
}

/** 把一段区块复制到剪贴板（与 Ctrl C 一样的格式）。 */
export function copyBlocks(view: EditorView, span: BlockSpan, data?: DataTransfer): Promise<boolean> {
  const slice = view.state.doc.slice(span.from, span.to);
  const { dom, text } = view.serializeForClipboard(slice);
  if (data) {
    data.setData("text/html", dom.innerHTML);
    data.setData("text/plain", text);
    return Promise.resolve(true);
  }
  return writeClipboard(dom.innerHTML, text);
}

/** 让服务端把一段区块渲染成前台 HTML（POST /blocks/render）。 */
export async function renderBlocksHtml(
  store: EditorStore,
  span: BlockSpan,
): Promise<string | null> {
  const context = store.context;
  if (!context) return null;
  const { codec, schema } = store.canvas;
  const content = store.state.doc.slice(span.from, span.to).content;
  const tree = docToTree(codec, schema.nodes.doc!.create(null, content));
  try {
    const response = await fetch(`${context.apiBase}/blocks/render`, {
      method: "POST",
      credentials: "same-origin",
      headers: {
        "Content-Type": "application/json",
        Accept: "application/json",
        [context.csrf.header]: context.csrf.token,
      },
      body: JSON.stringify({ tree }),
    });
    if (!response.ok) return null;
    const body = (await response.json()) as { html?: string };
    return typeof body.html === "string" ? body.html : null;
  } catch {
    return null;
  }
}

/** 复制前台 HTML。 */
export async function copyBlocksHtml(store: EditorStore, span: BlockSpan): Promise<boolean> {
  const html = await renderBlocksHtml(store, span);
  if (html === null) return false;
  try {
    await navigator.clipboard.writeText(html);
    return true;
  } catch {
    return false;
  }
}
