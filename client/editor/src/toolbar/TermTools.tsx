/** 术语叶子的工具栏只改变展示属性，动态内容始终只读。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToolbarMenu } from "./ToolbarParts";

export function TermTools({ store, node }: { readonly store: EditorStore; readonly node: Node }) {
  const count = node.type.name === "core_term_count";
  const key = count ? "bracketType" : "level";
  const can = () => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      findById(view.state.doc, String(node.attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node &&
      !bindingsOf(node)[key]
    );
  };
  const change = (value: unknown) => {
    if (!can() || value === node.attrs[key]) return;
    const view = store.canvas.view;
    setBlockAttrs({ [key]: value })(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const brackets = [
    ["none", "#", () => __("TermsQuery.NoBrackets")],
    ["round", "(#)", () => __("TermsQuery.RoundBrackets")],
    ["square", "[#]", () => __("TermsQuery.SquareBrackets")],
    ["curly", "{#}", () => __("TermsQuery.CurlyBrackets")],
    ["angle", "<#>", () => __("TermsQuery.AngleBrackets")],
  ] as const;
  const levels = Array.from({ length: 7 }, (_, level) => level).filter(
    (level) => !Array.isArray(node.attrs.levelOptions) || node.attrs.levelOptions.includes(level),
  );
  return (
    <ToolbarMenu
      label={(count ? __("TermsQuery.Brackets") : __("TermsQuery.Level"))}
      text={
        count
          ? brackets.find(([value]) => value === node.attrs.bracketType)?.[1]
          : node.attrs.level
            ? `H${node.attrs.level}`
            : "P"
      }
      disabled={!can()}
      groups={[
        {
          items: count
            ? brackets.map(([value, label, title]) => ({
                id: value,
                label: `${label} ${title()}`,
                radio: true,
                checked: node.attrs.bracketType === value,
                onSelect: () => change(value),
              }))
            : levels.map((value) => ({
                id: String(value),
                label: value ? `H${value}` : __("TermsQuery.Paragraph"),
                checked: node.attrs.level === value,
                onSelect: () => change(value),
              })),
        },
      ]}
    />
  );
}
