import { cssLength } from "../../schema/css-length";
/** WordPress 尺寸面板；显隐与关联状态仅保留在当前区块会话中。 */
import { useRef, useState } from "preact/hooks";
import type { TargetedPointerEvent } from "preact";
import { __, sprintf } from "@netpress/editor-sdk";
import { Button } from "../../app/components/Button";
import { DropdownMenu } from "../../app/components/DropdownMenu";
import { useViewportMatch } from "../../app/components/useViewportMatch";
import { bindingsOf } from "../../bindings/service";
import {
  SPACING_SIDES,
  spacingAttributes,
  spacingBindingBlocked,
  spacingNames,
  spacingPatch,
  spacingValues,
  type SpacingKind,
  type SpacingSide,
  type SpacingValue,
} from "../../schema/spacing";
import {
  containerAspectRatio,
  IMAGE_ASPECT_RATIOS,
  dimensionAttributes,
  type MinimumDimension,
} from "../../schema/dimensions";
import {
  blockGapAxisValues,
  buttonGapValue,
  buttonWidthValue,
  DEFAULT_BUTTON_WIDTHS,
  layoutBindingBlocked,
  readGridSpan,
} from "../../schema/layout";
import type { ThemePreset } from "../controls/types";
import type { DimensionsPanelProps } from "./types";
import { useImageDimensions } from "../ImageDimensionsControls";
import {
  FEATURED_IMAGE_DIMENSION_DEFAULTS,
  featuredImageDimensionLabels,
  featuredImageEdits,
  PostFeaturedImageDimensions,
} from "../PostFeaturedImageDimensions";
import { FlexItemControl } from "../FlexItemControl";
import { SpacingIcon } from "./SpacingIcon";
import "../../tokens/wp-spacing.css";
import "./spacing.css";

const UNITS = ["px", "%", "em", "rem", "vw", "vh"];
const LENGTH = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|%|em|rem|vw|vh)?$/;
type RowSide = SpacingSide | "vertical" | "horizontal";
function sideLabel(side: RowSide) {
  return {
    top: __("DimensionsPanel.Top"),
    bottom: __("DimensionsPanel.Bottom"),
    left: __("Labels.Left"),
    right: __("Labels.Right"),
    vertical: __("DimensionsPanel.Vertical"),
    horizontal: __("DimensionsPanel.Horizontal"),
  }[side];
}
type DimensionKind =
  | SpacingKind
  | MinimumDimension
  | "aspectRatio"
  | "blockGap"
  | "buttonGap"
  | "buttonWidth"
  | "width"
  | "gridSpan"
  | "flexItem";
const minimumLabel = (kind: MinimumDimension) =>
  kind === "minHeight" ? __("DimensionsPanel.MinimumHeight") : __("DimensionsPanel.MinimumWidth");
const KINDS = ["padding", "margin"] as const;
const kindLabel = (kind: SpacingKind) =>
  kind === "padding" ? __("Announce.Padding") : __("DimensionsPanel.Margin");

