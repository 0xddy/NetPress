/** 特色图片设置只写真实动态属性，预览不进入正文。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { blockTarget } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { ImageDuotoneControl } from "../toolbar/ImageDuotoneControl";
import type { EditorStore } from "../ui/store";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { featuredImageEdits } from "./PostFeaturedImageDimensions";
import { QuerySection } from "./query/QueryPanel";

export function PostFeaturedImagePanel({ store, node, definition, prefix, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly announce: (text: string) => void;
}) {
  const view = store.canvas.view;
  const target = blockTarget(view.state);
  const { can, change } = featuredImageEdits(store, node, definition);
  return <QuerySection title={__("Cover.Settings")} menu={[]}>
    <SelectControl id={`${prefix}-size`} label={__("GallerySettings.Resolution")} value={node.attrs.size || "large"} disabled={!can({ size: "large" })}
      options={["thumbnail", "medium", "large", "full"].map(value => ({ value, label: __(value === "thumbnail" ? "GallerySettings.Thumbnail" : value === "medium" ? "GallerySettings.Medium" : value === "large" ? "GallerySettings.Large" : "GallerySettings.Full") }))} onChange={value => change({ size: value })} />
    <ToggleControl id={`${prefix}-isLink`} label={__("CoreBlocks.LinkToPost")} value={node.attrs.isLink === true} disabled={!can({ isLink: true })} onChange={value => change({ isLink: value })} />
    {node.attrs.isLink && <>
      <ToggleControl id={`${prefix}-linkTarget`} label={__("ImageLink.OpenInNewWindow")} value={node.attrs.linkTarget === "_blank"} disabled={!can({ linkTarget: "_blank" })} onChange={value => change({ linkTarget: value ? "_blank" : "_self" })} />
      <TextControl id={`${prefix}-rel`} label={__("PostLeafSettings.Rel")} value={node.attrs.rel || ""} disabled={!can({ rel: "" })} onChange={value => change({ rel: value })} />
    </>}
    <NumberControl id={`${prefix}-dimRatio`} label={__("Cover.Opacity")} value={node.attrs.dimRatio || 0} min={0} max={100} step={1} disabled={!can({ dimRatio: 0 })} onChange={value => change({ dimRatio: Math.max(0, Math.min(100, Math.round(Number(value) || 0))) })} />
    {target?.node === node && <ImageDuotoneControl props={{ store, target, definition, announce,
      openLink: () => {}, can: command => can({ duotone: null, duotonePreset: null }) && command(view.state),
      run: command => { if (can({ duotone: null, duotonePreset: null })) command(view.state, view.dispatch); } }} />}
  </QuerySection>;
}
