/** 阅读更多保留原生设置与样式页签，动态链接由文章上下文提供。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { ComponentChildren } from "preact";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ContentBoundaryPanel } from "./ContentBoundaryPanel";
import { SupportsPanels } from "./supports";
import "./ReadMorePanel.css";

export function ReadMorePanel({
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
  const [tab, setTab] = useState<"settings" | "styles">("settings");
  const sharedChange = (patch: Readonly<Record<string, unknown>>) => {
    const id = String(node.attrs.id);
    const view = store.canvas.view,
      found = findById(view.state.doc, id);
    if (
      !view.editable ||
      !found ||
      found.node.type !== node.type ||
      blockTarget(view.state)?.node.attrs.id !== id ||
      Object.keys(patch).some((key) => !(key in found.node.attrs) || bindingsOf(found.node)[key])
    )
      return;
    setBlockAttrs(patch)(view.state, (transaction) => view.dispatch(closeHistory(transaction)));
  };
  return (
    <>
      <div class="npe-read-more-tabs" role="tablist" aria-label={definition.title}>
        {(["settings", "styles"] as const).map((value) => (
          <button
            type="button"
            role="tab"
            id={`${prefix}-tab-${value}`}
            aria-selected={tab === value}
            aria-controls={`${prefix}-${value}`}
            onClick={() => setTab(value)}
          >
            <WpIcon name={value === "settings" ? "settings" : "styles"} />
            <span class="np-sr">
              {value === "settings" ? __("Cover.Settings") : __("Cover.Styles")}
            </span>
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
        {tab === "settings" && <ContentBoundaryPanel store={store} node={node} prefix={prefix} />}
        <SupportsPanels
          store={store}
          node={node}
          definition={definition}
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={tab === "settings" ? "advanced" : "styles"}
          announce={announce}
          beforeAdvanced={beforeAdvanced}
          onChange={(name, value) => sharedChange({ [name]: value })}
          onChangeMany={sharedChange}
        />
      </div>
    </>
  );
}
