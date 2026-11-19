/** 音频播放设置：浏览器默认不写 preload，重置仅修改未绑定字段。 */
import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import { audioUpdate } from "../canvas/views/audio";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { SelectControl, ToggleControl } from "./controls";
import "./FiniteSettingsPanel.css";

const defaults = { autoplay: false, loop: false, preload: undefined };
const playbackToggles = ["autoplay", "loop"] as const;
const settings = [...playbackToggles, "preload"] as const;
type Setting = (typeof settings)[number];

const changed = (node: Node, name: Setting) =>
  name === "preload"
    ? node.attrs.preload != null && node.attrs.preload !== ""
    : node.attrs[name] === true;

export function AudioSettingsPanel({
  store,
  node,
  prefix,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
}) {
  const view = store.canvas.view;
  const id = node.attrs.id;
  const heading = useRef<HTMLDivElement>(null);
  const binding = bindingsOf(node);
  const title = __("AudioSettings.Title");
  const labels = {
    autoplay: __("Common.Autoplay"),
    loop: __("Common.Loop"),
    preload: __("AudioSettings.Preload"),
  };
  const resetLabels = {
    autoplay: __("AudioSettings.ResetAutoplay"),
    loop: __("AudioSettings.ResetLoop"),
    preload: __("AudioSettings.ResetPreload"),
  };
  const change = (values: Record<string, unknown>) =>
    audioUpdate(id, values)(view.state, view.dispatch, view);
  const disabled = (name: Setting) => !view.editable || !!binding[name];
  const canReset = (name: Setting) => changed(node, name) && !disabled(name);
  const reset = (setting?: Setting) => {
    const current = typeof id === "string" ? findById(view.state.doc, id)?.node : undefined;
    if (current?.type === node.type && view.editable) {
      const currentBinding = bindingsOf(current);
      const writable = (setting ? [setting] : settings).filter(
        (name) => changed(current, name) && !currentBinding[name],
      );
      if (writable.length)
        change(Object.fromEntries(writable.map((name) => [name, defaults[name]])));
    }
    heading.current?.querySelector("button")?.focus({ preventScroll: true });
  };

  return (
    <section class="npe-finite-settings" aria-label={title}>
      <div class="npe-finite-settings__heading" ref={heading}>
        <h2>{title}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("GallerySettings.Options")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: title,
              items: settings.map((name) => {
                const modified = changed(node, name);
                return {
                  id: name,
                  label: labels[name],
                  ariaLabel: modified ? resetLabels[name] : undefined,
                  checked: modified ? undefined : true,
                  shortcut: modified ? __("Common.Reset") : undefined,
                  disabled: !canReset(name),
                  accessibleWhenDisabled: true,
                  onSelect: () => reset(name),
                };
              }),
            },
            {
              items: [
                {
                  id: "reset-all",
                  label: __("AudioSettings.ResetAll"),
                  disabled: !settings.some(canReset),
                  onSelect: () => reset(),
                },
              ],
            },
          ]}
        />
      </div>
      <div class="npe-audio-settings">
        {playbackToggles.map((name) => (
          <ToggleControl
            key={name}
            id={`${prefix}-${name}`}
            label={labels[name]}
            value={node.attrs[name] === true}
            disabled={disabled(name)}
            help={
              name === "autoplay" && node.attrs.autoplay
                ? __("AudioSettings.AutoplayHelp")
                : undefined
            }
            onChange={(value) => change({ [name]: value })}
          />
        ))}
        <SelectControl
          id={`${prefix}-preload`}
          label={labels.preload}
          value={typeof node.attrs.preload === "string" ? node.attrs.preload : ""}
          disabled={disabled("preload")}
          segmented={false}
          options={[
            { value: "", label: __("AudioSettings.BrowserDefault") },
            { value: "auto", label: __("VideoSettings.Auto") },
            { value: "metadata", label: __("VideoSettings.Metadata") },
            { value: "none", label: __("VideoSettings.None") },
          ]}
          onChange={(value) => change({ preload: value || undefined })}
        />
      </div>
    </section>
  );
}
