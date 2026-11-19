/** 浮层关闭按钮的显示模式；作者文字留在画布中编辑。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { Box } from "./supports";

export function NavigationOverlayClosePanel({
  node,
  sidebar,
  disabled,
  onChange,
}: {
  readonly node: Node;
  readonly sidebar: boolean;
  readonly disabled: boolean;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const locked = disabled || !!bindingsOf(node).displayMode;
  return (
    <Box title={__("Navigation.Settings")} sidebar={sidebar}>
      <fieldset style={{ border: 0, padding: 0, margin: 0 }} disabled={locked}>
        <ToggleGroupControl
          label={__("Navigation.OverlayCloseDisplay")}
          hideLabel={false}
          isBlock
          value={String(node.attrs.displayMode || "icon")}
          options={[
            { value: "icon", label: __("GalleryLink.Icon") },
            { value: "text", label: __("Elements.Text") },
            { value: "both", label: __("GalleryLink.Both") },
          ]}
          onChange={(displayMode) => {
            if (!locked && displayMode !== node.attrs.displayMode) onChange({ displayMode }, true);
          }}
        />
      </fieldset>
    </Box>
  );
}
