import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup } from "../canvas/blocks";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToggleControl } from "./controls";
import "./ContentBoundaryPanel.css";

/** “更多”只有摘要开关；分页符不提供虚构的设置面板。 */
export function ContentBoundaryPanel({
  store,
  node,
  prefix,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
}) {
  const heading = useRef<HTMLDivElement>(null);
  if (node.type.name !== nodeName("core/more")) return null;
  const id = String(node.attrs.id);
  const current = () => {
    const view = store.canvas.view;
    const found = findById(view.state.doc, id);
    return view.editable &&
      found?.node.type === node.type &&
      blockTarget(view.state)?.node.attrs.id === id &&
      !bindingsOf(found.node).noTeaser &&
      JSON.stringify(bindingsOf(found.node)) === JSON.stringify(bindingsOf(node))
      ? found
      : null;
  };
  const change = (noTeaser: boolean) => {
    const found = current();
    if (!found || found.node.attrs.noTeaser === noTeaser) return;
    const view = store.canvas.view;
    view.dispatch(
      setBlockMarkup(closeHistory(view.state.tr), found.pos, { ...found.node.attrs, noTeaser }),
    );
    view.dispatch(closeHistory(view.state.tr));
  };
  const reset = () => {
    change(false);
    heading.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  const modified = node.attrs.noTeaser === true;
  return (
    <section class="npe-content-boundary-settings" aria-label={__("Cover.Settings")}>
      <div class="npe-content-boundary-settings__heading" ref={heading}>
        <h2>{__("Cover.Settings")}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("GallerySettings.Options")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: __("Cover.Settings"),
              items: [
                {
                  id: "hide-excerpt",
                  label: __("ContentBoundary.HideExcerpt"),
                  checked: modified ? undefined : true,
                  shortcut: modified ? __("Common.Reset") : undefined,
                  disabled: !modified || !current(),
                  accessibleWhenDisabled: true,
                  onSelect: reset,
                },
              ],
            },
            {
              items: [
                {
                  id: "reset-all",
                  label: __("GallerySettings.ResetAll"),
                  disabled: !modified || !current(),
                  onSelect: reset,
                },
              ],
            },
          ]}
        />
      </div>
      <ToggleControl
        id={`${prefix}-no-teaser`}
        label={__("ContentBoundary.HideExcerptFull")}
        help={__(modified ? "ContentBoundary.ExcerptHidden" : "ContentBoundary.ExcerptVisible")}
        value={modified}
        disabled={!current()}
        onChange={change}
      />
    </section>
  );
}
