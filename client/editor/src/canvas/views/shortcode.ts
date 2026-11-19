/** 简码原文由 PM 管理，选择、剪贴板和历史与正文共用。 */
import { __ } from "@netpress/editor-sdk";
import type { NodeViewConstructor } from "prosemirror-view";
import { iconSvg } from "../../ui/icon";
import "./shortcode.css";

export const shortcodeView: NodeViewConstructor = () => {
  const dom = document.createElement("div");
  dom.className = "npe-shortcode";
  const label = document.createElement("div");
  label.className = "npe-shortcode__label";
  label.contentEditable = "false";
  label.append(iconSvg("shortcode", 24), document.createTextNode(__("Shortcode.Title")));
  const contentDOM = document.createElement("pre");
  contentDOM.className = "npe-shortcode__text";
  contentDOM.setAttribute("role", "textbox");
  contentDOM.setAttribute("aria-multiline", "true");
  contentDOM.setAttribute("aria-label", __("Shortcode.Text"));
  contentDOM.dataset.placeholder = __("Shortcode.Placeholder");
  dom.append(label, contentDOM);
  return { dom, contentDOM, ignoreMutation: mutation => mutation.type !== "selection" && label.contains(mutation.target) };
};
