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

/** 更多与阅读更多共用原生单开关设置和重置菜单。 */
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
  const readMore = node.type.name === nodeName("core/read-more");
  if (!readMore && node.type.name !== nodeName("core/more")) return null;
  const attribute = readMore ? "linkTarget" : "noTeaser";
  const defaultValue = readMore ? "_self" : false;
  const label = readMore ? __("ReadMore.OpenInNewTab") : __("ContentBoundary.HideExcerpt");
  const id = String(node.attrs.id);
  const current = () => {
    const view = store.canvas.view;
    const found = findById(view.state.doc, id);
    return view.editable &&
      found?.node.type === node.type &&
      blockTarget(view.state)?.node.attrs.id === id &&
      !bindingsOf(found.node)[attribute] &&
      JSON.stringify(bindingsOf(found.node)) === JSON.stringify(bindingsOf(node))
      ? found
      : null;
  };
  const write = (value: boolean | string) => {
    const found = current();
    if (!found || found.node.attrs[attribute] === value) return;
    const view = store.canvas.view;
    view.dispatch(
      setBlockMarkup(closeHistory(view.state.tr), found.pos, { ...found.node.attrs, [attribute]: value }),
    );
    view.dispatch(closeHistory(view.state.tr));
  };
  const reset = () => {
    write(defaultValue);
    heading.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  const modified = readMore ? node.attrs.linkTarget !== "_self" : node.attrs.noTeaser === true;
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
                  id: readMore ? "open-in-new-tab" : "hide-excerpt",
                  label,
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
        id={`${prefix}-${readMore ? "link-target" : "no-teaser"}`}
        label={readMore ? label : __("ContentBoundary.HideExcerptFull")}
        help={readMore ? undefined : (modified ? __("ContentBoundary.ExcerptHidden") : __("ContentBoundary.ExcerptVisible"))}
        value={readMore ? node.attrs.linkTarget === "_blank" : modified}
        disabled={!current()}
        onChange={(value) => write(readMore ? (value ? "_blank" : "_self") : value)}
      />
    </section>
  );
}
