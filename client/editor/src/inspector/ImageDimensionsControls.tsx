/** 图片尺寸工具与现有间距工具共享同一个菜单及重置入口。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { IMAGE_DIMENSION_NAMES, setImageDimensions } from "../canvas/image-dimensions";
import { blockTarget } from "../canvas/blocks";
import { bindingControl } from "../bindings/control";
import { bindingsOf } from "../bindings/service";
import { findById } from "../serialize/ids";
import { imageSource } from "../schema/schema";
import { cssLengthInput } from "../schema/css-length";
import {
  imageAspectRatio,
  imageDimension,
  imageFocalPoint,
  IMAGE_ASPECT_RATIOS,
} from "../schema/dimensions";
import type { EditorStore } from "../ui/store";
import type { MenuEntry } from "../app/components/DropdownMenu";
import "./ImageDimensionsControls.css";

const dimension = (raw: unknown) => {
  const value = imageDimension(raw);
  return value && value !== "auto" ? value : null;
};
// WordPress UnitControl 的数字步长；没有内置单位元数据时沿用整数步长。
const unitStep = (unit: string) => {
  const normalized = unit.toLowerCase();
  if (["em", "rem", "ch", "ex"].includes(normalized)) return 0.01;
  if (["cm", "in"].includes(normalized)) return 0.001;
  if (
    normalized === "%" ||
    normalized === "mm" ||
    /^(?:s|l|d)?v(?:w|h|i|b|min|max)$/.test(normalized)
  )
    return 0.1;
  return 1;
};

const SELECTABLE_IMAGE_UNITS = ["px", "%", "em", "rem", "vw", "vh"];

export function ImageDimensionField({
  id, label, value, disabled, unitDisabled = disabled, selectableUnits = false, onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly value: string | null;
  readonly disabled: boolean;
  readonly unitDisabled?: boolean;
  readonly selectableUnits?: boolean;
  readonly onChange: (value: string, unit: string) => void;
}) {
  const [emptyUnit, setEmptyUnit] = useState("px");
  const input = cssLengthInput(value);
  const expression = selectableUnits && value !== null && value !== "auto" && input.value === "";
  const unit = selectableUnits && input.value === "" ? emptyUnit : input.unit;
  const units = selectableUnits
    ? [...new Set([...SELECTABLE_IMAGE_UNITS, unit])]
    : unit === "px" ? [] : [unit, "px"];
  return (
    <div class="npe-image-dimensions__field">
      <label for={id}>{label}</label>
      <span class="npe-image-dimensions__pixels">
        {expression ? <input
          id={id}
          type="text"
          value={value}
          disabled={disabled}
          onInput={(event) => onChange(event.currentTarget.value, "")}
        /> : <input
          id={id}
          type="number"
          min="0"
          step={unitStep(unit)}
          placeholder={__("ImageDimensions.Auto")}
          value={input.value}
          disabled={disabled}
          onInput={(event) => {
            const field = event.currentTarget;
            if (selectableUnits && field.validity.badInput) return;
            if (selectableUnits && field.value === "") setEmptyUnit(unit);
            onChange(field.value, unit);
          }}
          onBlur={(event) => {
            // 输入时保留负数，离开数字输入框时按最小值归零。
            if (Number(event.currentTarget.value) < 0) onChange("0", unit);
          }}
        />}
        {!expression && (units.length === 0 ? (
          <span aria-hidden="true">px</span>
        ) : (
          <select
            aria-label={selectableUnits ? `${label} · ${__("UnitInput.SelectUnit")}` : __("UnitInput.SelectUnit")}
            value={unit}
            disabled={unitDisabled}
            onChange={(event) => {
              const next = event.currentTarget.value;
              if (selectableUnits) setEmptyUnit(next);
              if (!selectableUnits || input.value !== "") onChange(input.value, next);
            }}
          >
            {units.map((item) => <option key={item} value={item}>{item}</option>)}
          </select>
        ))}
      </span>
    </div>
  );
}

export function useImageDimensions(store: EditorStore | undefined, node: Node, prefix: string) {
  const enabled = node.type.name === "core_image" && !!store;
  const located = enabled ? findById(store.canvas.view.state.doc, String(node.attrs.id)) : null;
  const parent = located ? store!.canvas.view.state.doc.resolve(located.pos).parent : null;
  const showRatio = parent?.type.name !== "core_gallery";
  const sizedLayout = ["flex", "grid"].includes(parent?.attrs.layout?.type);
  const width = dimension(node.attrs.width);
  const height = dimension(node.attrs.height);
  const widthInput = cssLengthInput(width);
  const heightInput = cssLengthInput(height);
  const customSize = !sizedLayout && !!width && !!height;
  const ratio = imageAspectRatio(node.attrs.aspectRatio);
  const scale =
    node.attrs.scale === "cover" || node.attrs.scale === "contain" ? node.attrs.scale : null;
  const [lastScale, setLastScale] = useState<string | null>(scale);
  const [lastRatio, setLastRatio] = useState<string | null>(ratio);
  const drag = useRef<number | null>(null);
  const identity = JSON.stringify([
    node.attrs.id,
    bindingsOf(node),
    parent?.type.name,
    parent?.attrs.layout?.type,
  ]);
  const latest = useRef(identity);
  latest.current = identity;
  const alive = useRef(true);
  useLayoutEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);
  const current = () => {
    if (!alive.current || !store || store.canvas.view.isDestroyed || latest.current !== identity)
      return false;
    const { state } = store.canvas.view;
    const selected = blockTarget(state)?.node;
    const target = findById(state.doc, String(node.attrs.id));
    const liveParent = target ? state.doc.resolve(target.pos).parent : null;
    return (
      JSON.stringify([
        selected?.attrs.id,
        bindingsOf(selected ?? node),
        liveParent?.type.name,
        liveParent?.attrs.layout?.type,
      ]) === identity
    );
  };
  const can = (patch: Readonly<Record<string, unknown>>) =>
    enabled &&
    current() &&
    setImageDimensions(node, patch)(store!.canvas.view.state, undefined, store!.canvas.view);
  const apply = (patch: Readonly<Record<string, unknown>>, reset = false) => {
    if (!can(patch)) return;
    const { view } = store!.canvas;
    setImageDimensions(node, patch, reset)(view.state, view.dispatch, view);
    if (reset) view.dispatch(closeHistory(view.state.tr));
  };
  const changeRatio = (value: string, reset = false) => {
    const next = value === "auto" ? null : value;
    // 父布局控制尺寸时，原生只写比例与 cover，保留隐藏的作者宽高。
    const nextScale = sizedLayout ? "cover" : next ? lastScale || "cover" : null;
    const patch = {
      aspectRatio: next,
      scale: nextScale,
      ...(!sizedLayout ? { height: null } : {}),
    };
    if (!can(patch)) return;
    setLastRatio(next);
    if (nextScale) setLastScale(nextScale);
    apply(patch, reset);
  };
  const dimensionPatch = (
    axis: "width" | "height",
    value: string,
    unit = (axis === "width" ? widthInput : heightInput).unit,
  ) => {
    const next = value === "" ? null : `${Number(value)}${unit}`;
    const w = axis === "width" ? next : width;
    const h = axis === "height" ? next : height;
    return {
      width: w || (h ? "auto" : null),
      height: h,
      aspectRatio: w && h ? null : lastRatio,
      scale: !lastRatio && !!w !== !!h ? null : lastScale || "cover",
    };
  };
  const changeDimension = (
    axis: "width" | "height",
    value: string,
    unit?: string,
  ) => {
    const patch = dimensionPatch(axis, value, unit);
    if (!can(patch)) return;
    if (patch.scale) setLastScale(patch.scale);
    apply(patch);
  };
  const binding = enabled
    ? bindingControl(
        store!.canvas,
        node,
        () => findById(store!.canvas.view.state.doc, String(node.attrs.id))?.pos,
        "src",
      )
    : undefined;
  const source = bindingsOf(node).src ? (binding?.read() ?? "") : imageSource(node.attrs);
  const showWidthHeight =
    showRatio && !sizedLayout && node.attrs.align !== "wide" && node.attrs.align !== "full";
  const showScale = showRatio && !sizedLayout && (!!ratio || !!(width && height));
  const showFocal = !!source && !!scale;
  const point = imageFocalPoint(node.attrs.focalPoint) ?? { x: 0.5, y: 0.5 };
  const setPoint = (x: number, y: number) =>
    apply({ focalPoint: { x: Math.max(0, Math.min(1, x)), y: Math.max(0, Math.min(1, y)) } });
  const labels = {
    aspectRatio: __("GallerySettings.AspectRatio"),
    width: __("Common.Width"),
    height: __("Spacer.Height"),
    scale: __("ImageDimensions.Scale"),
    focalPoint: __("Cover.FocalPoint"),
  };
  const resets = {
    aspectRatio: () => changeRatio("auto", true),
    width: () => changeDimension("width", ""),
    height: () => changeDimension("height", ""),
    scale: () => {
      setLastScale("cover");
      apply({ scale: "cover" }, true);
    },
    focalPoint: () => apply({ focalPoint: null }, true),
  };
  const resetPatch = {
    aspectRatio: sizedLayout
      ? { aspectRatio: null, scale: "cover" }
      : { aspectRatio: null, height: null, scale: null },
    width: dimensionPatch("width", ""),
    height: dimensionPatch("height", ""),
    scale: { scale: "cover" },
    focalPoint: { focalPoint: null },
  };
  const modified = {
    aspectRatio: !!ratio || customSize,
    width: !!width,
    height: !!height,
    scale: scale === "contain",
    focalPoint: !!imageFocalPoint(node.attrs.focalPoint),
  };
  const items: MenuEntry[] = enabled
    ? (["aspectRatio", "width", "height", "scale", "focalPoint"] as const)
        .filter(
          (name) =>
            (name !== "aspectRatio" || showRatio) &&
            ((name !== "width" && name !== "height") || showWidthHeight) &&
            ((name !== "scale" && name !== "focalPoint") ||
              (name === "scale" && showScale) ||
              (name === "focalPoint" && showFocal)),
        )
        .map((name) => ({
          id: `image-${name}`,
          label: labels[name],
          checked: modified[name] ? undefined : true,
          ariaLabel: modified[name] ? `${__("Common.Reset")} ${labels[name]}` : labels[name],
          shortcut: modified[name] ? __("Common.Reset") : undefined,
          accessibleWhenDisabled: true,
          disabled: !modified[name] || !can(resetPatch[name]),
          closeOnSelect: false,
          onSelect: resets[name],
        }))
    : [];
  return {
    names: enabled ? IMAGE_DIMENSION_NAMES : [],
    items,
    controls:
      enabled && (showRatio || showFocal) ? (
        <div class="npe-image-dimensions">
          {showRatio && (
            <label class="npe-image-dimensions__field" for={`${prefix}-image-ratio`}>
              <span>{labels.aspectRatio}</span>
              <select
                id={`${prefix}-image-ratio`}
                value={customSize ? "custom" : ratio || "auto"}
                disabled={!can(resetPatch.aspectRatio)}
                onChange={(event) => changeRatio(event.currentTarget.value)}
              >
                <option value="auto">{__("GallerySettings.Original")}</option>
                {IMAGE_ASPECT_RATIOS.map((value) => (
                  <option key={value} value={value}>
                    {
                      (
                        {
                          "1": __("ImageDialog.AspectSquare"),
                          "4/3": __("ImageDialog.AspectStandard"),
                          "3/4": __("ImageDialog.AspectPortrait"),
                          "3/2": __("ImageDialog.AspectClassic"),
                          "2/3": __("ImageDialog.AspectClassicPortrait"),
                          "16/9": __("ImageDialog.AspectWide"),
                          "9/16": __("ImageDialog.AspectTall"),
                        } as Record<string, string>
                      )[value]
                    }
                  </option>
                ))}
                {(customSize || (ratio && !IMAGE_ASPECT_RATIOS.includes(ratio))) && (
                  <option value={customSize ? "custom" : ratio!}>
                    {__("ImageDimensions.Custom")}
                  </option>
                )}
              </select>
            </label>
          )}
          {showWidthHeight && (
            <div class="npe-image-dimensions__pair">
              {(["width", "height"] as const).map((axis) => (
                <ImageDimensionField
                  key={axis}
                  id={`${prefix}-image-${axis}`}
                  label={labels[axis]}
                  value={axis === "width" ? width : height}
                  disabled={!can(dimensionPatch(axis, ""))}
                  unitDisabled={!can(dimensionPatch(axis, (axis === "width" ? widthInput : heightInput).value, "px"))}
                  onChange={(value, unit) => changeDimension(axis, value, unit)}
                />
              ))}
            </div>
          )}
          {showScale && (
            <fieldset class="npe-image-dimensions__scale" disabled={!can({ scale: "cover" })}>
              <legend>{labels.scale}</legend>
              <div>
                {(["cover", "contain"] as const).map((value) => (
                  <button
                    type="button"
                    key={value}
                    aria-pressed={(scale || "cover") === value}
                    onClick={() => {
                      setLastScale(value);
                      apply({ scale: value });
                    }}
                  >
                    {value === "cover"
                      ? __("ImageDimensions.Cover")
                      : __("BackgroundImage.Contain")}
                  </button>
                ))}
              </div>
              <p class="npe-sb-help">
                {scale === "contain"
                  ? __("BackgroundImage.ContainHelp")
                  : __("BackgroundImage.CoverHelp")}
              </p>
            </fieldset>
          )}
          {showFocal && (
            <div class="npe-image-dimensions__field">
              <span>{labels.focalPoint}</span>
              <button
                class="npe-image-dimensions__focal"
                type="button"
                aria-label={labels.focalPoint}
                disabled={!can({ focalPoint: point })}
                onPointerDown={(event) => {
                  if (event.button !== 0) return;
                  drag.current = event.pointerId;
                  event.currentTarget.setPointerCapture(event.pointerId);
                  const rect = event.currentTarget.getBoundingClientRect();
                  if (rect.width && rect.height)
                    setPoint(
                      (event.clientX - rect.left) / rect.width,
                      (event.clientY - rect.top) / rect.height,
                    );
                }}
                onPointerMove={(event) => {
                  if (drag.current !== event.pointerId) return;
                  const rect = event.currentTarget.getBoundingClientRect();
                  if (rect.width && rect.height)
                    setPoint(
                      (event.clientX - rect.left) / rect.width,
                      (event.clientY - rect.top) / rect.height,
                    );
                }}
                onPointerUp={(event) => {
                  drag.current = null;
                  if (event.currentTarget.hasPointerCapture(event.pointerId))
                    event.currentTarget.releasePointerCapture(event.pointerId);
                }}
                onPointerCancel={() => {
                  drag.current = null;
                }}
                onLostPointerCapture={() => {
                  drag.current = null;
                }}
                onKeyDown={(event) => {
                  if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key))
                    return;
                  event.preventDefault();
                  const step = event.shiftKey ? 0.1 : 0.01;
                  setPoint(
                    point.x +
                      (event.key === "ArrowLeft" ? -step : event.key === "ArrowRight" ? step : 0),
                    point.y +
                      (event.key === "ArrowUp" ? -step : event.key === "ArrowDown" ? step : 0),
                  );
                }}
              >
                <img src={source} alt="" draggable={false} />
                <span style={{ left: `${point.x * 100}%`, top: `${point.y * 100}%` }} />
              </button>
              <div class="npe-image-dimensions__pair">
                {(["x", "y"] as const).map((axis) => (
                  <label key={axis} class="npe-image-dimensions__field">
                    <span>{axis === "x" ? __("Cover.FocalLeft") : __("Cover.FocalTop")}</span>
                    <input
                      type="number"
                      min="0"
                      max="100"
                      step="1"
                      value={Math.round(point[axis] * 100)}
                      disabled={!can({ focalPoint: point })}
                      onInput={(event) => {
                        if (
                          event.currentTarget.value !== "" &&
                          !event.currentTarget.validity.badInput
                        )
                          setPoint(
                            axis === "x" ? Number(event.currentTarget.value) / 100 : point.x,
                            axis === "y" ? Number(event.currentTarget.value) / 100 : point.y,
                          );
                      }}
                    />
                  </label>
                ))}
              </div>
            </div>
          )}
        </div>
      ) : null,
  };
}
