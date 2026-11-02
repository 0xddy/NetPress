/** 按钮组的 flex 布局入口可由组及其子按钮共享，修改始终落在父组。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node as PmNode } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import type { BlockTarget } from "../canvas/blocks";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToolbarMenu } from "./ToolbarParts";

function buttonsGroup(store: EditorStore, target: BlockTarget): PmNode | null {
  const doc = store.state.doc;
  const id: unknown = target.node.attrs.id;
  const found = typeof id === "string" ? findById(doc, id) : null;
  if (!found) return null;
  if (found.node.type.name === nodeName("core/buttons")) return found.node;
  if (found.node.type.name !== nodeName("core/button")) return null;
  const parent = doc.resolve(found.pos).parent;
  return parent.type.name === nodeName("core/buttons") ? parent : null;
}

/** 不把插件布局或非法历史结构改成编辑器推测的 flex。 */
function flexLayout(value: unknown): Record<string, unknown> | null {
  if (value == null) return {};
  if (typeof value !== "object" || Array.isArray(value)) return null;
  const layout = value as Record<string, unknown>;
  return layout.type == null || layout.type === "flex" ? layout : null;
}

/** 宽度提示使用编辑画布实际使用的内容与宽幅令牌。 */
export function canvasWidthHint(store: EditorStore, width: "none" | "wide"): string | undefined {
  const style = store.canvas.view.dom.ownerDocument.defaultView?.getComputedStyle(
    store.canvas.view.dom,
  );
  const value = style
    ?.getPropertyValue(
      width === "wide" ? "--npa-wp-canvas-wide-width" : "--npa-wp-canvas-content-width",
    )
    .trim();
  return value && /^(?:\d+(?:\.\d+)?|\.\d+)(?:px|rem|em|vw|%)$/.test(value)
    ? sprintf(__("ButtonGroupLayout.MaximumWidth"), value)
    : undefined;
}

/** 宽度菜单共用文案、图标与画布宽度提示。 */
export function canvasWidthOptions(store: EditorStore) {
  return [
    {
      value: "none",
      label: __("ButtonGroupLayout.None"),
      icon: "align-none",
      info: canvasWidthHint(store, "none"),
    },
    {
      value: "wide",
      label: __("LayoutPanel.WideWidth"),
      icon: "stretch-wide",
      info: canvasWidthHint(store, "wide"),
    },
    {
      value: "full",
      label: __("ButtonGroupLayout.FullWidth"),
      icon: "stretch-full-width",
      info: undefined,
    },
  ];
}

export function ButtonGroupLayout({
  store,
  target,
  run,
}: {
  readonly store: EditorStore;
  readonly target: BlockTarget;
  readonly run: (command: Command, said?: string) => void;
}) {
  const group = buttonsGroup(store, target);
  if (!group || typeof group.attrs.id !== "string") return null;
  const groupId = group.attrs.id;
  const layout = flexLayout(group.attrs.layout);
  const bindings = bindingsOf(group);
  const width =
    group.attrs.align === "wide" || group.attrs.align === "full" ? group.attrs.align : "none";
  const justify = String(layout?.justifyContent ?? "left");
  const vertical = String(layout?.verticalAlignment ?? "center");
  const close = () => store.canvas.view.focus();
  // AttrStep 没有内容映射，子按钮的光标/文字选区与正文均保持原样。
  const update =
    (name: "align" | "justifyContent" | "verticalAlignment", value: string): Command =>
    (state, dispatch) => {
      const found = findById(state.doc, groupId);
      if (!found || found.node.type !== group.type) return false;
      const attribute = name === "align" ? "align" : "layout";
      if (Object.hasOwn(bindingsOf(found.node), attribute)) return false;
      let next: unknown = value === "none" ? null : value;
      if (attribute === "layout") {
        const current = flexLayout(found.node.attrs.layout);
        if (!current) return false;
        const merged = { ...current, type: "flex" } as Record<string, unknown>;
        if (
          (name === "justifyContent" && value === "left") ||
          (name === "verticalAlignment" && value === "center")
        )
          delete merged[name];
        else merged[name] = value;
        next = merged;
      }
      if (dispatch) dispatch(closeHistory(state.tr).setNodeAttribute(found.pos, attribute, next));
      return true;
    };
  const widths = canvasWidthOptions(store);
  const justifications = [
    { value: "left", label: __("LayoutPanel.JustifyItemsLeft") },
    { value: "center", label: __("LayoutPanel.JustifyItemsCenter") },
    { value: "right", label: __("LayoutPanel.JustifyItemsRight") },
    { value: "space-between", label: __("ButtonGroupLayout.SpaceBetween") },
  ];
  const verticals = [
    { value: "top", label: __("ButtonGroupLayout.Top") },
    { value: "center", label: __("ButtonGroupLayout.Center") },
    { value: "bottom", label: __("ButtonGroupLayout.Bottom") },
    { value: "stretch", label: __("ButtonGroupLayout.Stretch") },
  ];
  return (
    <>
      <ToolbarMenu
        label={__("Announce.Alignment")}
        icon={widths.find((item) => item.value === width)!.icon}
        disabled={Object.hasOwn(bindings, "align")}
        onClose={close}
        groups={[
          {
            items: widths.map((item) => ({
              id: item.value,
              label: item.label,
              info: item.info,
              icon: item.icon,
              iconPosition: "leading",
              radio: true,
              checked: width === item.value,
              onSelect: () => run(update("align", item.value)),
            })),
          },
        ]}
      />
      <ToolbarMenu
        label={__("LayoutToolbar.ChangeItemsJustification")}
        icon={`justify-${justifications.some((item) => item.value === justify) ? justify : "left"}`}
        disabled={!layout || Object.hasOwn(bindings, "layout")}
        onClose={close}
        groups={[
          {
            items: justifications.map((item) => ({
              id: item.value,
              label: item.label,
              icon: `justify-${item.value}`,
              iconPosition: "leading",
              onSelect: () => run(update("justifyContent", item.value)),
            })),
          },
        ]}
      />
      <ToolbarMenu
        label={__("ButtonGroupLayout.ChangeVertical")}
        icon="position-center"
        disabled={!layout || Object.hasOwn(bindings, "layout")}
        onClose={close}
        groups={[
          {
            items: verticals.map((item) => ({
              id: item.value,
              label: item.label,
              radio: true,
              checked: vertical === item.value,
              onSelect: () => run(update("verticalAlignment", item.value)),
            })),
          },
        ]}
      />
    </>
  );
}
