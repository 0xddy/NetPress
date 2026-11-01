/** 受限布局的项目对齐，与侧栏写入同一份 layout 属性。 */
import type { Node } from "prosemirror-model";
import { __ } from "@netpress/editor-sdk";
import { bindingsOf } from "../bindings/service";
import type { BlockDefinition } from "../schema/definitions";
import { layoutBindingBlocked, layoutPatch } from "../schema/layout";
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
  const layout = node.attrs.layout as Record<string, unknown> | null;
  if (!definition.supports?.layout || layout?.type !== "constrained") return null;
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
