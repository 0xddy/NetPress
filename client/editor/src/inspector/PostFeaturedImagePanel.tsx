/** 特色图片检查器只写真实动态属性，预览不进入正文。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { blockTarget } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { ImageDuotoneControl } from "../toolbar/ImageDuotoneControl";
import type { EditorStore } from "../ui/store";
import { SelectControl, TextControl, ToggleControl } from "./controls";
import { OverlayColorPanel } from "./OverlayColorPanel";
import { featuredImageEdits } from "./PostFeaturedImageDimensions";
import { QuerySection } from "./query/QueryPanel";

export function PostFeaturedImagePanel({ store, node, definition, prefix, announce, section }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly announce: (text: string) => void;
  readonly section?: "settings" | "styles" | undefined;
}) {
  const view = store.canvas.view;
  const target = blockTarget(view.state);
  const { can, change } = featuredImageEdits(store, node);
  const attrs = node.attrs;
  const linkReset = { isLink: false, linkTarget: "_self", rel: "" };
  const settingsReset = Object.fromEntries(Object.entries({ size: "large", ...linkReset })
    .filter(([name, value]) => attrs[name] !== value && can({ [name]: value })));
  const duotoneReset = { duotone: null, duotonePreset: null };
  const resetDuotone = can(duotoneReset) && (attrs.duotone != null || attrs.duotonePreset != null);
  const duotoneTitle = __("ImageDuotone.Title");
  return <>
    {section !== "styles" && (
      <QuerySection title={__("Cover.Settings")} menu={[
        { label: __("Cover.Settings"), items: [{
          id: "link", label: __("CoreBlocks.LinkToPost"), checked: true,
          disabled: true, accessibleWhenDisabled: true,
        }] },
        { items: [{
          id: "reset-all", label: __("BindingsPanel.ResetAll"), disabled: !Object.keys(settingsReset).length,
          onSelect: () => change(settingsReset),
        }] },
      ]}>
        <ToggleControl id={`${prefix}-isLink`} label={__("PostFeaturedImage.MakeImageALink")} value={attrs.isLink === true}
          disabled={!can({ isLink: true })} onChange={value => change({ isLink: value })} />
        {attrs.isLink && <>
          <ToggleControl id={`${prefix}-linkTarget`} label={__("ImageLink.OpenInNewWindow")} value={attrs.linkTarget === "_blank"}
            disabled={!can({ linkTarget: "_blank" })} onChange={value => change({ linkTarget: value ? "_blank" : "_self" })} />
          <TextControl id={`${prefix}-rel`} label={__("PostLeafSettings.Rel")} value={attrs.rel || ""}
            disabled={!can({ rel: "" })} onChange={value => change({ rel: value }, false)} />
        </>}
        <SelectControl id={`${prefix}-size`} label={__("GallerySettings.Resolution")} value={attrs.size || "large"}
          disabled={!can({ size: "large" })}
          options={[
            { value: "thumbnail", label: __("GallerySettings.Thumbnail") },
            { value: "medium", label: __("GallerySettings.Medium") },
            { value: "large", label: __("GallerySettings.Large") },
            { value: "full", label: __("GallerySettings.Full") },
          ]}
          onChange={value => change({ size: value })} />
      </QuerySection>
    )}
    {section !== "settings" && <>
      <OverlayColorPanel
        featuredImage
        attrs={attrs}
        palette={store.palette}
        prefix={prefix}
        defaultOpacity={0}
        disabled={(...names) => !can(Object.fromEntries(names.map(name => [name, null])))}
        change={change}
      />
      {target?.node === node && (
        <QuerySection title={__("ThemeDesign.BlockFilters")} menu={[
          { items: [{
            id: "duotone", label: sprintf(__("DimensionsPanel.Reset"), duotoneTitle),
            disabled: !resetDuotone, accessibleWhenDisabled: true, onSelect: () => change(duotoneReset),
          }] },
          { items: [{
            id: "reset-all", label: __("BindingsPanel.ResetAll"), disabled: !resetDuotone,
            onSelect: () => change(duotoneReset),
          }] },
        ]}>
          <ImageDuotoneControl sidebar props={{ store, target, definition, announce,
            openLink: () => {}, can: command => can(duotoneReset) && command(view.state),
            run: command => {
              if (can(duotoneReset) && command(view.state, view.dispatch))
                view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
            } }} />
        </QuerySection>
      )}
    </>}
  </>;
}
