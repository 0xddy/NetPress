/** 特色图片尺寸沿用动态区块属性与编辑权限。 */
import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { canRemoveBlock } from "../canvas/locks";
import type { BlockDefinition } from "../schema/definitions";
import { IMAGE_ASPECT_RATIOS, imageAspectRatio, imageDimension } from "../schema/dimensions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { SelectControl } from "./controls";
import { ImageDimensionField } from "./ImageDimensionsControls";

interface FeaturedImageProps {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
}

export function featuredImageEdits(store: EditorStore, node: Node, definition: BlockDefinition) {
  const view = store.canvas.view;
  const can = (patch: Record<string, unknown>) => {
    if (view.isDestroyed || !view.editable || blockTarget(view.state)?.node !== node) return false;
    const live = findById(view.state.doc, String(node.attrs.id));
    return live?.node === node && canRemoveBlock(view.state, live.pos) &&
      Object.keys(patch).every(key => !!definition.attributes[key] && !bindingsOf(node)[key]);
  };
  const change = (patch: Record<string, unknown>) => {
    if (!can(patch)) return;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  return { can, change };
}

export function PostFeaturedImageDimensions({ store, node, definition, prefix }: FeaturedImageProps) {
  const { can, change } = featuredImageEdits(store, node, definition);
  const dimensions = { width: imageDimension(node.attrs.width), height: imageDimension(node.attrs.height) };
  const hasSize = (value: string | null) => !!value && value !== "auto";
  const showScale = !!imageAspectRatio(node.attrs.aspectRatio) ||
    (hasSize(dimensions.width) && hasSize(dimensions.height));
  const changeDimension = (axis: "width" | "height", value: string, unit: string) => {
    const normalized = value.trim() ? imageDimension(`${value}${unit}`) : null;
    if (value.trim() && !normalized) return;
    const other = dimensions[axis === "width" ? "height" : "width"];
    const defaultScale = hasSize(normalized) && hasSize(other) && !node.attrs.scale && !bindingsOf(node).scale;
    change({ [axis]: normalized, ...(defaultScale ? { scale: "cover" } : {}) });
  };
  return <>
    <SelectControl
      id={`${prefix}-aspectRatio`}
      label={__("GallerySettings.AspectRatio")}
      value={node.attrs.aspectRatio || "auto"}
      disabled={!can({ aspectRatio: "auto", scale: null })}
      options={[
        { value: "auto", label: __("GallerySettings.Original") },
        ...IMAGE_ASPECT_RATIOS.map(value => ({ value, label: value.replace("/", ":") })),
      ]}
      onChange={value => change({ aspectRatio: value, scale: value === "auto" ? null : "cover" })}
    />
    <div class="npe-image-dimensions npe-image-dimensions__pair npe-image-dimensions__pair--selectable">
      {(["width", "height"] as const).map(axis => (
        <ImageDimensionField
          key={axis}
          id={`${prefix}-${axis}`}
          label={__(axis === "width" ? "Common.Width" : "Spacer.Height")}
          value={dimensions[axis]}
          disabled={!can({ [axis]: null })}
          selectableUnits
          onChange={(value, unit) => changeDimension(axis, value, unit)}
        />
      ))}
    </div>
    {showScale && <SelectControl
      id={`${prefix}-scale`}
      label={__("ImageDimensions.Scale")}
      value={node.attrs.scale || "cover"}
      disabled={!can({ scale: "cover" })}
      options={[
        { value: "cover", label: __("BackgroundImage.Cover") },
        { value: "contain", label: __("BackgroundImage.Contain") },
      ]}
      onChange={value => change({ scale: value })}
    />}
  </>;
}
