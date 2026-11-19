/** 按区块能力显示边框与圆角；显示模式只改本地状态，用户修改数值后才生成属性补丁。 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { __, sprintf } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import {
  BORDER_ATTRIBUTES,
  BORDER_CORNERS,
  borderAttributes,
  borderBindingBlocked,
  borderColor,
  borderRecord,
  isBorderLength,
  type BorderAttribute,
} from "../schema/border";
import { shadowCss } from "../schema/shadow";
import { ShadowControl } from "./ShadowControl";
import type { BlockDefinition } from "../schema/definitions";
import type { ThemePalette } from "./controls/types";
import { SpacingIcon } from "./spacing/SpacingIcon";
import { ColorRow } from "./colors/ColorRow";
import { LengthControl } from "./typography/TypographyPanel";
import "./border.css";

const UNITS = ["px", "%", "em", "rem", "vw", "vh"];
const EDGES = BORDER_ATTRIBUTES.slice(0, 5);
function EdgeColor({
  id,
  value,
  palette,
  disabled,
  colorEnabled,
  styleEnabled,
  onChange,
}: {
  id: string;
  value: Record<string, unknown>;
  palette: ThemePalette;
  disabled: boolean;
  colorEnabled: boolean;
  styleEnabled: boolean;
  onChange: (patch: Record<string, string | null>) => void;
}) {
  const anchor = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  useLayoutEffect(() => {
    if (disabled) setOpen(false);
  }, [disabled]);
  const color = borderColor(value.color);
  const preset =
    typeof value.color === "string"
      ? /^(?:var:preset\|color\|([a-z0-9][a-z0-9-]*)|var\(--np-color-([a-z0-9][a-z0-9-]*)\))$/.exec(
          value.color,
        )
      : null;
  const slug = preset?.[1] ?? preset?.[2] ?? null;
  const style = ["solid", "dashed", "dotted"].includes(String(value.style))
    ? String(value.style)
    : "";
  return (
    <>
      <button
        ref={anchor}
        type="button"
        class="npe-border__color"
        disabled={disabled}
        aria-label={
          colorEnabled && styleEnabled
            ? sprintf(
                __("Border.ColorStylePicker"),
                color ?? __("ColorControl.None"),
                style || __("Common.Default"),
              )
            : colorEnabled
              ? `${__("ColorRow.Color")}: ${color ?? __("ColorControl.None")}`
              : __("Border.Style")
        }
        aria-haspopup="dialog"
        aria-expanded={open && !disabled}
        onClick={() => setOpen(!open)}
      >
        <span
          style={{
            background: slug
              ? (palette.colors.find((item) => item.slug === slug)?.value ?? color ?? undefined)
              : (color ?? undefined),
          }}
        />
      </button>
      {open && !disabled && (
        <Popover
          anchor={anchor.current}
          placement="left-start"
          offset={
            anchor.current
              ? Number.parseFloat(
                  getComputedStyle(anchor.current).getPropertyValue(
                    "--npa-wp-color-row-popover-offset",
                  ),
                ) || 36
              : 36
          }
          class="npe-border__popover"
          role="dialog"
          label={
            colorEnabled && styleEnabled
              ? __("Border.ColorStyle")
              : colorEnabled
                ? __("ColorRow.Color")
                : __("Border.Style")
          }
          trapFocus
          onClose={() => setOpen(false)}
        >
          {colorEnabled && (
            <ColorRow
              inline
              hideClear
              id={`${id}-color`}
              preset={slug}
              custom={slug ? null : color}
              palette={palette.colors}
              disabled={disabled}
              onChange={(preset, custom) =>
                onChange({ color: preset ? `var:preset|color|${preset}` : custom })
              }
            />
          )}
          {styleEnabled && (
            <>
              <h3 class="npe-border__style-label">{__("Border.Style")}</h3>
              <div role="group" aria-label={__("Border.Style")} class="npe-border__styles">
                {["solid", "dashed", "dotted"].map((line) => (
                  <button
                    type="button"
                    key={line}
                    aria-label={
                      (
                        {
                          solid: __("Border.solid"),
                          dashed: __("Border.dashed"),
                          dotted: __("Border.dotted"),
                        } as Record<string, string>
                      )[line]
                    }
                    aria-pressed={style === line}
                    onClick={() => onChange({ style: style === line ? null : line })}
                  >
                    <span style={{ borderTopStyle: line }} />
                  </button>
                ))}
              </div>
            </>
          )}
          <Button
            class="npe-border__reset"
            variant="tertiary"
            disabled={!(colorEnabled && color) && !(styleEnabled && style)}
            onClick={() =>
              onChange({
                ...(colorEnabled ? { color: null } : {}),
                ...(styleEnabled ? { style: null } : {}),
              })
            }
          >
            {__("ColorRow.Reset")}
          </Button>
        </Popover>
      )}
    </>
  );
}
export function BorderPanel({
  definition,
  node,
  palette,
  prefix,
  disabled = false,
  onChange,
}: {
  disabled?: boolean;
  definition: BlockDefinition;
  node: Node;
  palette: ThemePalette;
  prefix: string;
  onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const names = borderAttributes(definition);
  const flags = definition.supports?.borderControls;
  const enabled = (name: string) => !flags?.length || flags.includes(name);
  const attrs = node.attrs;
  const zeroSelections = useRef<Record<string, { color: unknown; style: unknown }>>({});
  const bindings = bindingsOf(node);
  const defaults = definition.supports?.defaultControls?.border;
  const legacyDefaultVisible = [
    "core/quote",
    "core/button",
    "core/image",
    "core/post-featured-image",
  ].includes(definition.name);
  const [visibility, setVisibility] = useState<Record<string, boolean>>({});
  const [separate, setSeparate] = useState(() =>
    EDGES.slice(1).some((name) => Object.keys(borderRecord(attrs[name])).length > 0),
  );
  const [corners, setCorners] = useState(() =>
    BORDER_CORNERS.some((name) => name in borderRecord(attrs.borderRadius)),
  );
  const shadows = definition.supports?.shadow
    ? (palette.shadows ?? []).filter(
        (item) => /^[a-z0-9][a-z0-9-]*$/.test(item.slug) && shadowCss(item.value),
      )
    : [];
  const hasShadow = shadows.length > 0;
  if (!names.length && !hasShadow) return null;
  const title = hasShadow
    ? names.length
      ? __("Shadow.BorderAndShadow")
      : __("Shadow.Title")
    : __("Border.Title");
  const controls = [
    ...(names.some((name) => EDGES.includes(name)) ? ["border"] : []),
    ...(names.includes("borderRadius") ? ["borderRadius"] : []),
    ...(hasShadow ? ["shadow"] : []),
  ];
  const defaultVisible = (id: string) =>
    defaults === undefined
      ? id !== "shadow" && legacyDefaultVisible
      : id === "border"
        ? ["color", "style", "width"].some((key) => defaults.includes(key) && enabled(key))
        : defaults.includes(id === "borderRadius" ? "radius" : id);
  const visible = (id: string) =>
    defaultVisible(id) ||
    (visibility[id] ?? (id === "border" ? EDGES.some((name) => !!attrs[name]) : !!attrs[id]));
  const empty = !controls.some(visible);
  const blocked = (name: string) =>
    disabled || (name === "shadow" ? !!bindings.shadow : borderBindingBlocked(name, bindings));
  const fieldNames = (id: string): readonly string[] => id === "border" ? EDGES : [id];
  const editableKeys = (name: string) =>
    name === "borderRadius" ? ["all", ...BORDER_CORNERS] : ["color", "style", "width"].filter(enabled);
  const canReset = (name: string) =>
    !blocked(name) && (name === "shadow"
      ? !!attrs.shadow
      : editableKeys(name).some((key) => Object.hasOwn(borderRecord(attrs[name]), key)));
  const reset = (fields: readonly string[]) => {
    const patch = Object.fromEntries(
      fields
        .filter(canReset)
        .map((name) => {
          // 重置已知边框值时保留插件扩展字段。
          const rest = Object.fromEntries(
            Object.entries(borderRecord(attrs[name])).filter(([key]) => !editableKeys(name).includes(key)),
          );
          return [name, name === "shadow" || !Object.keys(rest).length ? null : rest];
        }),
    );
    if (Object.keys(patch).length) onChange(patch, true);
  };
  const edgeValue = (name: string) => ({
    ...borderRecord(attrs.border),
    ...borderRecord(attrs[name === "border" ? "borderTop" : name]),
  });
  const updateEdge = (name: BorderAttribute, patch: Record<string, string | null>) => {
    if (blocked(name)) return;
    const updated = (value: Record<string, unknown>) => {
      const next = { ...value, ...patch };
      for (const key of Object.keys(next)) if (next[key] === null) delete next[key];
      return Object.keys(next).length ? next : null;
    };
    const changes: Record<string, unknown> = {};
    if (name === "border") {
      // 隐藏的能力字段保持原位；例如仅调颜色不能抹掉插件的每边宽度。
      const fields = ["width", "style", "color"].filter(enabled);
      changes.border = updated({
        ...borderRecord(attrs.border),
        ...Object.fromEntries(
          Object.entries(borderRecord(attrs.borderTop)).filter(([key]) => fields.includes(key)),
        ),
      });
      for (const key of EDGES.slice(1)) {
        const unknown = Object.fromEntries(
          Object.entries(borderRecord(attrs[key])).filter(([field]) => !fields.includes(field)),
        );
        changes[key] = Object.keys(unknown).length ? unknown : null;
      }
    } else if (attrs.border && !EDGES.slice(1).some((key) => bindings[key])) {
      // 首次编辑才展开统一边；已有每边覆盖和扩展字段优先保留。
      changes.border = null;
      for (const key of EDGES.slice(1))
        changes[key] = key === name ? updated(edgeValue(key)) : edgeValue(key);
    } else changes[name] = updated(edgeValue(name));
    onChange(changes);
  };
  const radius = borderRecord(attrs.borderRadius);
  const radiusValue = (key: string) =>
    isBorderLength(radius[key] ?? radius.all ?? (key === "all" ? radius.topLeft : undefined))
      ? String(radius[key] ?? radius.all ?? radius.topLeft)
      : "";
  const edgeLabels: Record<string, string> = {
    border: __("Border.Width"),
    borderTop: __("DimensionsPanel.Top"),
    borderRight: __("Labels.Right"),
    borderBottom: __("DimensionsPanel.Bottom"),
    borderLeft: __("Labels.Left"),
  };
  const cornerLabels: Record<string, string> = {
    all: __("Border.Radius"),
    topLeft: __("Border.TopLeft"),
    topRight: __("Border.TopRight"),
    bottomLeft: __("Border.BottomLeft"),
    bottomRight: __("Border.BottomRight"),
  };
  return (
    <section class="npe-border npe-typography" aria-labelledby={`${prefix}-border-heading`}>
      <div class="npe-typography__heading">
        <h2 id={`${prefix}-border-heading`}>{title}</h2>
        <DropdownMenu
          key={disabled ? "disabled" : "editable"}
          toggleProps={{
            size: "small",
            disabled,
            "aria-describedby": empty ? `${prefix}-border-empty` : undefined,
          }}
          icon={empty ? "plus" : "more-vertical"}
          label={sprintf(__("QueryPanel.Options"), title)}
          groups={[
            {
              items: controls.map((id) => {
                const label = id === "shadow" ? __("Shadow.Title") :
                  id === "border" ? __("Border.Title") : __("Border.Corners");
                const fields = fieldNames(id);
                const fixed = defaultVisible(id);
                const shown = visible(id);
                const resettable = fields.some(canReset);
                return {
                  id,
                  label,
                  checked: fixed && resettable ? undefined : shown,
                  disabled: fields.every(blocked) || (fixed && !resettable),
                  accessibleWhenDisabled: fixed,
                  ariaLabel: fixed
                    ? resettable ? sprintf(__("DimensionsPanel.Reset"), label) : undefined
                    : sprintf(shown ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"), label),
                  closeOnSelect: false,
                  onSelect: () => {
                    if (fixed || shown) reset(fields);
                    if (!fixed) setVisibility((current) => ({ ...current, [id]: !shown }));
                  },
                };
              }),
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: !controls.some(
                    (id) => fieldNames(id).some(canReset) ||
                      (visibility[id] === true && fieldNames(id).some((name) => !blocked(name))),
                  ),
                  onSelect: () => {
                    reset(controls.flatMap(fieldNames));
                    setVisibility({});
                  },
                },
              ],
            },
          ]}
        />
      </div>
      {empty && (
        <span id={`${prefix}-border-empty`} class="npe-sb-visually-hidden">
          {__("QueryPanel.AllOptionsAreCurrentlyHidden")}
        </span>
      )}
      {controls.includes("border") && visible("border") && (
        <div class={`npe-border__edges ${separate ? "is-separated" : "is-unified"}`}>
          <div class="npe-border__label">
            <span class={separate ? undefined : "npe-sb-visually-hidden"}>
              {__("Border.Width")}
            </span>
            <Button
              size="small"
              label={separate ? __("DimensionsPanel.LinkSides") : __("DimensionsPanel.UnlinkSides")}
              disabled={disabled || EDGES.every(blocked)}
              aria-pressed={!separate}
              onClick={() => setSeparate(!separate)}
            >
              <SpacingIcon name={separate ? "unlink" : "link"} />
            </Button>
          </div>
          {(separate ? EDGES.slice(1) : ["border" as const]).map((name) => {
            const value = edgeValue(name);
            const disabled = blocked(name);
            return (
              <div key={name} class="npe-border__edge">
                {separate && <label for={`${prefix}-${name}`}>{edgeLabels[name]}</label>}
                <div
                  class={`npe-border__width ${enabled("color") || enabled("style") ? "has-picker" : ""}`}
                >
                  {(enabled("color") || enabled("style")) && (
                    <EdgeColor
                      id={`${prefix}-${name}`}
                      value={value}
                      palette={palette}
                      disabled={disabled}
                      colorEnabled={enabled("color")}
                      styleEnabled={enabled("style")}
                      onChange={(patch) => updateEdge(name, patch)}
                    />
                  )}
                  {enabled("width") && (
                    <LengthControl
                      id={`${prefix}-${name}`}
                      label={separate ? edgeLabels[name]! : __("Border.Width")}
                      value={isBorderLength(value.width) ? value.width : ""}
                      disabled={disabled}
                      allowedUnits={UNITS}
                      rangeDefault={0}
                      onChange={(width) => {
                        const zero = (input: unknown) =>
                          typeof input === "string" && Number.parseFloat(input) === 0;
                        const patch: Record<string, string | null> = { width };
                        const selectionKey = `${String(attrs.id)}-${name}`;
                        if (zero(width) && !zero(value.width)) {
                          zeroSelections.current[selectionKey] = {
                            color: value.color,
                            style: value.style,
                          };
                          patch.color = null;
                          patch.style = "none";
                        } else if (!zero(width) && zero(value.width)) {
                          const previous = zeroSelections.current[selectionKey];
                          if (value.color === undefined)
                            patch.color =
                              typeof previous?.color === "string" ? previous.color : null;
                          if (value.style === "none")
                            patch.style =
                              typeof previous?.style === "string" ? previous.style : null;
                        }
                        updateEdge(name, patch);
                      }}
                    />
                  )}
                </div>
              </div>
            );
          })}
        </div>
      )}
      {controls.includes("borderRadius") && visible("borderRadius") && (
        <div class={`npe-border__radius ${corners ? "is-separated" : "is-unified"}`}>
          <div class="npe-border__label">
            <span>{__("Border.Corners")}</span>
            <Button
              size="small"
              label={corners ? __("Border.UnifiedCorners") : __("Border.IndividualCorners")}
              disabled={blocked("borderRadius")}
              aria-pressed={!corners}
              onClick={() => setCorners(!corners)}
            >
              <SpacingIcon name={corners ? "unlink" : "link"} />
            </Button>
          </div>
          {(corners ? BORDER_CORNERS : ["all"]).map((key) => (
            <div key={key}>
              <label
                class={corners ? undefined : "npe-sb-visually-hidden"}
                for={`${prefix}-radius-${key}`}
              >
                {cornerLabels[key]}
              </label>
              <LengthControl
                id={`${prefix}-radius-${key}`}
                label={cornerLabels[key]!}
                value={radiusValue(key)}
                disabled={blocked("borderRadius")}
                allowedUnits={UNITS}
                rangeDefault={0}
                pixelRangeMaximum={300}
                onChange={(value) => {
                  if (blocked("borderRadius")) return;
                  const next: Record<string, unknown> = Object.fromEntries(
                    Object.entries(radius).filter(
                      ([field]) =>
                        field !== "all" && !(BORDER_CORNERS as readonly string[]).includes(field),
                    ),
                  );
                  if (corners)
                    for (const corner of BORDER_CORNERS) {
                      const inherited = radius[corner] ?? radius.all;
                      if (inherited !== undefined) next[corner] = inherited;
                    }
                  next[key] = value;
                  for (const name of Object.keys(next)) if (next[name] === null) delete next[name];
                  onChange({ borderRadius: Object.keys(next).length ? next : null });
                }}
              />
            </div>
          ))}
        </div>
      )}
      {hasShadow && visible("shadow") && (
        <ShadowControl
          value={attrs.shadow}
          presets={shadows}
          disabled={blocked("shadow")}
          prefix={prefix}
          onChange={(shadow) => {
            if (!blocked("shadow")) onChange({ shadow }, true);
          }}
        />
      )}
    </section>
  );
}