export function SpacingRow({
  side,
  label: labelOverride,
  kind,
  value,
  presets,
  disabled,
  onChange,
  placeholder,
}: {
  readonly placeholder?: string;
  readonly side?: RowSide;
  readonly label?: string;
  readonly kind: Exclude<DimensionKind, "gridSpan" | "flexItem" | "aspectRatio"> | "spacerHeight";
  readonly value: SpacingValue;
  readonly presets: readonly ThemePreset[];
  readonly disabled: boolean;
  readonly onChange: (value: SpacingValue) => void;
}) {
  const minimum = kind === "minHeight" || kind === "minWidth";
  const spacerHeight = kind === "spacerHeight";
  const nonnegative = kind !== "margin";
  const [customMode, setCustomMode] = useState<boolean | null>(null);
  const [emptyUnit, setEmptyUnit] = useState("px");
  const drag = useRef<{ id: number; y: number; value: number; active: boolean } | null>(null);
  const custom = !presets.length || (customMode ?? (value.custom !== null && value.custom !== "0"));
  const presetIndex = presets.findIndex((preset) => preset.slug === value.preset);
  const unresolvedPreset = value.preset !== null && presetIndex < 0;
  const raw =
    value.preset !== null ? (presets[presetIndex]?.value ?? value.preset) : (value.custom ?? "");
  const parsed = unresolvedPreset ? null : LENGTH.exec(raw);
  const quantity = parsed?.[1] ?? raw;
  const unit = parsed?.[2] ?? emptyUnit;
  const iconWidth = kind === "width";
  const step =
    unit === "em" || unit === "rem"
      ? (iconWidth ? 0.1 : 0.01)
      : (spacerHeight || kind === "buttonWidth") && unit !== "px"
        ? 0.1
        : 1;
  // 上限仅用于滑杆，数字框仍可录入并保留更大的高度。
  const maximum =
    unit === "px"
      ? minimum || iconWidth
        ? 1000
        : 300
      : unit === "em" || unit === "rem"
        ? minimum || iconWidth
          ? 50
          : 10
        : 100;
  const label =
    labelOverride ??
    (spacerHeight
      ? __("Spacer.Height")
      : kind === "buttonWidth" || kind === "width"
        ? __("Common.Width")
        : kind === "blockGap" || kind === "buttonGap"
          ? `${side ? `${sideLabel(side)} ` : ""}${__("DimensionsPanel.BlockSpacing")}`
          : minimum
            ? minimumLabel(kind)
            : `${sideLabel(side!)} ${kindLabel(kind)}`);
  const rangeValue = custom
    ? parsed
      ? Math.max(0, Math.min(maximum, Number(quantity)))
      : 0
    : presetIndex + 1;
  const rangeMax = custom ? maximum : presets.length;
  const valueLabel = custom
    ? raw || __("ColorControl.None")
    : value.preset !== null
      ? presets[presetIndex]?.name || value.preset
      : value.custom && value.custom !== "0"
        ? value.custom
        : __("ColorControl.None");
  const commit = (text: string) => {
    if (disabled) return;
    if (text === "") {
      setCustomMode(true);
      onChange({ preset: null, custom: null });
    } else if (
      kind === "width"
        ? cssLength(text) !== null
        : LENGTH.test(text) && (kind === "margin" || Number.parseFloat(text) >= 0)
    ) {
      setCustomMode(true);
      onChange({
        preset: null,
        custom:
          (kind === "blockGap" || kind === "buttonGap") && Number.parseFloat(text) === 0
            ? "0"
            : text,
      });
    }
  };
  const increment = (number: number) => {
    const next = Math.round(number * 100) / 100;
    commit(`${nonnegative ? Math.max(0, next) : next}${unit}`);
  };
  const choosePreset = (next: number) => {
    if (!disabled) {
      setCustomMode(false);
      onChange(
        next === 0
          ? { preset: null, custom: "0" }
          : { preset: presets[next - 1]!.slug, custom: null },
      );
    }
  };
  const finish = (event: TargetedPointerEvent<HTMLInputElement>) => {
    if (drag.current?.id !== event.pointerId) return;
    drag.current = null;
    if (event.currentTarget.hasPointerCapture(event.pointerId))
      event.currentTarget.releasePointerCapture(event.pointerId);
  };
  return (
    <div class="npe-spacing-row">
      {!minimum && side && (
        <span class="npe-spacing-row__icon">
          <SpacingIcon name={side} />
        </span>
      )}
      {custom && (
        <div class="npe-spacing-row__unit-input">
          {raw !== "" && !parsed ? (
            <input
              type="text"
              aria-label={label}
              value={raw}
              disabled={disabled}
              onInput={(event) => commit(event.currentTarget.value)}
            />
          ) : (
            <input
              type="number"
              aria-label={label}
              value={quantity}
              placeholder={placeholder}
              min={nonnegative ? 0 : undefined}
              step={step}
              disabled={disabled}
              onInput={(event) => {
                const input = event.currentTarget;
                if (input.validity.badInput) return;
                commit(input.value === "" ? "" : `${input.value}${unit}`);
              }}
              onKeyDown={(event) => {
                if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
                if (raw !== "" && !parsed) return;
                event.preventDefault();
                increment(
                  Number(quantity || 0) +
                    (event.key === "ArrowUp" ? 1 : -1) * step * (event.shiftKey ? 10 : 1),
                );
              }}
              onPointerDown={(event) => {
                if (
                  event.button !== 0 ||
                  event.isPrimary === false ||
                  disabled ||
                  (raw !== "" && !parsed)
                )
                  return;
                drag.current = {
                  id: event.pointerId,
                  y: event.clientY,
                  value: Number(quantity || 0),
                  active: false,
                };
                event.currentTarget.setPointerCapture(event.pointerId);
              }}
              onPointerMove={(event) => {
                const start = drag.current;
                if (!start || start.id !== event.pointerId) return;
                let distance = start.y - event.clientY;
                if (!start.active) {
                  if (Math.abs(distance) < 10) return;
                  start.active = true;
                  distance -= Math.sign(distance) * 10;
                }
                event.preventDefault();
                start.y = event.clientY;
                if (!distance) return;
                start.value +=
                  Math.ceil(Math.abs(distance)) *
                  Math.sign(distance) *
                  step *
                  (event.shiftKey ? 10 : 1);
                if (nonnegative) start.value = Math.max(0, start.value);
                increment(start.value);
              }}
              onPointerUp={finish}
              onPointerCancel={finish}
              onLostPointerCapture={finish}
            />
          )}
          <select
            aria-label={__("UnitInput.SelectUnit")}
            value={unit}
            disabled={disabled}
            onChange={(event) => {
              const next = event.currentTarget.value;
              setEmptyUnit(next);
              if (!parsed) return;
              if (!iconWidth) {
                commit(`${quantity}${next}`);
                return;
              }
              let amount = Number(quantity);
              if (unit === "px" && (next === "em" || next === "rem")) amount /= 16;
              else if ((unit === "em" || unit === "rem") && next === "px") amount = Math.round(amount * 16);
              else if (next === "%" || next === "vw" || next === "vh") amount = Math.min(100, amount);
              commit(`${Math.round(amount * 100) / 100}${next}`);
            }}
          >
            {UNITS.map((item) => (
              <option key={item} value={item}>
                {item}
              </option>
            ))}
          </select>
        </div>
      )}
      <div
        class="npe-spacing-row__range"
        style={{ "--npe-spacing-progress": `${(rangeValue / rangeMax) * 100}%` }}
      >
        <input
          type="range"
          aria-label={label}
          name={kind === "blockGap" || kind === "buttonGap" ? label : undefined}
          min={0}
          max={rangeMax}
          step={custom ? step : 1}
          value={rangeValue}
          aria-valuetext={custom ? undefined : valueLabel}
          disabled={disabled}
          onPointerUp={(event) => {
            if (
              !custom &&
              event.button === 0 &&
              event.isPrimary !== false &&
              (unresolvedPreset || (value.preset === null && value.custom === null)) &&
              event.currentTarget.value === "0"
            )
              choosePreset(0);
          }}
          onKeyDown={(event) => {
            if (custom || disabled) return;
            const current = Math.max(0, presetIndex + 1);
            const next =
              event.key === "Home"
                ? 0
                : event.key === "End"
                  ? presets.length
                  : event.key === "ArrowRight" || event.key === "ArrowUp"
                    ? Math.min(presets.length, current + 1)
                    : event.key === "ArrowLeft" || event.key === "ArrowDown"
                      ? Math.max(0, current - 1)
                      : null;
            if (next !== null) {
              event.preventDefault();
              choosePreset(next);
            }
          }}
          onInput={(event) => {
            if (disabled) return;
            const next = Number(event.currentTarget.value);
            if (custom) commit(`${next}${unit}`);
            else choosePreset(next);
          }}
        />
        {!custom && (
          <span class="npe-spacing-row__marks" aria-hidden="true">
            {Array.from({ length: presets.length + 1 }, (_, index) => (
              <i key={index} />
            ))}
          </span>
        )}
        {(minimum || value.preset !== null || value.custom !== null) && (
          <span class="npe-spacing-row__tooltip" aria-hidden="true">
            {custom ? rangeValue : valueLabel}
          </span>
        )}
      </div>
      {!custom && unresolvedPreset && (
        <span class="npe-spacing-row__unresolved" aria-hidden="true" title={valueLabel}>
          {valueLabel}
        </span>
      )}
      {presets.length > 0 && (
        <Button
          class="npe-spacing-row__custom"
          icon="settings"
          size="small"
          label={custom ? __("DimensionsPanel.UsePreset") : __("DimensionsPanel.SetCustomValue")}
          pressed={custom}
          disabled={disabled}
          onClick={() => setCustomMode(!custom)}
        />
      )}
    </div>
  );
}

