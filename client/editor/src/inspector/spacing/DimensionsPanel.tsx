/** WordPress 尺寸面板；显隐与关联状态仅保留在当前区块会话中。 */
import { useRef, useState } from "preact/hooks";
import type { TargetedPointerEvent } from "preact";
import { __, sprintf } from "@netpress/editor-sdk";
import { Button } from "../../app/components/Button";
import { DropdownMenu } from "../../app/components/DropdownMenu";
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
import { dimensionAttributes, type MinimumDimension } from "../../schema/dimensions";
import { layoutBindingBlocked } from "../../schema/layout";
import type { ThemePreset } from "../controls/types";
import type { DimensionsPanelProps } from "./types";
import { SpacingIcon } from "./SpacingIcon";
import "../../tokens/wp-spacing.css";
import "./spacing.css";

const UNITS = ["px", "%", "em", "rem", "vw", "vh"];
const LENGTH = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|%|em|rem|vw|vh)?$/;
type RowSide = SpacingSide | "vertical" | "horizontal";
function sideLabel(side: RowSide) {
  return {
    top: __("顶部"),
    bottom: __("底部"),
    left: __("左"),
    right: __("右"),
    vertical: __("垂直"),
    horizontal: __("水平"),
  }[side];
}
type DimensionKind = SpacingKind | MinimumDimension | "blockGap";
const minimumLabel = (kind: MinimumDimension) =>
  kind === "minHeight" ? __("最小高度") : __("最小宽度");
const KINDS = ["padding", "margin"] as const;
const kindLabel = (kind: SpacingKind) => (kind === "padding" ? __("内边距") : __("外边距"));

