/** 查询标题通过服务端预览获取，始终只读，不保存示例文字。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import type { ViewContext } from "./types";

export function queryTitleView(context: ViewContext, codec: Codec, definition: BlockDefinition) {
  return pluginView(context, codec, definition, { initialHtml: (node: Node) => {
    const level = Math.max(0, Math.min(6, Number(node.attrs.level ?? 1)));
    const element = document.createElement(level ? `h${level}` : "p");
    const attrs = wrapperAttrs(definition, node.attrs);
    element.className = `np-block-query-title ${attrs.class ?? ""}`;
    element.style.cssText = attrs.style ?? "";
    element.style.textAlign = node.attrs.textAlign ?? "";
    element.id = attrs.id ?? "";
    element.textContent = (node.attrs.type === "archive" ? (node.attrs.showPrefix ? __("QueryTitle.ArchiveExample") : __("QueryTitle.ArchivePlaceholder")) : (node.attrs.type === "search" ? (node.attrs.showSearchTerm ? __("QueryTitle.SearchExample") : __("QueryTitle.SearchTitle")) : (node.attrs.type === "post-type" ? (node.attrs.showPrefix ? __("QueryTitle.PostTypeExample") : __("QueryTitle.Name")) : __("QueryTitle.UnsupportedType"))));
    if (!["archive", "search", "post-type"].includes(String(node.attrs.type))) element.setAttribute("role", "alert");
    return element.outerHTML;
  } });
}
