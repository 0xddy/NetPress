/** 群组变体和布局轴的界面契约；不改变节点类型、子节点或插件属性。 */
import { __ } from "@netpress/editor-sdk";
import { layoutPatch } from "../../schema/layout";

export type GroupLayout = "group" | "row" | "stack" | "grid";
export function layoutRecord(raw: unknown): Record<string, unknown> {
  return raw && typeof raw === "object" && !Array.isArray(raw)
    ? (raw as Record<string, unknown>)
    : {};
}
export function groupMode(raw: unknown): GroupLayout {
  const layout = layoutRecord(raw);
  if (layout.type === "grid") return "grid";
  return layout.type !== "flex" ? "group" : layout.orientation === "vertical" ? "stack" : "row";
}
export function groupChoices(context?: "multiSelection") {
  return [
    { value: "group" as const, label: __("GroupLayout.Group"), icon: "group", description: __("Common.GatherBlocksInALayoutContainer") },
    {
      value: "row" as const,
      label: context === "multiSelection" ? __("GroupLayout.WrapAsRow") : __("GroupLayout.Row"),
      icon: "row",
      description: __("GroupLayout.RowDescription"),
    },
    { value: "stack" as const, label: __("GroupLayout.Stack"), icon: "stack", description: __("GroupLayout.StackDescription") },
    { value: "grid" as const, label: __("GroupLayout.Grid"), icon: "grid", description: __("GroupLayout.GridDescription") },
  ];
}
export function directionLayout(raw: unknown, vertical: boolean) {
  const layout = layoutRecord(raw);
  return layoutPatch(layout, {
    orientation: vertical ? "vertical" : "horizontal",
    ...(layout.justifyContent === (vertical ? "space-between" : "stretch")
      ? { justifyContent: "left" }
      : {}),
    ...(layout.verticalAlignment === (vertical ? "stretch" : "space-between")
      ? { verticalAlignment: vertical ? "top" : "center" }
      : {}),
  });
}
export function groupLayout(raw: unknown, mode: GroupLayout) {
  const current = layoutRecord(raw);
  // 真实变体转换会丢弃网格专属配置；再次转回使用新网格默认值。
  const layout = layoutRecord(
    current.type === "grid" && mode === "grid"
      ? current
      : layoutPatch(current, {
          columnCount: null,
          rowCount: null,
          minimumColumnWidth: null,
          autoFit: null,
          isManualPlacement: null,
        }),
  );
  if (mode === "grid")
    return layoutPatch(layout, {
      type: "grid",
      contentSize: null,
      wideSize: null,
      justifyContent: null,
      orientation: null,
      verticalAlignment: null,
      flexWrap: null,
    });
  if (mode === "group")
    return layoutPatch(layout, {
      type: "constrained",
      orientation: null,
      verticalAlignment: null,
      flexWrap: null,
      ...(["space-between", "stretch"].includes(String(layout.justifyContent))
        ? { justifyContent: null }
        : {}),
    });
  const flex = layoutPatch(layout, { type: "flex", contentSize: null, wideSize: null });
  if (layout.type === "flex") return directionLayout(flex, mode === "stack");
  return layoutPatch(flex, {
    orientation: mode === "stack" ? "vertical" : null,
    flexWrap: mode === "row" ? "nowrap" : null,
  });
}
export function horizontalOptions(vertical: boolean) {
  return [
    { value: "left", label: __("LayoutPanel.JustifyItemsLeft"), icon: "justify-left" },
    { value: "center", label: __("LayoutPanel.JustifyItemsCenter"), icon: "justify-center" },
    { value: "right", label: __("LayoutPanel.JustifyItemsRight"), icon: "justify-right" },
    {
      value: vertical ? "stretch" : "space-between",
      label: vertical ? __("GroupLayout.StretchItems") : __("ButtonGroupLayout.SpaceBetween"),
      icon: "justify-space-between",
    },
  ];
}
export function verticalOptions(vertical: boolean) {
  return [
    { value: "top", label: __("ButtonGroupLayout.Top"), icon: "justify-left" },
    { value: "center", label: __("ButtonGroupLayout.Center"), icon: "justify-center" },
    { value: "bottom", label: __("ButtonGroupLayout.Bottom"), icon: "justify-right" },
    {
      value: vertical ? "space-between" : "stretch",
      label: vertical ? __("ButtonGroupLayout.SpaceBetween") : __("ButtonGroupLayout.Stretch"),
      icon: "justify-space-between",
    },
  ];
}
