import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { ToggleControl } from "../app/sidebar/controls/controls";
import { blockTarget, setBlockAttrs, type BlockTarget } from "../canvas/blocks";
import { EMBED_STATE_EVENT } from "../canvas/views/types";
import type { EditorStore } from "../ui/store";
import "./FiniteSettingsPanel.css";

/** 就绪视频的媒体设置。响应式偏好与嵌入地址分开保存。 */
export function EmbedSettingsPanel({ store, target, onChange }: {
  readonly store: EditorStore;
  readonly target: BlockTarget;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const { view, events } = store.canvas;
  const { node, pos } = target;
  const id = node.attrs.id;
  const [ready, setReady] = useState(false);
  useLayoutEffect(() => {
    const sync = () => setReady(canResize(view.nodeDOM(pos)));
    sync();
    events.addEventListener(EMBED_STATE_EVENT, sync);
    return () => events.removeEventListener(EMBED_STATE_EVENT, sync);
  }, [events, view, pos, id]);
  if (!ready) return null;

  const title = __("Embed.MediaSettings");
  const checked = node.attrs.allowResponsive !== false;
  const disabled = !setBlockAttrs({ allowResponsive: checked })(view.state, undefined, view);
  const change = (allowResponsive: boolean) => {
    const selected = blockTarget(view.state);
    if (disabled || !selected || selected.node.attrs.id !== id || !canResize(view.nodeDOM(selected.pos))) return;
    if ((selected.node.attrs.allowResponsive !== false) === allowResponsive) return;
    onChange({ allowResponsive }, true);
  };
  const reset = () => change(true);

  return (
    <section class="npe-finite-settings" aria-label={title}>
      <div class="npe-finite-settings__heading">
        <h2>{title}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={sprintf(__("QueryPanel.Options"), title)}
          toggleProps={{ size: "small" }}
          groups={[
            {
              items: [{
                id: "allowResponsive",
                label: title,
                checked: checked ? true : undefined,
                shortcut: checked ? undefined : __("Common.Reset"),
                disabled: checked || disabled,
                accessibleWhenDisabled: true,
                onSelect: reset,
              }],
            },
            {
              items: [{
                id: "reset-all",
                label: __("GallerySettings.ResetAll"),
                disabled: checked || disabled,
                onSelect: reset,
              }],
            },
          ]}
        />
      </div>
      <ToggleControl
        label={__("Embed.ResizeForSmallDevices")}
        checked={checked}
        help={checked ? __("Embed.ResizeResponsiveHelp") : __("Embed.ResizeFixedHelp")}
        disabled={disabled}
        onChange={change}
      />
    </section>
  );
}

function canResize(dom: globalThis.Node | null): boolean {
  return dom instanceof HTMLElement && dom.dataset.state === "ready" && dom.dataset.embedResizable === "true";
}
