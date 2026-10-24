/**
 * 行内富文本控件（图片说明、引用出处这类不是内容属性的 HTML 串）。
 * 这一期就是多行文本，第 8 周再考虑挂一个小 ProseMirror。
 */
import { TextControl } from "./TextControl";
import type { RichTextControlProps } from "./types";

/** 默认的帮助文字。 */
const HELP = "可以写简单的 HTML 标签";

/** 行内富文本控件。 */
export function RichTextControl(props: RichTextControlProps) {
  return (
    <TextControl
      id={props.id}
      label={props.label}
      value={props.value}
      onChange={props.onChange}
      help={props.help ?? HELP}
      disabled={props.disabled}
      multiline
    />
  );
}
