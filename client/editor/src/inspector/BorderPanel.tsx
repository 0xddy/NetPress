/** 文字区块的边框与圆角；显示模式只改本地状态，用户修改数值后才生成属性补丁。 */
import { useRef, useState } from "preact/hooks";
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
  onChange,
}: {
  id: string;
  value: Record<string, unknown>;
  palette: ThemePalette;
  disabled: boolean;
  onChange: (patch: Record<string, string | null>) => void;
}) {
  const anchor = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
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
        aria-label={sprintf(
          __("Border.ColorStylePicker"),
          color ?? __("ColorControl.None"),
          style || __("Common.Default"),
        )}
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
          label={__("Border.ColorStyle")}
          trapFocus
          onClose={() => setOpen(false)}
        >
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
          <Button
            class="npe-border__reset"
            variant="tertiary"
            disabled={!color && !style}
            onClick={() => onChange({ color: null, style: null })}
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
  onChange,
}: {
  definition: BlockDefinition;
  node: Node;
  palette: ThemePalette;
  prefix: string;
  onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const names = borderAttributes(definition);
  const attrs = node.attrs;
  const bindings = bindingsOf(node);
  const defaultVisible = definition.name === "core/quote" || definition.name === "core/button";
  const [visibility, setVisibility] = useState<Record<string, boolean>>({});
  const [separate, setSeparate] = useState(() =>
    EDGES.slice(1).some((name) => Object.keys(borderRecord(attrs[name])).length > 0),
  );
  const [corners, setCorners] = useState(() =>
    BORDER_CORNERS.some((name) => name in borderRecord(attrs.borderRadius)),
  );
  if (!names.length) return null;
  const visible = (id: string) =>
    defaultVisible ||
    (visibility[id] ??
      (id === "border" ? EDGES.some((name) => !!attrs[name]) : !!attrs.borderRadius));
  const blocked = (name: string) => borderBindingBlocked(name, bindings);
  const reset = (fields: readonly string[]) => {
    const patch = Object.fromEntries(
      fields.filter((name) => !blocked(name)).map((name) => [name, null]),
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
      changes.border = updated(edgeValue(name));
      for (const key of EDGES.slice(1)) {
        const unknown = Object.fromEntries(
          Object.entries(borderRecord(attrs[key])).filter(
            ([field]) => !["width", "style", "color"].includes(field),
          ),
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
        <h2 id={`${prefix}-border-heading`}>{__("Border.Title")}</h2>
        <DropdownMenu
          toggleProps={{ size: "small" }}
          icon={!visible("border") && !visible("borderRadius") ? "plus" : "more-vertical"}
          label={__("Border.Options")}
          groups={[
            {
              items: ["border", "borderRadius"].map((id) => ({
                id,
                label: id === "border" ? __("Border.Title") : __("Border.Corners"),
                checked:
                  defaultVisible &&
                  (id === "border" ? EDGES : ["borderRadius"]).some((name) => attrs[name])
                    ? undefined
                    : visible(id),
                disabled:
                  defaultVisible &&
                  !(id === "border" ? EDGES : ["borderRadius"]).some(
                    (name) => attrs[name] && !blocked(name),
                  ),
                closeOnSelect: false,
                onSelect: () => {
                  if (defaultVisible) {
                    reset(id === "border" ? EDGES : ["borderRadius"]);
                    return;
                  }
                  setVisibility({ ...visibility, [id]: !visible(id) });
                  if (visible(id)) reset(id === "border" ? EDGES : ["borderRadius"]);
                },
              })),
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: !names.some((name) => attrs[name] && !blocked(name)),
                  onSelect: () => reset(names),
                },
              ],
            },
          ]}
        />
      </div>
      {visible("border") && (
        <div class={`npe-border__edges ${separate ? "is-separated" : "is-unified"}`}>
          <div class="npe-border__label">
            <span class={separate ? undefined : "npe-sb-visually-hidden"}>
              {__("Border.Width")}
            </span>
            <Button
              size="small"
              label={separate ? __("DimensionsPanel.LinkSides") : __("DimensionsPanel.UnlinkSides")}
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
                <div class="npe-border__width">
                  <EdgeColor
                    id={`${prefix}-${name}`}
                    value={value}
                    palette={palette}
                    disabled={disabled}
                    onChange={(patch) => updateEdge(name, patch)}
                  />
                  <LengthControl
                    id={`${prefix}-${name}`}
                    label={separate ? edgeLabels[name]! : __("Border.Width")}
                    value={isBorderLength(value.width) ? value.width : ""}
                    disabled={disabled}
                    allowedUnits={UNITS}
                    rangeDefault={0}
                    onChange={(width) => updateEdge(name, { width })}
                  />
                </div>
              </div>
            );
          })}
        </div>
      )}
      {visible("borderRadius") && (
        <div class={`npe-border__radius ${corners ? "is-separated" : "is-unified"}`}>
          <div class="npe-border__label">
            <span>{__("Border.Corners")}</span>
            <Button
              size="small"
              label={corners ? __("Border.UnifiedCorners") : __("Border.IndividualCorners")}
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
    </section>
  );
}
