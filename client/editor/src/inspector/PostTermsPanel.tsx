/** 原生图标切换的是分类法变体；分隔符只放在高级设置。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { TextControl } from "./controls";
import { SupportsPanels } from "./supports";

export function PostTermsPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const can = (keys: readonly string[]) => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      findById(view.state.doc, String(node.attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node &&
      keys.every((key) => key in node.attrs && !bindingsOf(node)[key])
    );
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (
      !can(Object.keys(patch)) ||
      Object.entries(patch).every(
        ([key, value]) => JSON.stringify(value) === JSON.stringify(node.attrs[key]),
      )
    )
      return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  return (
    <>
      <div
        class="npe-post-terms-variations"
        role="group"
        aria-label={__("PostTerms.Variations")}
      >
        {(definition.variations ?? []).map((variation) => (
          <button
            key={variation.name}
            type="button"
            class="np-icon-btn"
            title={variation.title}
            aria-label={variation.title}
            aria-pressed={node.attrs.term === variation.attributes.term}
            disabled={!can(["term"])}
            onClick={() => change({ term: variation.attributes.term })}
          >
            <WpIcon name={variation.icon ?? definition.icon} />
          </button>
        ))}
      </div>
      <SupportsPanels
        store={store}
        node={node}
        definition={definition}
        palette={store.palette}
        prefix={prefix}
        sidebar={sidebar}
        announce={announce}
        beforeAdvanced={beforeAdvanced}
        onChange={(name, value) => change({ [name]: value })}
        onChangeMany={change}
        advancedContent={
          <TextControl
            id={`${prefix}-separator`}
            label={__("PostTerms.Separator")}
            value={node.attrs.separator ?? ", "}
            disabled={!can(["separator"])}
            help={__("PostTerms.SeparatorHelp")}
            onChange={(value) => change({ separator: value })}
          />
        }
      />
    </>
  );
}
