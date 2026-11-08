/** 特色图片设置只写真实动态属性，预览不进入正文。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { canRemoveBlock } from "../canvas/locks";
import { IMAGE_ASPECT_RATIOS, imageAspectRatio, imageDimension } from "../schema/dimensions";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { ImageDuotoneControl } from "../toolbar/ImageDuotoneControl";
import type { EditorStore } from "../ui/store";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";

export function PostFeaturedImagePanel({ store, node, definition, prefix, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly announce: (text: string) => void;
}) {
  const view = store.canvas.view;
  const target = blockTarget(view.state);
  const can = (patch: Record<string, unknown>) => {
    if (view.isDestroyed || !view.editable || blockTarget(view.state)?.node !== node) return false;
    const live = findById(view.state.doc, String(node.attrs.id));
    return live?.node === node && canRemoveBlock(view.state, live.pos) && Object.keys(patch).every(key => !!definition.attributes[key] && !bindingsOf(node)[key]);
  };
  const change = (patch: Record<string, unknown>) => {
    if (!can(patch)) return;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const dimension = (key: "width" | "height", value: string) => {
    const normalized = value.trim() ? imageDimension(value) : null;
    if (value.trim() && !normalized) return;
    const other = imageDimension(node.attrs[key === "width" ? "height" : "width"]);
    change({ [key]: normalized, ...((normalized && other && normalized !== "auto" && other !== "auto") ? { scale: node.attrs.scale || "cover" } : {}) });
  };
  const scale = !!imageAspectRatio(node.attrs.aspectRatio) || ["width", "height"].every(key => { const value = imageDimension(node.attrs[key]); return !!value && value !== "auto"; });
  return <QuerySection title={__("Cover.Settings")} menu={[]}>
    <SelectControl id={`${prefix}-size`} label={__("GallerySettings.Resolution")} value={node.attrs.size || "large"} disabled={!can({ size: "large" })}
      options={["thumbnail", "medium", "large", "full"].map(value => ({ value, label: __(value === "thumbnail" ? "GallerySettings.Thumbnail" : value === "medium" ? "GallerySettings.Medium" : value === "large" ? "GallerySettings.Large" : "GallerySettings.Full") }))} onChange={value => change({ size: value })} />
    <ToggleControl id={`${prefix}-isLink`} label={__("CoreBlocks.LinkToPost")} value={node.attrs.isLink === true} disabled={!can({ isLink: true })} onChange={value => change({ isLink: value })} />
    {node.attrs.isLink && <>
      <ToggleControl id={`${prefix}-linkTarget`} label={__("ImageLink.OpenInNewWindow")} value={node.attrs.linkTarget === "_blank"} disabled={!can({ linkTarget: "_blank" })} onChange={value => change({ linkTarget: value ? "_blank" : "_self" })} />
      <TextControl id={`${prefix}-rel`} label={__("PostLeafSettings.Rel")} value={node.attrs.rel || ""} disabled={!can({ rel: "" })} onChange={value => change({ rel: value })} />
    </>}
    <SelectControl id={`${prefix}-aspectRatio`} label={__("GallerySettings.AspectRatio")} value={node.attrs.aspectRatio || "auto"} disabled={!can({ aspectRatio: "auto", scale: null })}
      options={[{ value: "auto", label: __("GallerySettings.Original") }, ...IMAGE_ASPECT_RATIOS.map(value => ({ value, label: value.replace("/", ":") }))]}
      onChange={value => change({ aspectRatio: value, scale: value === "auto" ? null : "cover" })} />
    {(["width", "height"] as const).map(key => <TextControl id={`${prefix}-${key}`} label={__(key === "width" ? "Common.Width" : "Spacer.Height")} value={node.attrs[key] || ""} disabled={!can({ [key]: null })} onChange={value => dimension(key, value)} />)}
    {scale && <SelectControl id={`${prefix}-scale`} label={__("ImageDimensions.Scale")} value={node.attrs.scale || "cover"} disabled={!can({ scale: "cover" })} options={[{ value: "cover", label: __("BackgroundImage.Cover") }, { value: "contain", label: __("BackgroundImage.Contain") }]} onChange={value => change({ scale: value })} />}
    <NumberControl id={`${prefix}-dimRatio`} label={__("Cover.Opacity")} value={node.attrs.dimRatio || 0} min={0} max={100} step={1} disabled={!can({ dimRatio: 0 })} onChange={value => change({ dimRatio: Math.max(0, Math.min(100, Math.round(Number(value) || 0))) })} />
    {target?.node === node && <ImageDuotoneControl props={{ store, target, definition, announce,
      openLink: () => {}, can: command => can({ duotone: null, duotonePreset: null }) && command(view.state),
      run: command => { if (can({ duotone: null, duotonePreset: null })) command(view.state, view.dispatch); } }} />}
  </QuerySection>;
}
