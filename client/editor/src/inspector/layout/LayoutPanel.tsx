/** 普通流与受限布局面板；显隐不写属性，重置独立记录历史。 */
import { useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { DropdownMenu } from "../../app/components/DropdownMenu";
import { ToggleControl } from "../../app/sidebar/controls/controls";
import { bindingsOf } from "../../bindings/service";
import { layoutBindingBlocked, layoutPatch } from "../../schema/layout";
import type { LayoutPanelProps } from "./types";
import { UnitInput } from "./UnitInput";
import "../../tokens/wp-spacing.css";
import "../../tokens/wp-layout.css";
import "../spacing/spacing.css";
import "./layout.css";

const FIELDS = ["contentSize", "wideSize", "justifyContent"] as const;
type Field = (typeof FIELDS)[number];
const positions = ["left", "center", "right"] as const;

export function LayoutPanel(props: LayoutPanelProps) {
  if (!props.definition.supports?.layout) return null;
  return (
    <LayoutSession
      key={`${props.prefix}-${props.definition.name}-${props.node.attrs.id}`}
      {...props}
    />
  );
}

function LayoutSession({ node, prefix, onChange, announce }: LayoutPanelProps) {
  const labels = { contentSize: __("内容宽度"), wideSize: __("宽幅"), justifyContent: __("对齐") };
  const positionLabels = [__("左对齐项"), __("居中对齐项"), __("右对齐项")];
  const raw: unknown = node.attrs.layout;
  const layout: Record<string, unknown> =
    raw && typeof raw === "object" && !Array.isArray(raw) ? (raw as Record<string, unknown>) : {};
  const constrained = layout.type === "constrained";
  const disabled = layoutBindingBlocked("layout", bindingsOf(node));
  const [visibility, setVisibility] = useState<Partial<Record<Field, boolean>>>({});
  const visible = (field: Field) => visibility[field] ?? layout[field] != null;
  const patch = (value: Parameters<typeof layoutPatch>[1], separateHistory?: boolean) => {
    if (!disabled) onChange({ layout: layoutPatch(raw, value) }, separateHistory);
  };
  const toggle = (checked: boolean, separateHistory?: boolean) =>
    patch(
      {
        type: checked ? "constrained" : "default",
        contentSize: null,
        wideSize: null,
        justifyContent: null,
      },
      separateHistory,
    );
  const changed = constrained || FIELDS.some((field) => layout[field] != null);
  return (
    <section class="npe-layout" aria-labelledby={`${prefix}-layout-heading`}>
      <div class="npe-layout__heading">
        <h2 id={`${prefix}-layout-heading`}>{__("布局")}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("布局 选项")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: __("布局"),
              items: [
                {
                  id: "content",
                  label: __("使用内容宽度"),
                  ariaLabel: changed ? __("重置 使用内容宽度") : __("使用内容宽度"),
                  checked: changed ? undefined : true,
                  shortcut: changed ? __("重置") : undefined,
                  disabled: disabled || !changed,
                  closeOnSelect: false,
                  onSelect: () => toggle(false, true),
                },
                ...FIELDS.map((field) => ({
                  id: field,
                  label: labels[field],
                  ariaLabel: sprintf(
                    visible(field) ? __("隐藏并重置 {0}") : __("显示 {0}"),
                    labels[field],
                  ),
                  checked: visible(field),
                  disabled,
                  closeOnSelect: false,
                  onSelect: () => {
                    if (disabled) return;
                    const show = !visible(field);
                    setVisibility((current) => ({ ...current, [field]: show }));
                    if (show) announce(sprintf(__("{0} 现已可见"), labels[field]));
                    else patch({ [field]: null }, true);
                  },
                })),
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("重置全部"),
                  disabled: disabled || (!changed && !FIELDS.some(visible)),
                  closeOnSelect: false,
                  onSelect: () => {
                    toggle(false, true);
                    setVisibility({ contentSize: false, wideSize: false, justifyContent: false });
                    announce(__("全部选项已重置"));
                  },
                },
              ],
            },
          ]}
        />
      </div>
      <ToggleControl
        label={__("内部区块使用内容宽度")}
        checked={constrained}
        disabled={disabled}
        onChange={(checked) => toggle(checked)}
        help={
          constrained
            ? __("嵌套区块使用内容宽度包含全幅和宽幅的选项。")
            : __("嵌套区块将填充此容器的宽度。")
        }
      />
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
        <p class="npe-layout__width-help">{__("自定义所有被分配到中间或宽列的元素的宽度。")}</p>
      )}
      {visible("justifyContent") && (
        <div class="npe-layout__field">
          <span id={`${prefix}-justify-label`}>{__("对齐")}</span>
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
