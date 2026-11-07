import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { blockTarget } from "../../canvas/blocks";
import { nodeName } from "../../schema/schema";
import { useEditorState } from "../../ui/store";
import { Button } from "../components/Button";
import { DropdownMenu } from "../components/DropdownMenu";
import { useNavigationOverlays } from "../navigation-overlays";
import { useApp } from "../services";

/** 从选中的引用或顶栏列表进入共享组件；根模板仍留在当前编辑器。 */
export function TemplatePartsControl() {
  const app = useApp();
  const overlays = useNavigationOverlays(app);
  const state = useEditorState(app.store);
  const [loading, setLoading] = useState(false);
  const parts = app.data.region?.parts ?? [];
  const node = blockTarget(state)?.node;
  const selected = node?.type.name === nodeName("core/template-part")
    ? parts.find((part) => part.name === node.attrs.slug)
    : undefined;
  const disabled = loading || overlays.busy;
  const open = async (name: string) => {
    if (disabled) return;
    setLoading(true);
    try {
      await overlays.openPart(name);
    } catch (error) {
      app.notices.notify(error instanceof Error
        ? sprintf(__("Mount.CouldNotOpenTheEditor"), error.message)
        : __("Actions.SavingFailed"), undefined, "template-part-open");
    } finally {
      setLoading(false);
    }
  };
  return <>
    {selected && <Button
      class="npe-header__edit-template-part"
      size="compact"
      icon="edit"
      label={sprintf(__("Dashboard.Edit"), selected.label)}
      disabled={disabled}
      accessibleWhenDisabled
      onClick={() => void open(selected.name)}
    />}
    <DropdownMenu
      class="npe-header__template-parts"
      icon="layout"
      label={__("Navigation.TemplatePart")}
      toggleProps={{ disabled, accessibleWhenDisabled: true, busy: loading }}
      groups={[{ items: parts.map((part) => ({
        id: part.name,
        label: part.label,
        onSelect: () => void open(part.name),
      })) }]}
    />
  </>;
}
