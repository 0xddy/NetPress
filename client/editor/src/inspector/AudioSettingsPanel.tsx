/** 音频播放设置：浏览器默认不写 preload，重置仅修改未绑定字段。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { bindingsOf } from "../bindings/service";
import { audioUpdate } from "../canvas/views/audio";
import type { EditorStore } from "../ui/store";
import { SelectControl, ToggleControl } from "./controls";
import { Box } from "./supports";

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
  const binding = bindingsOf(node);
  const change = (values: Record<string, unknown>) =>
    audioUpdate(node.attrs.id, values)(view.state, view.dispatch, view);
  const defaults = { autoplay: false, loop: false, preload: undefined };
  const disabled = (name: string) => !view.editable || !!binding[name];
  return (
    <Box title={__("AudioSettings.Title")} sidebar>
      <div class="npe-audio-settings">
        {(["autoplay", "loop"] as const).map((name) => (
          <div key={name}>
            <ToggleControl
              id={`${prefix}-${name}`}
              label={__(name === "autoplay" ? "Common.Autoplay" : "Common.Loop")}
              value={node.attrs[name] === true}
              disabled={disabled(name)}
              help={
                name === "autoplay" && node.attrs.autoplay
                  ? __("AudioSettings.AutoplayHelp")
                  : undefined
              }
              onChange={(value) => change({ [name]: value })}
            />
            <Button
              variant="tertiary"
              disabled={disabled(name) || node.attrs[name] !== true}
              label={__(
                name === "autoplay" ? "AudioSettings.ResetAutoplay" : "AudioSettings.ResetLoop",
              )}
              onClick={() => change({ [name]: false })}
            >
              {__("ColorRow.Reset")}
            </Button>
          </div>
        ))}
        <div>
          <SelectControl
            id={`${prefix}-preload`}
            label={__("AudioSettings.Preload")}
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
          <Button
            variant="tertiary"
            label={__("AudioSettings.ResetPreload")}
            disabled={disabled("preload") || node.attrs.preload == null}
            onClick={() => change({ preload: undefined })}
          >
            {__("ColorRow.Reset")}
          </Button>
        </div>
        <Button
          variant="tertiary"
          disabled={!view.editable || Object.keys(defaults).every((name) => !!binding[name])}
          onClick={() =>
            change(Object.fromEntries(Object.entries(defaults).filter(([name]) => !binding[name])))
          }
        >
          {__("AudioSettings.ResetAll")}
        </Button>
      </div>
    </Box>
  );
}
