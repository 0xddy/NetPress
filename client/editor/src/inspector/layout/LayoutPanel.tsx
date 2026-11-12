/** 普通流与受限布局面板；显隐不写属性，重置独立记录历史。 */
import { useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { DropdownMenu } from "../../app/components/DropdownMenu";
import { ToggleControl } from "../../app/sidebar/controls/controls";
import { bindingsOf } from "../../bindings/service";
import { effectiveLayout, layoutBindingBlocked, layoutPatch } from "../../schema/layout";
import type { LayoutPanelProps } from "./types";
import {
  directionLayout,
  groupChoices,
  groupLayout,
  groupMode,
  horizontalOptions,
  layoutRecord,
  verticalOptions,
} from "./group-layout";
import { GridLayoutPanel } from "./GridLayoutPanel";
import { UnitInput } from "./UnitInput";
import "../../tokens/wp-spacing.css";
import "../../tokens/wp-layout.css";
import "../spacing/spacing.css";
import "./layout.css";

const FIELDS = ["contentSize", "wideSize", "justifyContent"] as const;
type Field = (typeof FIELDS)[number];
const positions = ["left", "center", "right"] as const;

export function GroupLayoutVariations({
  definition,
  node,
  disabled,
  onChange,
}: Pick<LayoutPanelProps, "definition" | "node" | "disabled" | "onChange">) {
  const layout = effectiveLayout(definition, node.attrs);
  const selected = groupMode(layout);
  const locked = disabled || layoutBindingBlocked("layout", bindingsOf(node));
  const choices = groupChoices();
  const select = (value: typeof selected) => {
    if (!locked && value !== selected) onChange({ layout: groupLayout(layout, value) }, true);
  };
  return (
    <div
      class="npe-layout__variations"
      role="radiogroup"
      aria-label={__("GroupLayout.TransformVariation")}
      onKeyDown={(event) => {
        if (locked) return;
        const { key, currentTarget } = event;
        const buttons = [...currentTarget.querySelectorAll<HTMLButtonElement>("button")];
        const current = buttons.findIndex(button => button === event.target);
        if (current < 0) return;
        const rtl = getComputedStyle(currentTarget).direction === "rtl";
        const step = key === "ArrowRight" ? (rtl ? -1 : 1) : key === "ArrowLeft" ? (rtl ? 1 : -1)
          : key === "ArrowDown" ? 1 : key === "ArrowUp" ? -1 : 0;
        const next = key === "Home" ? 0 : key === "End" ? buttons.length - 1
          : step ? (current + step + buttons.length) % buttons.length : -1;
        if (next < 0) return;
        event.preventDefault();
        buttons[next]?.focus();
        const item = choices[next];
        if (item) select(item.value);
      }}
    >
      {choices.map(item => (
        <button type="button" key={item.value} role="radio"
          aria-label={selected === item.value ? item.label : sprintf(__("GroupLayout.TransformOption"), item.label)}
          aria-checked={selected === item.value} tabIndex={selected === item.value ? 0 : -1}
          disabled={locked} onClick={() => select(item.value)}>
          <WpIcon name={item.icon} />
        </button>
      ))}
    </div>
  );
}

export function LayoutPanel(props: LayoutPanelProps & { readonly showVariations?: boolean }) {
  if (!props.definition.supports?.layout || ["core/details", "core/accordion-item", "core/accordion-panel", "core/tabs"].includes(props.definition.name)) return null;
  const layout = props.definition.name === "core/tab-list" ? { ...layoutRecord(props.node.attrs.layout), type: "flex" } : effectiveLayout(props.definition, props.node.attrs) ?? {};
  // 普通流的设备间距由尺寸面板管理，内容宽度与对齐只作用于受限布局。
  if (props.responsive && !["flex", "grid", "constrained"].includes(String(layout.type))) return null;
  // 子面板读取同一呈现值；替身节点不进入文档或历史，编辑时仍由原 onChange 提交补丁。
  const resolvedProps = (props.definition.name === "core/tab-list" || props.node.attrs.layout == null) && Object.keys(layout).length
    ? { ...props, node: props.node.type.create({ ...props.node.attrs, layout }, props.node.content, props.node.marks) }
    : props;
  return (
    <>
      {props.showVariations !== false && props.definition.name === "core/group" && !props.responsive &&
        <GroupLayoutVariations {...resolvedProps} />}
      {layout.type === "grid" ? (
        <GridLayoutPanel key={`${props.prefix}-${props.node.attrs.id}-grid`} {...resolvedProps} />
      ) : layout.type === "flex" ? (
        <FlexSession key={`${props.prefix}-${props.node.attrs.id}-flex`} {...resolvedProps} />
      ) : (
        <LayoutSession
          key={`${props.prefix}-${props.definition.name}-${props.node.attrs.id}`}
          {...resolvedProps}
        />
      )}
    </>
  );
}

function LayoutSession({
  definition,
  disabled: readOnly = false,
  node,
  prefix,
  onChange,
  announce,
  responsive,
}: LayoutPanelProps) {
  const labels = {
    contentSize: __("LayoutPanel.ContentWidth"),
    wideSize: __("LayoutPanel.WideWidth"),
    justifyContent: __("Announce.Alignment"),
  };
  const positionLabels = [
    __("LayoutPanel.JustifyItemsLeft"),
    __("LayoutPanel.JustifyItemsCenter"),
    __("LayoutPanel.JustifyItemsRight"),
  ];
  const raw: unknown = node.attrs.layout;
  const layout: Record<string, unknown> =
    raw && typeof raw === "object" && !Array.isArray(raw) ? (raw as Record<string, unknown>) : {};
  const constrained = layout.type === "constrained";
  const disabled = readOnly || layoutBindingBlocked("layout", bindingsOf(node));
  const justification = definition.supports?.layoutJustification !== false;
  const [visibility, setVisibility] = useState<Partial<Record<Field, boolean>>>({});
  const fields = FIELDS.filter((field) => field !== "justifyContent" || justification);
  const visible = (field: Field) =>
    (field !== "justifyContent" || justification) && (visibility[field] ?? layout[field] != null);
  const patch = (value: Parameters<typeof layoutPatch>[1], separateHistory?: boolean) => {
    if (!disabled) onChange({ layout: layoutPatch(raw, value) }, separateHistory);
  };
  const toggle = (checked: boolean, separateHistory?: boolean) =>
    patch(
      {
        ...(!responsive ? { type: checked ? "constrained" : "default" } : {}),
        contentSize: null,
        wideSize: null,
        ...(justification ? { justifyContent: null } : {}),
      },
      separateHistory,
    );
  const changed = (!responsive && constrained) || fields.some((field) => layout[field] != null);
  return (
    <section class="npe-layout" aria-labelledby={`${prefix}-layout-heading`}>
      <div class="npe-layout__heading">
        <h2 id={`${prefix}-layout-heading`}>{__("LayoutPanel.Layout")}</h2>
        <DropdownMenu
          key={disabled ? "disabled" : "editable"}
          icon="more-vertical"
          label={__("LayoutPanel.LayoutOptions")}
          toggleProps={{ size: "small", disabled }}
          groups={[
            {
              label: __("LayoutPanel.Layout"),
              items: [
                ...(!responsive ? [{
                  id: "content",
                  label: __("LayoutPanel.UseContentWidth"),
                  ariaLabel: changed
                    ? __("LayoutPanel.ResetUseContentWidth")
                    : __("LayoutPanel.UseContentWidth"),
                  checked: changed ? undefined : true,
                  shortcut: changed ? __("ColorRow.Reset") : undefined,
                  disabled: disabled || !changed,
                  closeOnSelect: false,
                  onSelect: () => toggle(false, true),
                }] : []),
                ...fields.map((field) => ({
                  id: field,
                  label: labels[field],
                  ariaLabel: sprintf(
                    visible(field) ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"),
                    labels[field],
                  ),
                  checked: visible(field),
                  disabled,
                  closeOnSelect: false,
                  onSelect: () => {
                    if (disabled) return;
                    const show = !visible(field);
                    setVisibility((current) => ({ ...current, [field]: show }));
                    if (show) announce(sprintf(__("LayoutPanel.IsNowVisible"), labels[field]));
                    else patch({ [field]: null }, true);
                  },
                })),
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: disabled || (!changed && !fields.some(visible)),
                  closeOnSelect: false,
                  onSelect: () => {
                    toggle(false, true);
                    setVisibility({ contentSize: false, wideSize: false, justifyContent: false });
                    announce(__("LayoutPanel.AllOptionsReset"));
                  },
                },
              ],
            },
          ]}
        />
      </div>
      {!responsive && <ToggleControl
        label={__("LayoutPanel.InnerBlocksUseContentWidth")}
        checked={constrained}
        disabled={disabled}
        onChange={(checked) => toggle(checked)}
        help={
          constrained
            ? __("LayoutPanel.NestedBlocksUseContentWidthWithOptionsForFullAnd")
            : __("LayoutPanel.NestedBlocksWillFillTheWidthOfThisContainer")
        }
      />}
      {FIELDS.filter((field) => field !== "justifyContent" && visible(field)).map((field) => (
        <div key={field} class="npe-layout__field">
          <label for={`${prefix}-${field}`}>{labels[field]}</label>
          <UnitInput
            id={`${prefix}-${field}`}
            label={labels[field]}
            value={typeof layout[field] === "string" ? layout[field] : ""}
            icon={field === "contentSize" ? "stretch-full-width" : "stretch-wide"}
            disabled={disabled}
            onChange={(value) => patch({ [field]: value })}
          />
        </div>
      ))}
      {(visible("contentSize") || visible("wideSize")) && (
        <p class="npe-layout__width-help">
          {__("LayoutPanel.CustomizeTheWidthForAllElementsThatAreAssignedTo")}
        </p>
      )}
      {visible("justifyContent") && (
        <div class="npe-layout__field">
          <span id={`${prefix}-justify-label`}>{__("Announce.Alignment")}</span>
          <div
            class="npe-layout__justify"
            role="radiogroup"
            aria-labelledby={`${prefix}-justify-label`}
          >
            {positions.map((position, index) => (
              <button
                type="button"
                role="radio"
                aria-label={positionLabels[index]}
                aria-checked={(layout.justifyContent ?? "center") === position}
                tabIndex={(layout.justifyContent ?? "center") === position ? 0 : -1}
                disabled={disabled}
                onClick={() => patch({ justifyContent: position })}
                onKeyDown={(event) => {
                  const direction =
                    event.key === "ArrowRight" || event.key === "ArrowDown"
                      ? 1
                      : event.key === "ArrowLeft" || event.key === "ArrowUp"
                        ? -1
                        : 0;
                  if (!direction || disabled) return;
                  event.preventDefault();
                  const next = (index + direction + 3) % 3;
                  patch({ justifyContent: positions[next] });
                  (event.currentTarget.parentElement?.children[next] as HTMLButtonElement)?.focus();
                }}
              >
                <WpIcon name={`justify-${position}`} />
              </button>
            ))}
          </div>
        </div>
      )}
    </section>
  );
}