function SpacingRow({
  side,
  kind,
  value,
  presets,
  disabled,
  onChange,
}: {
  readonly side?: RowSide;
  readonly kind: DimensionKind;
  readonly value: SpacingValue;
  readonly presets: readonly ThemePreset[];
  readonly disabled: boolean;
  readonly onChange: (value: SpacingValue) => void;
}) {
  const minimum = kind === "minHeight" || kind === "minWidth";
  const nonnegative = kind !== "margin";
  const [customMode, setCustomMode] = useState<boolean | null>(null);
  const [emptyUnit, setEmptyUnit] = useState("px");
  const drag = useRef<{ id: number; y: number; value: number; active: boolean } | null>(null);
  const custom = !presets.length || (customMode ?? (value.custom !== null && value.custom !== "0"));
  const presetIndex = presets.findIndex((preset) => preset.slug === value.preset);
  const raw =
    value.preset !== null ? (presets[presetIndex]?.value ?? value.preset) : (value.custom ?? "");
  const parsed = LENGTH.exec(raw);
  const quantity = parsed?.[1] ?? raw;
  const unit = parsed?.[2] ?? emptyUnit;
  const step = unit === "em" || unit === "rem" ? 0.01 : 1;
  const maximum =
    unit === "px"
      ? minimum
        ? 1000
        : 300
      : unit === "em" || unit === "rem"
        ? minimum
          ? 50
          : 10
        : 100;
  const label =
    kind === "blockGap"
      ? __("区块间距")
      : minimum
        ? minimumLabel(kind)
        : `${sideLabel(side!)} ${kindLabel(kind)}`;
  const rangeValue = custom
    ? parsed
      ? Math.max(0, Math.min(maximum, Number(quantity)))
      : 0
    : presetIndex + 1;
  const rangeMax = custom ? maximum : presets.length;
  const valueLabel = custom
    ? raw || __("无")
    : value.preset !== null
      ? presets[presetIndex]?.name || value.preset
      : value.custom && value.custom !== "0"
        ? value.custom
        : __("无");
  const commit = (text: string) => {
    if (disabled) return;
    if (text === "") {
      setCustomMode(true);
      onChange({ preset: null, custom: null });
    } else if (LENGTH.test(text) && (kind === "margin" || Number.parseFloat(text) >= 0)) {
      setCustomMode(true);
      onChange({
        preset: null,
        custom: kind === "blockGap" && Number.parseFloat(text) === 0 ? "0" : text,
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
            aria-label={__("选择单位")}
            value={unit}
            disabled={disabled}
            onChange={(event) => {
              setEmptyUnit(event.currentTarget.value);
              if (parsed) commit(`${quantity}${event.currentTarget.value}`);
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
      {!custom && kind !== "blockGap" && presets.length + 1 > 8 ? (
        <select
          class="npe-spacing-row__preset-select"
          aria-label={label}
          disabled={disabled}
          value={
            (value.preset !== null && presetIndex < 0) ||
            (value.custom !== null && value.custom !== "0")
              ? "current"
              : String(presetIndex + 1)
          }
          onChange={(event) => {
            if (event.currentTarget.value === "current") setCustomMode(true);
            else choosePreset(Number(event.currentTarget.value));
          }}
        >
          <option value="0">{__("无")}</option>
          {presets.map((preset, index) => (
            <option key={preset.slug} value={String(index + 1)}>
              {preset.name || preset.slug}
            </option>
          ))}
          {((value.preset !== null && presetIndex < 0) ||
            (value.custom !== null && value.custom !== "0")) && (
            <option value="current">{sprintf(__("自定义（{0}）"), raw)}</option>
          )}
        </select>
      ) : (
        <div
          class="npe-spacing-row__range"
          style={{ "--npe-spacing-progress": `${(rangeValue / rangeMax) * 100}%` }}
        >
          <input
            type="range"
            aria-label={label}
            name={kind === "blockGap" ? label : undefined}
            min={0}
            max={rangeMax}
            step={custom ? step : 1}
            value={rangeValue}
            aria-valuetext={custom ? undefined : valueLabel}
            disabled={disabled}
            onPointerUp={(event) => {
              if (
                !custom &&
                value.preset === null &&
                value.custom === null &&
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
      )}
      {presets.length > 0 && (
        <Button
          class="npe-spacing-row__custom"
          icon="settings"
          size="small"
          label={custom ? __("使用预设") : __("设置自定义值")}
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
}: Pick<DimensionsPanelProps, "node" | "palette" | "onChange"> & {
  readonly kind: SpacingKind;
  readonly sides: readonly SpacingSide[];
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
          label={separated ? __("各边统一调整") : __("各边分别调整")}
          onClick={() => setSeparated(!separated)}
        >
          <SpacingIcon name={separated ? "unlink" : "link"} />
        </Button>
      )}
      <div class="npe-spacing-control__rows">
        {rows.map((row) => {
          const disabled = row.sides.some((side) =>
            spacingBindingBlocked(spacingNames(kind, side)[0], bindings),
          );
          return (
            <SpacingRow
              key={row.side}
              side={row.side}
              kind={kind}
              value={values[row.sides[0]!]}
              presets={palette.spacing}
              disabled={disabled}
              onChange={(value) => {
                if (!disabled) onChange(spacingPatch(kind, node.attrs, row.sides, value));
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
  definition,
  node,
  palette,
  prefix,
  onChange,
  announce,
}: DimensionsPanelProps) {
  const minimums = dimensionAttributes(definition);
  const gap = !!definition.supports?.layout && !!definition.supports.blockGap;
  const supported = [
    ...spacingAttributes(definition),
    ...(gap ? ["blockGap", "customBlockGap"] : []),
    ...minimums,
  ];
  const bindings = bindingsOf(node);
  const defaultsVisible = definition.name === "core/group";
  const [visibility, setVisibility] = useState<Partial<Record<DimensionKind, boolean>>>({});
  const spacingGroups = KINDS.map((kind) => ({
    kind,
    label: kindLabel(kind),
    sides: SPACING_SIDES.filter((side) => supported.includes(spacingNames(kind, side)[0])),
  })).filter((group) => group.sides.length);
  const groups = [
    ...spacingGroups,
    ...(gap ? [{ kind: "blockGap" as const, label: __("区块间距"), sides: [] }] : []),
    ...minimums.map((kind) => ({ kind, label: minimumLabel(kind), sides: [] })),
  ];
  const defaultVisible = (kind: DimensionKind) =>
    defaultsVisible && (kind === "padding" || kind === "margin" || kind === "blockGap");
  const blocked = (name: string) =>
    name === "blockGap" || name === "customBlockGap"
      ? layoutBindingBlocked(name, bindings)
      : minimums.some((kind) => kind === name)
        ? Object.hasOwn(bindings, name)
        : spacingBindingBlocked(name, bindings);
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
  const reset = (names: readonly string[]) => {
    const entries = names.filter((name) => !blocked(name)).map((name) => [name, null]);
    if (entries.length) onChange(Object.fromEntries(entries), true);
  };
  if (!groups.length) return null;
  const empty = !groups.some(({ kind }) => visible(kind));
  return (
    <section class="npe-dimensions" aria-labelledby={`${prefix}-dimensions-heading`}>
      <div class="npe-dimensions__heading">
        <h2 id={`${prefix}-dimensions-heading`}>{__("尺寸")}</h2>
        <DropdownMenu
          icon={empty ? "plus" : "more-vertical"}
          label={__("尺寸 选项")}
          toggleProps={{
            size: "small",
            "aria-describedby": empty ? `${prefix}-dimensions-empty` : undefined,
          }}
          groups={[
            {
              label: __("尺寸"),
              items: groups.map(({ kind, label }) => ({
                id: kind,
                label,
                checked:
                  defaultVisible(kind) && namesFor(kind).some((name) => node.attrs[name] != null)
                    ? undefined
                    : visible(kind),
                disabled:
                  defaultVisible(kind) &&
                  !namesFor(kind).some((name) => node.attrs[name] != null && !blocked(name)),
                shortcut:
                  defaultVisible(kind) && namesFor(kind).some((name) => node.attrs[name] != null)
                    ? __("重置")
                    : undefined,
                closeOnSelect: false,
                ariaLabel: defaultVisible(kind)
                  ? namesFor(kind).some((name) => node.attrs[name] != null)
                    ? sprintf(__("重置 {0}"), label)
                    : label
                  : sprintf(visible(kind) ? __("隐藏并重置 {0}") : __("显示 {0}"), label),
                onSelect: () => {
                  if (defaultVisible(kind)) {
                    reset(namesFor(kind));
                    return;
                  }
                  const show = !visible(kind);
                  setVisibility((current) => ({ ...current, [kind]: show }));
                  if (show) announce(sprintf(__("{0} 现已可见"), label));
                  else reset(namesFor(kind));
                },
              })),
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("重置全部"),
                  closeOnSelect: false,
                  disabled:
                    !groups.some(({ kind }) => !defaultVisible(kind) && visible(kind)) &&
                    !supported.some((name) => node.attrs[name] != null && !blocked(name)),
                  onSelect: () => {
                    reset(supported);
                    setVisibility({
                      padding: false,
                      margin: false,
                      blockGap: false,
                      minHeight: false,
                      minWidth: false,
                    });
                    announce(__("全部选项已重置"));
                  },
                },
              ],
            },
          ]}
        />
      </div>
      {empty && (
        <span id={`${prefix}-dimensions-empty`} class="npe-sb-visually-hidden">
          {__("当前全部选项已隐藏")}
        </span>
      )}
      {groups
        .filter(({ kind }) => visible(kind))
        .map(({ kind, sides }) =>
          kind === "blockGap" ? (
            <fieldset
              key={kind}
              class="npe-spacing-control npe-gap-control"
              aria-label={__("区块间距")}
            >
              <legend>{__("区块间距")}</legend>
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
                    custom: typeof node.attrs[kind] === "string" ? node.attrs[kind] : null,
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
            />
          ),
        )}
    </section>
  );
}
