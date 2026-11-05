import type { EditorView } from "prosemirror-view";

/** 引文字段将自己的编辑视图交给画布浮动工具栏，命令始终作用于这个选区。 */
export const QUOTE_FORMAT_EVENT = "npe-quote-format";

export interface QuoteFormatDetail {
  readonly blockId: string;
  readonly view: EditorView;
  readonly action: "selection" | "link" | "close";
  readonly label?: string;
  readonly withoutInteractiveFormatting?: boolean;
}

export function notifyQuoteFormat(owner: EditorView, detail: QuoteFormatDetail): void {
  owner.dom.dispatchEvent(new CustomEvent<QuoteFormatDetail>(QUOTE_FORMAT_EVENT, { detail }));
}
