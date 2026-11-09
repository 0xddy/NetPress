/** 特色图片尺寸沿用动态区块属性与编辑权限。 */
import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { canRemoveBlock } from "../canvas/locks";
import { IMAGE_ASPECT_RATIOS, imageAspectRatio, imageDimension } from "../schema/dimensions";
import type { EditorStore } from "../ui/store";
import { SelectControl } from "./controls";
import { ImageDimensionField } from "./ImageDimensionsControls";

interface FeaturedImageProps {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
}

export const FEATURED_IMAGE_DIMENSION_DEFAULTS = {
  aspectRatio: "auto",
  width: null,
  height: null,
  scale: null,
};

export function featuredImageDimensionLabels() {
  return {
    aspectRatio: __("GallerySettings.AspectRatio"),
    width: __("Common.Width"),
    height: __("Spacer.Height"),
    scale: __("ImageDimensions.Scale"),
  };
}

export function featuredImageEdits(store: EditorStore, node: Node) {
  const view = store.canvas.view;
  const can = (patch: Readonly<Record<string, unknown>>) => {
    if (view.isDestroyed || !view.editable) return false;
    const live = blockTarget(view.state);
    if (!live || live.node.attrs.id !== node.attrs.id || live.node.type !== node.type ||
        !canRemoveBlock(view.state, live.pos)) return false;
    const bindings = bindingsOf(live.node);
    return Object.keys(patch).every(key => key in live.node.attrs && !bindings[key]) &&
      (Object.keys(patch).length === 0 || setBlockAttrs(patch)(view.state, undefined, view));
  };
  const change = (patch: Readonly<Record<string, unknown>>, separate = true) => {
    if (!can(patch)) return;
    const live = blockTarget(view.state)!;
    if (!Object.entries(patch).some(([name, value]) => live.node.attrs[name] !== value)) return;
    setBlockAttrs(patch)(view.state, tr => {
      view.dispatch(separate ? closeHistory(tr) : tr);
      if (separate) view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
    }, view);
  };
  return { can, change };
}

export function PostFeaturedImageDimensions({ store, node, prefix }: FeaturedImageProps) {
  const { can, change } = featuredImageEdits(store, node);
  const labels = featuredImageDimensionLabels();
  const ratio = imageAspectRatio(node.attrs.aspectRatio);
  const dimensions = { width: imageDimension(node.attrs.width), height: imageDimension(node.attrs.height) };
  const hasSize = (value: string | null) => !!value && value !== "auto";
  const showScale = !!ratio || (hasSize(dimensions.width) && hasSize(dimensions.height));
  const scale = node.attrs.scale === "contain" || node.attrs.scale === "fill" ? node.attrs.scale : "cover";
  const changeDimension = (axis: "width" | "height", value: string, unit: string) => {
    const normalized = value.trim() ? imageDimension(`${value}${unit}`) : null;
    if (value.trim() && !normalized) return;
    change({ [axis]: normalized });
  };
  return <>
    <SelectControl
      id={`${prefix}-aspectRatio`}
      label={labels.aspectRatio}
      value={ratio ?? "auto"}
      disabled={!can({ aspectRatio: "auto" })}
      options={[
        { value: "auto", label: __("GallerySettings.Original") },
        ...IMAGE_ASPECT_RATIOS.map((value, index) => ({
          value,
          label: [
            __("ImageDialog.AspectSquare"), __("ImageDialog.AspectStandard"), __("ImageDialog.AspectPortrait"),
            __("ImageDialog.AspectClassic"), __("ImageDialog.AspectClassicPortrait"),
            __("ImageDialog.AspectWide"), __("ImageDialog.AspectTall"),
          ][index]!,
        })),
        ...(ratio && !IMAGE_ASPECT_RATIOS.includes(ratio) ? [{ value: ratio, label: __("ImageDimensions.Custom") }] : []),
      ]}
      onChange={value => change({ aspectRatio: value })}
    />
    <div class="npe-image-dimensions npe-image-dimensions__pair npe-image-dimensions__pair--selectable">
      {(["width", "height"] as const).map(axis => (
        <ImageDimensionField
          key={axis}
          id={`${prefix}-${axis}`}
          label={labels[axis]}
          value={dimensions[axis]}
          disabled={!can({ [axis]: null })}
          selectableUnits
          onChange={(value, unit) => changeDimension(axis, value, unit)}
        />
      ))}
    </div>
    {showScale && <SelectControl
      id={`${prefix}-scale`}
      label={labels.scale}
      value={scale}
      disabled={!can({ scale: "cover" })}
      options={[
        { value: "cover", label: __("BackgroundImage.Cover") },
        { value: "contain", label: __("BackgroundImage.Contain") },
        { value: "fill", label: __("Button.Fill") },
      ]}
      onChange={value => change({ scale: value })}
    />}
  </>;
}
