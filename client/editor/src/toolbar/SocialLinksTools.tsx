/** 父容器添加服务；子图标可明确切换服务，网址保持原值。 */
import { __, SOCIAL_LINK_SERVICES } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { blockTarget, insertBlockWith, setBlockAttr } from "../canvas/blocks";
import { nodeName } from "../schema/schema";
import { bindingsOf } from "../bindings/service";
import { horizontalOptions } from "../inspector/layout/group-layout";
import { layoutPatch } from "../schema/layout";
import type { EditorStore } from "../ui/store";
import { ToolbarMenu } from "./ToolbarParts";
export function SocialLinksTools({
  store,
  node,
}: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const parent = node.type.name === nodeName("core/social-links");
  const view = store.canvas.view;
  const selected = () =>
    !view.isDestroyed && view.editable && blockTarget(view.state)?.node === node;
  const command = (name: string) =>
    parent
      ? insertBlockWith(
          store.canvas.codec,
          store.canvas.codec.definitions.get("core/social-link")!,
          { service: name },
          blockTarget(view.state)!.pos + node.nodeSize - 1,
        )
      : setBlockAttr("service", name);
  const allowed = (name: string) =>
    selected() && (parent || !bindingsOf(node).service) && command(name)(view.state);
  return (
    <>
      {parent && (
        <ToolbarMenu
          label={__("LayoutToolbar.ChangeItemsJustification")}
          icon={`justify-${node.attrs.layout?.justifyContent ?? "left"}`}
          disabled={!selected() || !!bindingsOf(node).layout}
          groups={[
            {
              items: horizontalOptions(node.attrs.layout?.orientation === "vertical").map(
                (item) => ({
                  id: item.value,
                  label: item.label,
                  icon: item.icon,
                  iconPosition: "leading" as const,
                  radio: true,
                  checked: (node.attrs.layout?.justifyContent ?? "left") === item.value,
                  onSelect: () => {
                    if (!selected() || bindingsOf(node).layout) return;
                    setBlockAttr(
                      "layout",
                      layoutPatch(node.attrs.layout, { justifyContent: item.value }),
                    )(view.state, (tr) => view.dispatch(closeHistory(tr)));
                    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
                  },
                }),
              ),
            },
          ]}
        />
      )}
      {!parent && (
        <ToolbarMenu
          label={__("SocialLinks.ChangeService")}
          icon={
            parent
              ? "plus"
              : (SOCIAL_LINK_SERVICES.find((item) => item.name === node.attrs.service)?.icon ??
                "social:chain")
          }
          disabled={!selected()}
          groups={[
            {
              items: SOCIAL_LINK_SERVICES.map((item) => ({
                id: item.name,
                label: __(item.titleKey),
                icon: item.icon,
                iconPosition: "leading" as const,
                disabled: !allowed(item.name),
                onSelect: () => {
                  if (!allowed(item.name)) return;
                  command(item.name)(view.state, (tr) => view.dispatch(closeHistory(tr)));
                  view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
                },
              })),
            },
          ]}
        />
      )}
    </>
  );
}
