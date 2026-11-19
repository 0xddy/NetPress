import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";

export interface HtmlCode {
  readonly html: string;
  readonly css: string;
  readonly js: string;
}

/** 与原生自定义 HTML 一致，只拆分首个带专用标记的样式和脚本。 */
export function parseContent(content = ""): HtmlCode {
  if (!content.trim()) return { html: "", css: "", js: "" };
  const doc = document.implementation.createHTMLDocument("");
  doc.body.innerHTML = content;
  const style = doc.body.querySelector('style[data-wp-block-html="css"]');
  const css = style?.textContent?.trim() ?? "";
  style?.remove();
  const script = doc.body.querySelector('script[data-wp-block-html="js"]');
  const js = script?.textContent?.trim() ?? "";
  script?.remove();
  return { html: doc.body.innerHTML.trim(), css, js };
}

/** 专用 CSS、JavaScript 和 HTML 共用一个正文字符串，不增加文档属性。 */
export function serializeContent({ html = "", css = "", js = "" }: Partial<HtmlCode>): string {
  const parts: string[] = [];
  if (css.trim()) parts.push(`<style data-wp-block-html="css">\n${css}\n</style>`);
  if (js.trim()) parts.push(`<script data-wp-block-html="js">\n${js}\n</script>`);
  if (html.trim()) parts.push(html);
  return parts.join("\n\n");
}

/** 编辑锁向后代继承；结构移动和删除锁仍允许修改正文。 */
export function htmlEditingBlocked(doc: Node, pos: number): boolean {
  const node = doc.nodeAt(pos);
  if (!node || bindingsOf(node).html) return true;
  const locked = (entry: Node) =>
    entry.attrs.lock?.editing === true || entry.attrs.templateLock === "contentOnly";
  if (locked(node)) return true;
  const resolved = doc.resolve(pos);
  for (let depth = resolved.depth; depth > 0; depth--) {
    if (locked(resolved.node(depth))) return true;
  }
  return false;
}
