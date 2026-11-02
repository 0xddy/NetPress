/** 视频设置沿用区块属性事务，海报只保存媒体库返回的图片地址。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import { blockTarget } from "../canvas/blocks";
import { safeAddress } from "../canvas/figure-html";
import type { EditorStore } from "../ui/store";
import { FieldFrame, SelectControl, ToggleControl } from "./controls";
import { Box } from "./supports";

interface VideoSettingsPanelProps {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}

export function VideoSettingsPanel({
  store,
  node,
  prefix,
  sidebar,
  onChange,
}: VideoSettingsPanelProps) {
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const alive = useRef(true);
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);
  const bindings = bindingsOf(node);
  const poster = typeof node.attrs.poster === "string" ? node.attrs.poster : "";
  const canPoster = !bindings.poster;
  const choosePoster = async () => {
    setPending(true);
    setError(null);
    try {
      const result = await store.media.pick({ mime: "image/" });
      const image = result?.[0];
      const current = blockTarget(store.canvas.view.state)?.node;
      // 媒体窗口返回时，选择已切换或海报另被修改，不得把结果写到其他区块上。
      if (
        !alive.current ||
        !image ||
        current?.attrs.id !== node.attrs.id ||
        current?.attrs.poster !== node.attrs.poster
      )
        return;
      if (!image.mimeType.startsWith("image/") || !safeAddress(image.url)) return;
      onChange({ poster: image.url }, true);
    } catch {
      if (alive.current) setError(__("MediaControl.CouldNotOpenThePicker"));
    } finally {
      if (alive.current) setPending(false);
    }
  };
  const toggles = [
    ["autoplay", __("Common.Autoplay"), false],
    ["loop", __("Common.Loop"), false],
    ["muted", __("Common.Muted"), false],
    ["controls", __("VideoSettings.Controls"), true],
    ["playsInline", __("VideoSettings.PlaysInline"), true],
  ] as const;
  const preload = typeof node.attrs.preload === "string" ? node.attrs.preload : "";
  return (
    <Box title={__("VideoSettings.Title")} sidebar={sidebar}>
      <div class="npe-video-settings" style={{ display: "grid", gap: "16px" }}>
        {toggles.map(([name, label, fallback]) => (
          <ToggleControl
            key={name}
            id={`${prefix}-${name}`}
            label={label}
            value={fallback ? node.attrs[name] !== false : node.attrs[name] === true}
            disabled={!!bindings[name]}
            help={name === "playsInline" ? __("VideoSettings.PlaysInlineHelp") : undefined}
            onChange={(value) => onChange({ [name]: value }, true)}
          />
        ))}
        <SelectControl
          id={`${prefix}-preload`}
          label={__("VideoSettings.Preload")}
          value={preload || "metadata"}
          disabled={!!bindings.preload}
          segmented={false}
          options={[
            { value: "auto", label: __("VideoSettings.Auto") },
            { value: "metadata", label: __("VideoSettings.Metadata") },
            { value: "none", label: __("VideoSettings.None") },
            ...(!preload || ["none", "metadata", "auto"].includes(preload)
              ? []
              : [{ value: preload, label: preload }]),
          ]}
          onChange={(value) => onChange({ preload: value || null }, true)}
        />
        <FieldFrame
          id={`${prefix}-poster`}
          label={__("VideoSettings.Poster")}
          htmlFor={false}
          error={error}
        >
          {poster && safeAddress(poster) && (
            <img src={poster} alt="" style={{ maxWidth: "100%", height: "auto" }} />
          )}
          <div style={{ display: "grid", gap: "8px" }}>
            {store.media.canPick && (
              <button
                type="button"
                class="np-btn np-btn--sm"
                style={{ width: "100%" }}
                disabled={!canPoster || pending}
                onClick={() => void choosePoster()}
              >
                {poster ? __("VideoSettings.ReplacePoster") : __("VideoSettings.SetPoster")}
              </button>
            )}
            {poster && (
              <button
                type="button"
                class="np-btn np-btn--ghost np-btn--sm"
                style={{ width: "100%" }}
                disabled={!canPoster || pending}
                onClick={() => onChange({ poster: "" }, true)}
              >
                {__("VideoSettings.RemovePoster")}
              </button>
            )}
          </div>
        </FieldFrame>
      </div>
    </Box>
  );
}
