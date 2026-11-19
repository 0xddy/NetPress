/** 正文与独立引文共用的可用格式，顺序与 WordPress 对齐。 */
import { __ } from "@netpress/editor-sdk";

export function formatOptions() {
  return [
    { mark: "sup", label: __("BlockFormats.Superscript") },
    { mark: "sub", label: __("BlockFormats.Subscript") },
    { mark: "code", label: __("BlockFormats.InlineCode"), key: "Shift+Alt+X" },
    { mark: "inlineImage", label: __("BlockFormats.InlineImage") },
    { mark: "strike", label: __("Main.Strikethrough"), key: "Shift+Alt+D" },
    { mark: "inlineMath", label: __("InlineMath.Title") },
    { mark: "footnote", label: __("Footnotes.Insert") },
    { mark: "language", label: __("Common.Language") },
    { mark: "kbd", label: __("BlockFormats.KeyboardInput") },
    { mark: "mark", label: __("BlockFormats.Highlight") },
  ];
}