function SpacingControl({
  kind,
  sides,
  node,
  palette,
  onChange,
  disabled = false,
}: Pick<DimensionsPanelProps, "node" | "palette" | "onChange"> & {
  readonly kind: SpacingKind;
  readonly sides: readonly SpacingSide[];
  readonly disabled?: boolean;
}) {
  const values = spacingValues(kind, node.attrs);
  const equal = (a: SpacingSide, b: SpacingSide) =>
    values[a].preset === values[b].preset && values[a].custom === values[b].custom;
  const [separated, setSeparated] = useState(
    () =>
      (sides.includes("top") && sides.includes("bottom") && !equal("top", "bottom")) ||
      (sides.includes("left") && sides.includes("right") && !equal("left", "right")),
  );
  const bindings = bindingsOf(node);
  const rows: { side: RowSide; sides: readonly SpacingSide[] }[] = [];
  if (separated) rows.push(...sides.map((side) => ({ side, sides: [side] })));
  else {
    for (const axis of ["vertical", "horizontal"] as const) {
      const pair: SpacingSide[] = axis === "vertical" ? ["top", "bottom"] : ["left", "right"];
      const available = pair.filter((side) => sides.includes(side));
      if (available.length)
        rows.push({ side: available.length === 2 ? axis : available[0]!, sides: available });
    }
  }
  return (
    <fieldset class="npe-spacing-control" aria-label={kindLabel(kind)}>
      <legend>{kindLabel(kind)}</legend>
      {sides.length > 1 && (
        <Button
          class="npe-spacing-control__link"
          size="small"
          label={separated ? __("DimensionsPanel.LinkSides") : __("DimensionsPanel.UnlinkSides")}
          disabled={disabled}
          onClick={() => setSeparated(!separated)}
        >
          <SpacingIcon name={separated ? "unlink" : "link"} />
        </Button>
      )}
      <div class="npe-spacing-control__rows">
        {rows.map((row) => {
          const rowDisabled =
            disabled ||
            row.sides.some((side) => spacingBindingBlocked(spacingNames(kind, side)[0], bindings));
          return (
            <SpacingRow
              key={row.side}
              side={row.side}
              kind={kind}
              value={values[row.sides[0]!]}
              presets={palette.spacing}
              disabled={rowDisabled}
              onChange={(value) => {
                if (!rowDisabled) onChange(spacingPatch(kind, node.attrs, row.sides, value));
              }}
            />
          );
        })}
      </div>
    </fieldset>
  );
}

