/** 受限布局的项目对齐，与侧栏写入同一份 layout 属性。 */
import type { Node } from "prosemirror-model";
import { __ } from "@netpress/editor-sdk";
import { bindingsOf } from "../bindings/service";
import type { BlockDefinition } from "../schema/definitions";
import { effectiveLayout, layoutBindingBlocked, layoutPatch } from "../schema/layout";
import { horizontalOptions, verticalOptions } from "../inspector/layout/group-layout";
import { ToolbarMenu } from "./ToolbarParts";

export function LayoutToolbar({
  definition,
  node,
  onChange,
  onClose,
}: {
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly onChange: (value: unknown) => void;
  readonly onClose: () => void;
}) {
  const layout = definition.name === "core/tab-list" ? { ...effectiveLayout(definition, node.attrs), type: "flex" } : effectiveLayout(definition, node.attrs);
  if (
    !definition.supports?.layout ||
    ["core/details", "core/accordion-item", "core/accordion-panel", "core/tabs"].includes(definition.name) ||
    !layout ||
    !["constrained", "flex"].includes(String(layout.type))
  )
    return null;
  if (layout.type === "flex") {
    const navigation = definition.name === "core/navigation";
    const vertical = definition.name !== "core/tab-list" && layout.orientation === "vertical";
    const disabled = layoutBindingBlocked("layout", bindingsOf(node));
    const menus = [
      {
        name: "justifyContent" as const,
        label: __("LayoutToolbar.ChangeItemsJustification"),
        options: horizontalOptions(vertical),
        fallback: "left",
      },
      {
        name: "verticalAlignment" as const,
        label: __("ButtonGroupLayout.ChangeVertical"),
        options: verticalOptions(vertical),
        fallback: vertical ? "top" : "center",
      },
    ].filter(menu => (!navigation && definition.name !== "core/tab-list") || menu.name === "justifyContent");
    return (
      <>
        {menus.map((menu) => {
          const current = String(layout[menu.name] ?? menu.fallback);
          return (
            <ToolbarMenu
              key={menu.name}
              class={menu.name === "verticalAlignment" ? "npe-layout-toolbar--vertical" : undefined}
              popoverClass={
                menu.name === "verticalAlignment" ? "npe-layout-toolbar--vertical-menu" : undefined
              }
              label={menu.label}
              icon={
                menu.options.find((item) => item.value === current)?.icon ?? menu.options[0]!.icon
              }
              disabled={disabled}
              onClose={onClose}
              returnFocusToButton={navigation}
              groups={[
                {
                  items: menu.options.map((item) => ({
                    id: item.value,
                    label: item.label,
                    icon: item.icon,
                    iconPosition: "leading",
                    radio: true,
                    checked: current === item.value,
                    onSelect: () => {
                      if (!disabled)
                        onChange(
                          layoutPatch(layout, {
                            [menu.name]: item.value === (navigation ? current : menu.fallback) ? null : item.value,
                          }),
                        );
                    },
                  })),
                },
              ]}
            />
          );
        })}
      </>
    );
  }
  const current =
    layout.justifyContent === "left" || layout.justifyContent === "right"
      ? layout.justifyContent
      : "center";
  const labels = {
    left: __("LayoutPanel.JustifyItemsLeft"),
    center: __("LayoutPanel.JustifyItemsCenter"),
    right: __("LayoutPanel.JustifyItemsRight"),
  };
  return (
    <ToolbarMenu
      label={__("LayoutToolbar.ChangeItemsJustification")}
      icon={`justify-${current}`}
      disabled={layoutBindingBlocked("layout", bindingsOf(node))}
      onClose={onClose}
      groups={[
        {
          items: (["left", "center", "right"] as const).map((value) => ({
            id: value,
            label: labels[value],
            icon: `justify-${value}`,
            iconPosition: "leading",
            onSelect: () => onChange(layoutPatch(layout, { justifyContent: value })),
          })),
        },
      ]}
    />
  );
}
