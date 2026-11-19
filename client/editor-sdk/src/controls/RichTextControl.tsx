/**
 * 行内富文本控件（图片说明、引用出处这类不是内容属性的 HTML 串）。
 * 这一期就是多行文本，第 8 周再考虑挂一个小 ProseMirror。
 */
import { __ } from "../i18n.js";
import { TextControl } from "./TextControl.js";
import type { RichTextControlProps } from "./types.js";

/** 行内富文本控件。 */
export function RichTextControl(props: RichTextControlProps) {
  return (
    <TextControl
      id={props.id}
      label={props.label}
      value={props.value}
      onChange={props.onChange}
      help={props.help ?? __("RichTextControl.BasicHTMLTagsAreAllowed")}
      disabled={props.disabled}
      multiline
    />
  );
}