export function DimensionsPanel(props: DimensionsPanelProps) {
  return (
    <DimensionsSession
      key={`${props.prefix}-${props.definition.name}-${props.node.attrs.id}`}
      {...props}
    />
  );
}

function DimensionsSession({
  store,
  definition,
  node,
  palette,
  prefix,
  onChange,
  announce,
  disabled = false,
  grid,
  flex,
}: DimensionsPanelProps) {
  const mobile = useViewportMatch("(max-width: 781px)");
  const imageMenu = definition.name === "core/image";
  const image = useImageDimensions(store, node, prefix);
  const featuredImage = store && definition.name === "core/post-featured-image";
  const featuredEdits = featuredImage ? featuredImageEdits(store, node) : null;
  const featuredNames = featuredImage
    ? Object.keys(FEATURED_IMAGE_DIMENSION_DEFAULTS) as (keyof typeof FEATURED_IMAGE_DIMENSION_DEFAULTS)[]
    : [];
  const minimums = dimensionAttributes(definition);
  const gap = !!definition.supports?.blockGap;
  const gapAxes = !!definition.supports?.blockGapAxes;
  const ratioSupported = !featuredImage && !!definition.supports?.aspectRatio;
  const ratio = ratioSupported ? containerAspectRatio(node.attrs.aspectRatio) : null;
  const buttonGap = definition.name === "core/buttons" && !!definition.attributes.buttonGap;
  const iconWidth = definition.name === "core/icon";
  const buttonWidth = definition.name === "core/button" && !!definition.attributes.buttonWidth;
  const supported = [
    ...image.names,
    ...featuredNames,
    ...(iconWidth ? ["width"] : []),
    ...spacingAttributes(definition),
    ...(gap ? ["blockGap", "customBlockGap"] : []),
    ...(buttonGap ? ["buttonGap"] : []),
    ...(buttonWidth ? ["buttonWidth"] : []),
    ...minimums,
    ...(ratioSupported ? ["aspectRatio"] : []),
    ...(grid ? ["gridSpan"] : []),
    ...(flex ? ["flexItem"] : []),
  ];
  const bindings = bindingsOf(node);
  const defaultsVisible =
    definition.name === "core/group" ||
    definition.name === "core/quote" ||
    definition.name === "core/button";
  const [visibility, setVisibility] = useState<Partial<Record<DimensionKind, boolean>>>({});
  const spacingGroups = KINDS.map((kind) => ({
    kind,
    label: kindLabel(kind),
    sides: SPACING_SIDES.filter((side) => supported.includes(spacingNames(kind, side)[0])),
  })).filter((group) => group.sides.length);
  const groups = [
    ...(iconWidth ? [{ kind: "width" as const, label: __("Common.Width"), sides: [] }] : []),
    ...spacingGroups,
    ...(gap
      ? [{ kind: "blockGap" as const, label: __("DimensionsPanel.BlockSpacing"), sides: [] }]
      : []),
    ...(buttonGap
      ? [{ kind: "buttonGap" as const, label: __("DimensionsPanel.BlockSpacing"), sides: [] }]
      : []),
    ...(buttonWidth
      ? [{ kind: "buttonWidth" as const, label: __("Common.Width"), sides: [] }]
      : []),
    ...(ratioSupported
      ? [{ kind: "aspectRatio" as const, label: __("GallerySettings.AspectRatio"), sides: [] }]
      : []),
    ...minimums.map((kind) => ({ kind, label: minimumLabel(kind), sides: [] })),
    ...(grid
      ? [{ kind: "gridSpan" as const, label: __("DimensionsPanel.GridSpan"), sides: [] }]
      : []),
    ...(flex
      ? [
          {
            kind: "flexItem" as const,
            label: flex.vertical ? __("Spacer.Height") : __("Common.Width"),
            sides: [],
          },
        ]
      : []),
  ];
  const spacingDefaults = definition.supports?.defaultControls?.spacing;
  const dimensionDefaults = definition.supports?.defaultControls?.dimensions;
  const defaultVisible = (kind: DimensionKind) =>
    (dimensionDefaults?.includes(kind) ??
      (definition.name === "core/cover" && kind === "minHeight")) ||
    (spacingDefaults !== undefined && ["padding", "margin", "blockGap"].includes(kind)
      ? spacingDefaults.includes(kind)
      : legacyDefaultVisible(kind));
  const legacyDefaultVisible = (kind: DimensionKind) =>
    (iconWidth && kind === "width") ||
    (image.names.length > 0 && kind === "margin") ||
    (featuredImage && (kind === "padding" || kind === "margin")) ||
    (definition.name === "core/post-content" && kind === "blockGap") ||
    (defaultsVisible && (kind === "padding" || kind === "margin" || kind === "blockGap")) ||
    (buttonGap && kind === "buttonGap") ||
    (buttonWidth && kind === "buttonWidth") ||
    (grid && kind === "gridSpan") ||
    (flex && kind === "flexItem") ||
    (["core/separator", "core/spacer"].includes(definition.name) && kind === "margin");
  const blocked = (name: string) =>
    disabled ||
    (featuredEdits !== null && Object.hasOwn(FEATURED_IMAGE_DIMENSION_DEFAULTS, name) &&
      !featuredEdits.can({ [name]: null })) ||
    (name === "minHeight" && ratioSupported && !!bindings.aspectRatio) ||
    (name === "aspectRatio" && !!bindings.aspectRatio) ||
    (image.names.some((key) => key === name) && Object.hasOwn(bindings, name)) ||
    (name === "flexItem" || name === "buttonGap" || name === "buttonWidth" || name === "gridSpan"
      ? Object.hasOwn(bindings, name)
      : name === "blockGap" || name === "customBlockGap"
        ? layoutBindingBlocked(name, bindings)
        : minimums.some((kind) => kind === name)
          ? Object.hasOwn(bindings, name)
          : spacingBindingBlocked(name, bindings));
  const visible = (kind: DimensionKind) =>
    defaultVisible(kind) ||
    (visibility[kind] ??
      supported.some(
        (name) =>
          (name === kind ||
            name.startsWith(kind) ||
            name.startsWith(`custom${kind[0]!.toUpperCase()}${kind.slice(1)}`)) &&
          node.attrs[name] != null,
      ));
  const namesFor = (kind: DimensionKind) =>
    supported.filter(
      (name) =>
        name === kind ||
        name.startsWith(kind) ||
        name.startsWith(`custom${kind[0]!.toUpperCase()}${kind.slice(1)}`),
    );
  const resetValue = (name: string) =>
    featuredImage && name === "aspectRatio" ? FEATURED_IMAGE_DIMENSION_DEFAULTS.aspectRatio : null;
  const modified = (name: string) => (node.attrs[name] ?? resetValue(name)) !== resetValue(name);
  const reset = (names: readonly string[]) => {
    const entries = names.filter((name) => !blocked(name)).map((name) => [name, resetValue(name)]);
    const patch = Object.fromEntries(entries);
    if (gapAxes && Object.hasOwn(patch, "blockGap")) {
      const current = node.attrs.blockGap;
      const rest =
        current && typeof current === "object" && !Array.isArray(current) ? { ...current } : {};
      delete rest.top;
      delete rest.left;
      patch.blockGap = Object.keys(rest).length ? rest : null;
      patch.customBlockGap = null;
    }
    if (entries.length) onChange(patch, true);
  };
  const featuredLabels = featuredImageDimensionLabels();
  const hasImageDimensions = featuredImage || image.names.length > 0;
  if (!groups.length && !hasImageDimensions) return null;
  const empty = !hasImageDimensions && !groups.some(({ kind }) => visible(kind));
  return (
    <section class="npe-dimensions" aria-labelledby={`${prefix}-dimensions-heading`}>
      <div class="npe-dimensions__heading">
        <h2 id={`${prefix}-dimensions-heading`}>{__("DimensionsPanel.Title")}</h2>
        <DropdownMenu
          key={disabled ? "disabled" : "editable"}
          icon={empty ? "plus" : "more-vertical"}
          label={__("DimensionsPanel.DimensionsOptions")}
          placement={imageMenu && !mobile ? "left-start" : "bottom-end"}
          popoverProps={
            imageMenu
              ? { offset: mobile ? 13 : 259, class: "npe-image-media-menu", width: 240 }
              : undefined
          }
          toggleProps={{
            size: "small",
            disabled,
            "aria-describedby": empty ? `${prefix}-dimensions-empty` : undefined,
          }}
          groups={[
            {
              label: __("DimensionsPanel.Size"),
              items: [
                ...groups.map(({ kind, label }) => ({
                  id: kind,
                  accessibleWhenDisabled: defaultVisible(kind) || image.names.length > 0,
                  label,
                  checked:
                    defaultVisible(kind) && namesFor(kind).some((name) => node.attrs[name] != null)
                      ? undefined
                      : visible(kind),
                  disabled:
                    disabled ||
                    namesFor(kind).every(blocked) ||
                    (defaultVisible(kind) &&
                      !namesFor(kind).some((name) => node.attrs[name] != null && !blocked(name))),
                  shortcut:
                    defaultVisible(kind) && namesFor(kind).some((name) => node.attrs[name] != null)
                      ? __("ColorRow.Reset")
                      : undefined,
                  closeOnSelect: false,
                  ariaLabel: defaultVisible(kind)
                    ? namesFor(kind).some((name) => node.attrs[name] != null)
                      ? sprintf(__("DimensionsPanel.Reset"), label)
                      : label
                    : sprintf(
                        visible(kind) ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"),
                        label,
                      ),
                  onSelect: () => {
                    if (disabled || namesFor(kind).every(blocked)) return;
                    if (defaultVisible(kind)) {
                      reset(namesFor(kind));
                      return;
                    }
                    const show = !visible(kind);
                    setVisibility((current) => ({ ...current, [kind]: show }));
                    if (show) announce(sprintf(__("LayoutPanel.IsNowVisible"), label));
                    else reset(namesFor(kind));
                  },
                })),
                ...image.items,
                ...featuredNames.map(name => {
                  const label = featuredLabels[name];
                  const hasValue = modified(name);
                  return {
                    id: `featured-image-${name}`,
                    label,
                    ariaLabel: hasValue ? sprintf(__("DimensionsPanel.Reset"), label) : label,
                    checked: hasValue ? undefined : true,
                    shortcut: hasValue ? __("ColorRow.Reset") : undefined,
                    accessibleWhenDisabled: true,
                    disabled: !hasValue || blocked(name),
                    closeOnSelect: false,
                    onSelect: () => reset([name]),
                  };
                }),
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  accessibleWhenDisabled: true,
                  label: __("BindingsPanel.ResetAll"),
                  closeOnSelect: false,
                  disabled:
                    disabled ||
                    (!groups.some(({ kind }) => !defaultVisible(kind) && visible(kind)) &&
                      !supported.some((name) => modified(name) && !blocked(name))),
                  onSelect: () => {
                    if (disabled) return;
                    reset(supported);
                    setVisibility({
                      padding: false,
                      margin: false,
                      blockGap: false,
                      buttonGap: false,
                      buttonWidth: false,
                      minHeight: false,
                      minWidth: false,
                      aspectRatio: false,
                    });
                    announce(__("LayoutPanel.AllOptionsReset"));
                  },
                },
              ],
            },
          ]}
        />
      </div>
      {empty && (
        <span id={`${prefix}-dimensions-empty`} class="npe-sb-visually-hidden">
          {__("QueryPanel.AllOptionsAreCurrentlyHidden")}
        </span>
      )}
      {groups
        .filter(({ kind }) => visible(kind))
        .map(({ kind, sides }) =>
          kind === "aspectRatio" ? (
            <label key={kind} for={`${prefix}-container-ratio`}>
              <span>{__("GallerySettings.AspectRatio")}</span>
              <select
                id={`${prefix}-container-ratio`}
                value={ratio ?? "auto"}
                disabled={blocked(kind)}
                onChange={(event) => {
                  const value = containerAspectRatio(event.currentTarget.value);
                  if (!blocked(kind) && value) onChange({ aspectRatio: value }, true);
                }}
              >
                <option value="auto">{__("GallerySettings.Original")}</option>
                {IMAGE_ASPECT_RATIOS.map((value, index) => (
                  <option key={value} value={value}>
                    {__(
                      [
                        "ImageDialog.AspectSquare",
                        "ImageDialog.AspectStandard",
                        "ImageDialog.AspectPortrait",
                        "ImageDialog.AspectClassic",
                        "ImageDialog.AspectClassicPortrait",
                        "ImageDialog.AspectWide",
                        "ImageDialog.AspectTall",
                      ][index]!,
                    )}
                  </option>
                ))}
                {ratio && ratio !== "auto" && !IMAGE_ASPECT_RATIOS.includes(ratio) && (
                  <option value={ratio}>{__("ImageDimensions.Custom")}</option>
                )}
              </select>
            </label>
          ) : kind === "width" ? (
            <fieldset key={kind} class="npe-spacing-control npe-minimum-control npe-width-control" aria-label={__("Common.Width")}>
              <legend>{__("Common.Width")}</legend>
              <SpacingRow
                kind={kind}
                label={__("Common.Width")}
                value={{
                  preset: null,
                  custom: typeof node.attrs.width === "string" ? node.attrs.width : null,
                }}
                presets={[]}
                disabled={blocked(kind)}
                onChange={(value) => {
                  if (!blocked(kind)) onChange({ width: value.custom });
                }}
              />
            </fieldset>
          ) : kind === "flexItem" ? (
            <FlexItemControl
              key={kind}
              node={node}
              vertical={!!flex?.vertical}
              disabled={blocked(kind)}
              onChange={onChange}
            />
          ) : kind === "gridSpan" ? (
            <div key={kind} class="npe-grid-span">
              {(["columnSpan", "rowSpan"] as const).map((axis) => {
                const span = readGridSpan(node.attrs.gridSpan);
                const maximum = axis === "columnSpan" ? grid?.columns : undefined;
                return (
                  <label class="npe-grid-span__control" for={`${prefix}-${axis}`} key={axis}>
                    <span>
                      {axis === "columnSpan"
                        ? __("DimensionsPanel.ColumnSpan")
                        : __("DimensionsPanel.RowSpan")}
                    </span>
                    <input
                      id={`${prefix}-${axis}`}
                      type="number"
                      min="1"
                      max={maximum}
                      step="1"
                      value={(axis === "columnSpan" ? span?.columns : span?.rows) || 1}
                      disabled={blocked(kind)}
                      onInput={(event) => {
                        if (blocked(kind)) return;
                        const raw = event.currentTarget.value;
                        const value = raw === "" ? undefined : Number(raw);
                        if (
                          value !== undefined &&
                          (!Number.isInteger(value) ||
                            value < 1 ||
                            value > 2147483647 ||
                            (maximum !== undefined && value > maximum))
                        )
                          return;
                        const next = {
                          ...(span?.columns ? { columnSpan: span.columns } : {}),
                          ...(span?.rows ? { rowSpan: span.rows } : {}),
                        };
                        if (value === undefined) delete next[axis];
                        else next[axis] = value;
                        onChange({ gridSpan: Object.keys(next).length ? next : null }, true);
                      }}
                    />
                  </label>
                );
              })}
            </div>
          ) : kind === "buttonWidth" ? (
            <fieldset
              key={kind}
              class="npe-spacing-control npe-button-width-control"
              aria-label={__("Common.Width")}
            >
              <legend>{__("Common.Width")}</legend>
              <div class="npe-spacing-control__rows">
                <SpacingRow
                  kind={kind}
                  presets={palette.buttonWidths ?? DEFAULT_BUTTON_WIDTHS}
                  disabled={blocked(kind)}
                  value={{
                    preset:
                      typeof node.attrs.buttonWidth === "string" &&
                      node.attrs.buttonWidth.startsWith("var:preset|dimension|")
                        ? node.attrs.buttonWidth.slice(21)
                        : null,
                    custom:
                      typeof node.attrs.buttonWidth === "string" &&
                      !node.attrs.buttonWidth.startsWith("var:preset|dimension|")
                        ? node.attrs.buttonWidth
                        : null,
                  }}
                  onChange={(value) => {
                    if (blocked(kind)) return;
                    const raw =
                      value.preset !== null ? `var:preset|dimension|${value.preset}` : value.custom;
                    if (raw === null || buttonWidthValue(raw) !== null)
                      onChange({ buttonWidth: raw });
                  }}
                />
              </div>
            </fieldset>
          ) : kind === "buttonGap" ? (
            <fieldset
              key={kind}
              class="npe-spacing-control npe-gap-control"
              aria-label={__("DimensionsPanel.BlockSpacing")}
            >
              <legend>{__("DimensionsPanel.BlockSpacing")}</legend>
              <div class="npe-spacing-control__rows">
                {(
                  [
                    ["top", "vertical"],
                    ["left", "horizontal"],
                  ] as const
                ).map(([axis, side]) => {
                  const current = node.attrs.buttonGap;
                  const record =
                    current && typeof current === "object" && !Array.isArray(current)
                      ? (current as Record<string, unknown>)
                      : {};
                  const raw = record[axis];
                  const preset =
                    typeof raw === "string" && buttonGapValue(raw) !== null
                      ? (/^var:preset\|spacing\|([a-z0-9][a-z0-9-]*)$/.exec(raw)?.[1] ?? null)
                      : null;
                  return (
                    <SpacingRow
                      key={axis}
                      kind={kind}
                      side={side}
                      presets={palette.spacing}
                      disabled={blocked(kind)}
                      value={{
                        preset,
                        custom: preset === null && typeof raw === "string" ? raw : null,
                      }}
                      onChange={(value) => {
                        if (blocked(kind)) return;
                        const next = { ...record };
                        const raw =
                          value.preset !== null
                            ? `var:preset|spacing|${value.preset}`
                            : value.custom;
                        if (raw === null) delete next[axis];
                        else if (buttonGapValue(raw) !== null) next[axis] = raw;
                        else return;
                        onChange({ buttonGap: Object.keys(next).length ? next : null });
                      }}
                    />
                  );
                })}
              </div>
            </fieldset>
          ) : kind === "blockGap" && gapAxes ? (
            <fieldset
              key={kind}
              class="npe-spacing-control npe-gap-control"
              aria-label={__("DimensionsPanel.BlockSpacing")}
            >
              <legend>{__("DimensionsPanel.BlockSpacing")}</legend>
              <div class="npe-spacing-control__rows">
                {(
                  [
                    ["top", "vertical"],
                    ["left", "horizontal"],
                  ] as const
                ).map(([axis, side]) => {
                  const values = blockGapAxisValues(node.attrs);
                  const raw = values?.[axis];
                  const preset =
                    typeof raw === "string"
                      ? (/^var:preset\|spacing\|([a-z0-9][a-z0-9-]*)$/.exec(raw)?.[1] ?? null)
                      : null;
                  return (
                    <SpacingRow
                      key={axis}
                      kind={kind}
                      side={side}
                      presets={palette.spacing}
                      placeholder="2em"
                      disabled={blocked(kind)}
                      value={{ preset, custom: preset === null ? (raw ?? null) : null }}
                      onChange={(value) => {
                        if (blocked(kind)) return;
                        const current = node.attrs.blockGap;
                        const next = {
                          ...(current && typeof current === "object" && !Array.isArray(current)
                            ? current
                            : {}),
                          ...values,
                        };
                        const raw =
                          value.preset !== null
                            ? `var:preset|spacing|${value.preset}`
                            : value.custom;
                        if (raw === null) delete next[axis];
                        else if (buttonGapValue(raw) !== null) next[axis] = raw;
                        else return;
                        onChange(
                          {
                            blockGap: Object.keys(next).length ? next : null,
                            customBlockGap: null,
                          },
                          true,
                        );
                      }}
                    />
                  );
                })}
              </div>
            </fieldset>
          ) : kind === "blockGap" ? (
            <fieldset
              key={kind}
              class="npe-spacing-control npe-gap-control"
              aria-label={__("DimensionsPanel.BlockSpacing")}
            >
              <legend>{__("DimensionsPanel.BlockSpacing")}</legend>
              <div class="npe-spacing-control__rows">
                <SpacingRow
                  kind={kind}
                  presets={palette.spacing}
                  disabled={blocked(kind)}
                  value={{
                    preset: typeof node.attrs.blockGap === "string" ? node.attrs.blockGap : null,
                    custom:
                      typeof node.attrs.customBlockGap === "string"
                        ? node.attrs.customBlockGap
                        : null,
                  }}
                  onChange={(value) => {
                    if (!blocked(kind))
                      onChange({ blockGap: value.preset, customBlockGap: value.custom });
                  }}
                />
              </div>
            </fieldset>
          ) : kind === "minHeight" || kind === "minWidth" ? (
            <fieldset
              key={kind}
              class="npe-spacing-control npe-minimum-control"
              aria-label={minimumLabel(kind)}
            >
              <legend>{minimumLabel(kind)}</legend>
              <div class="npe-spacing-control__rows">
                <SpacingRow
                  kind={kind}
                  value={{
                    preset: null,
                    custom:
                      kind === "minHeight" && ratio && ratio !== "auto"
                        ? null
                        : typeof node.attrs[kind] === "string"
                          ? node.attrs[kind]
                          : null,
                  }}
                  presets={[]}
                  disabled={blocked(kind)}
                  onChange={(value) => {
                    if (!blocked(kind)) onChange({ [kind]: value.custom });
                  }}
                />
              </div>
            </fieldset>
          ) : (
            <SpacingControl
              key={kind}
              kind={kind}
              sides={sides}
              node={node}
              palette={palette}
              onChange={onChange}
              disabled={disabled}
            />
          ),
        )}
      {image.controls}
      {featuredImage && <PostFeaturedImageDimensions store={store} node={node} prefix={prefix} />}
    </section>
  );
}