/** flex 可选字段的显隐状态不写入文档；隐藏和重置单独进入撤销历史。 */
function FlexSession({
  definition,
  disabled: readOnly = false,
  node,
  prefix,
  onChange,
  announce,
}: LayoutPanelProps) {
  const layout = layoutRecord(node.attrs.layout);
  const navigation = definition.name === "core/navigation";
  const vertical = definition.name !== "core/tab-list" && layout.orientation === "vertical";
  const directed = (column: boolean) => {
    const next = directionLayout(layout, column) ?? {};
    if (
      definition.supports?.layoutJustification === false &&
      Object.hasOwn(layout, "justifyContent")
    )
      next.justifyContent = layout.justifyContent;
    return next;
  };
  const disabled = readOnly || layoutBindingBlocked("layout", bindingsOf(node));
  const justification = definition.supports?.layoutJustification !== false;
  const justificationLabel = navigation || definition.name === "core/query-pagination"
    ? __("LayoutPanel.Justification") : __("Announce.Alignment");
  const [visibility, setVisibility] = useState<Partial<Record<string, boolean>>>({});
  const fields = [
    { name: "justifyContent", label: justificationLabel, initial: true },
    { name: "orientation", label: __("GroupLayout.Orientation"), initial: true },
    {
      name: "verticalAlignment",
      label: __("GroupLayout.Alignment"),
      initial: layout.verticalAlignment != null,
    },
    { name: "flexWrap", label: __("GroupLayout.Wrap"), initial: layout.flexWrap === (navigation ? "nowrap" : "wrap") },
  ].filter((field) => (field.name !== "justifyContent" || justification) &&
    (definition.name !== "core/tab-list" || field.name === "justifyContent") &&
    (!navigation || field.name !== "verticalAlignment"));
  const visible = (name: string) =>
    (name !== "justifyContent" || justification) &&
    (definition.name !== "core/tab-list" || name === "justifyContent") &&
    (!navigation || name !== "verticalAlignment") &&
    (visibility[name] ?? fields.find((field) => field.name === name)?.initial);
  const layoutChanged = (name: string) => name === "orientation"
    ? vertical
    : (layout.justifyContent ?? "left") !== "left";
  const patch = (value: Parameters<typeof layoutPatch>[1], separate = false) => {
    if (!disabled) onChange({ layout: layoutPatch(layout, value) }, separate);
  };
  const radios = (
    label: string,
    name: "justifyContent" | "verticalAlignment",
    options: ReturnType<typeof horizontalOptions>,
    fallback: string,
  ) => (
    <div class="npe-layout__field">
      <span id={`${prefix}-${name}-label`}>{label}</span>
      <div
        class={`npe-layout__justify ${name === "verticalAlignment" ? "npe-layout__vertical" : ""}`}
        role="radiogroup"
        aria-labelledby={`${prefix}-${name}-label`}
      >
        {options.map((item, index) => (
          <button
            type="button"
            role="radio"
            aria-label={item.label}
            aria-checked={(layout[name] ?? fallback) === item.value}
            tabIndex={(layout[name] ?? fallback) === item.value ? 0 : -1}
            disabled={disabled}
            onClick={() => patch({ [name]: item.value === fallback ? null : item.value })}
            onKeyDown={(event) => {
              const step = ["ArrowRight", "ArrowDown"].includes(event.key)
                ? 1
                : ["ArrowLeft", "ArrowUp"].includes(event.key)
                  ? -1
                  : 0;
              if (!step || disabled) return;
              event.preventDefault();
              const next = (index + step + options.length) % options.length;
              patch({ [name]: options[next]!.value === fallback ? null : options[next]!.value });
              (event.currentTarget.parentElement?.children[next] as HTMLButtonElement)?.focus();
            }}
          >
            <WpIcon name={item.icon} />
          </button>
        ))}
      </div>
    </div>
  );
  return (
    <section class="npe-layout" aria-labelledby={`${prefix}-layout-heading`}>
      <div class="npe-layout__heading">
        <h2 id={`${prefix}-layout-heading`}>{__("LayoutPanel.Layout")}</h2>
        <DropdownMenu
          key={disabled ? "disabled" : "editable"}
          icon="more-vertical"
          label={__("LayoutPanel.LayoutOptions")}
          toggleProps={{ size: "small", disabled }}
          groups={[
            {
              label: __("LayoutPanel.Layout"),
              items: fields.map((field) => {
                const fixed = navigation && field.name !== "flexWrap";
                const changed = fixed && layoutChanged(field.name);
                const action = fixed ? __("DimensionsPanel.Reset") :
                  visible(field.name) ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show");
                return {
                  id: field.name,
                  label: field.label,
                  ariaLabel: changed || !fixed ? sprintf(action, field.label) : undefined,
                  checked: changed ? undefined : visible(field.name),
                  shortcut: changed ? __("Common.Reset") : undefined,
                  disabled: disabled || (fixed && !changed),
                  accessibleWhenDisabled: fixed,
                  closeOnSelect: false,
                  onSelect: () => {
                    if (disabled) return;
                    if (fixed) {
                      if (field.name === "orientation") onChange({ layout: directed(false) }, true);
                      else patch({ justifyContent: null }, true);
                      return;
                    }
                    const show = !visible(field.name);
                    setVisibility((current) => ({ ...current, [field.name]: show }));
                    if (show) announce(sprintf(__("LayoutPanel.IsNowVisible"), field.label));
                    else if (field.name === "orientation") onChange({ layout: directed(false) }, true);
                    else patch({ [field.name]: field.name === "flexWrap" && !navigation ? "nowrap" : null }, true);
                  },
                };
              }),
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: disabled || (navigation && !layoutChanged("orientation") &&
                    !layoutChanged("justifyContent") && !visible("flexWrap")),
                  accessibleWhenDisabled: navigation,
                  closeOnSelect: false,
                  onSelect: () => {
                    if (disabled) return;
                    const reset = definition.name === "core/tab-list"
                      ? { justifyContent: null }
                      : navigation
                        ? { justifyContent: null, flexWrap: null, orientation: null }
                        : {
                          ...(justification ? { justifyContent: null } : {}),
                          verticalAlignment: null,
                          flexWrap: vertical ? null : "nowrap",
                          orientation: vertical ? "vertical" : null,
                        };
                    onChange({ layout: layoutPatch(layout, reset) }, true);
                    setVisibility({});
                    announce(__("LayoutPanel.AllOptionsReset"));
                  },
                },
              ],
            },
          ]}
        />
      </div>
      <div class="npe-layout__axes">
        {visible("justifyContent") &&
          radios(justificationLabel, "justifyContent", horizontalOptions(vertical), "left")}
        {visible("orientation") && (
          <div class="npe-layout__field">
            <span id={`${prefix}-orientation-label`}>{__("GroupLayout.Orientation")}</span>
            <div
              class="npe-layout__justify"
              role="radiogroup"
              aria-labelledby={`${prefix}-orientation-label`}
            >
              {[false, true].map((column) => (
                <button
                  type="button"
                  role="radio"
                  aria-label={column ? __("GroupLayout.Vertical") : __("GroupLayout.Horizontal")}
                  aria-checked={vertical === column}
                  tabIndex={vertical === column ? 0 : -1}
                  disabled={disabled}
                  onClick={() => {
                    if (!disabled && vertical !== column)
                      onChange({ layout: directed(column) }, true);
                  }}
                  onKeyDown={(event) => {
                    if (
                      !disabled &&
                      ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)
                    ) {
                      event.preventDefault();
                      onChange({ layout: directed(!column) }, true);
                      (
                        event.currentTarget.parentElement?.children[
                          column ? 0 : 1
                        ] as HTMLButtonElement
                      )?.focus();
                    }
                  }}
                >
                  <WpIcon name={column ? "arrow-down" : "arrow-right"} />
                </button>
              ))}
            </div>
          </div>
        )}
      </div>
      {visible("verticalAlignment") &&
        radios(
          __("GroupLayout.Alignment"),
          "verticalAlignment",
          verticalOptions(vertical),
          vertical ? "top" : "center",
        )}
      {visible("flexWrap") && (
        <ToggleControl
          label={__("GroupLayout.AllowWrap")}
          checked={layout.flexWrap !== "nowrap"}
          disabled={disabled}
          onChange={(checked) => {
            if (navigation) setVisibility((current) => ({ ...current, flexWrap: true }));
            patch({ flexWrap: checked ? "wrap" : "nowrap" });
          }}
        />
      )}
    </section>
  );
}
