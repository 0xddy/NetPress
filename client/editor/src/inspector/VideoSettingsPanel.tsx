/** 视频播放设置沿用区块属性事务，海报只保存媒体库返回的图片地址。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import { blockRange, blockTarget } from "../canvas/blocks";
import { blockEditingMode } from "../canvas/editing-mode";
import { safeAddress } from "../canvas/figure-html";
import type { EditorStore } from "../ui/store";
import { FieldFrame, SelectControl, ToggleControl } from "./controls";
import { Box } from "./supports";
import "./FiniteSettingsPanel.css";

const defaults = {
  autoplay: false,
  loop: false,
  muted: false,
  controls: true,
  playsInline: false,
  preload: "metadata",
  poster: "",
};
const toggles = ["autoplay", "loop", "muted", "controls", "playsInline"] as const;
const settings = [...toggles, "preload", "poster"] as const;
const autoplayFields = ["autoplay", "muted", "playsInline"] as const;
type Setting = (typeof settings)[number];
type PlaybackSetting = Exclude<Setting, "poster">;

function valueOf(node: Node, name: Setting): boolean | string {
  const value = node.attrs[name];
  if (name === "poster" || name === "preload")
    return typeof value === "string" && value ? value : defaults[name];
  // 旧视频省略 playsInline 时仍以内联方式播放，显式重置才保存 false。
  return name === "controls" || name === "playsInline" ? value !== false : value === true;
}

function controlledByAutoplay(node: Node, name: Setting): boolean {
  return node.attrs.autoplay === true && (name === "muted" || name === "playsInline");
}

function canChangePlayback(node: Node, name: PlaybackSetting): boolean {
  const bindings = bindingsOf(node);
  return name === "autoplay"
    ? autoplayFields.every((field) => !bindings[field])
    : !bindings[name] && !controlledByAutoplay(node, name);
}

function resetPatch(node: Node, pending: boolean, name?: Setting): Record<string, unknown> | null {
  const bindings = bindingsOf(node);
  const modified = (field: Setting) => valueOf(node, field) !== defaults[field];
  if (name === "autoplay") {
    // 原版菜单重置自动播放时同时重置静音，保留内联播放。
    return modified(name) && !bindings.autoplay && !bindings.muted
      ? { autoplay: false, muted: false }
      : null;
  }
  if (name) {
    const writable = name === "poster" ? !bindings.poster && !pending : canChangePlayback(node, name);
    return modified(name) && writable ? { [name]: defaults[name] } : null;
  }
  // 自动播放及其依赖项必须一起重置，绑定其中一项时只重置独立设置。
  const keepAutoplay = node.attrs.autoplay === true && autoplayFields.some((field) => bindings[field]);
  const writable = settings.filter(
    (field) =>
      !bindings[field] &&
      !(field === "poster" && pending) &&
      !(keepAutoplay && autoplayFields.some((linked) => linked === field)),
  );
  return writable.some(modified)
    ? Object.fromEntries(writable.map((field) => [field, defaults[field]]))
    : null;
}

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
  const heading = useRef<HTMLDivElement>(null);
  const { view } = store.canvas;
  useLayoutEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);
  const editableTarget = () => {
    if (!alive.current || view.isDestroyed || !view.editable || blockRange(view.state)) return;
    const target = blockTarget(view.state);
    if (
      target &&
      target.node.attrs.id === node.attrs.id &&
      target.node.type === node.type &&
      blockEditingMode(view.state, target.pos) === "default"
    )
      return target.node;
  };
  const current = editableTarget();
  const canPoster = !!current && !bindingsOf(current).poster && !pending;
  const poster = typeof node.attrs.poster === "string" ? node.attrs.poster : "";
  const currentPoster = () => {
    const target = editableTarget();
    return target && !bindingsOf(target).poster && target.attrs.poster === node.attrs.poster;
  };
  const choosePoster = async () => {
    if (pending || !store.media.canPick || !currentPoster()) return;
    setPending(true);
    setError(null);
    try {
      const result = await store.media.pick({ mime: "image/" });
      const image = result?.[0];
      // 媒体窗口返回时，选择已切换或海报另被修改，不得把结果写到其他区块上。
      if (!image || !currentPoster()) return;
      if (!image.mimeType.startsWith("image/") || !safeAddress(image.url)) return;
      onChange({ poster: image.url }, true);
    } catch {
      if (alive.current) setError(__("MediaControl.CouldNotOpenThePicker"));
    } finally {
      if (alive.current) setPending(false);
    }
  };
  const change = (name: PlaybackSetting, value: boolean | string) => {
    const target = editableTarget();
    if (!target || !canChangePlayback(target, name) || valueOf(target, name) === value) return;
    const patch =
      name === "autoplay"
        ? { autoplay: value, muted: value, playsInline: value }
        : { [name]: value };
    onChange(patch, true);
  };
  const reset = (name?: Setting) => {
    const target = editableTarget();
    const patch = target && resetPatch(target, pending, name);
    if (patch) onChange(patch, true);
    heading.current?.querySelector("button")?.focus({ preventScroll: true });
  };
  const title = __("VideoSettings.Title");
  const labels = {
    autoplay: __("Common.Autoplay"),
    loop: __("Common.Loop"),
    muted: __("Common.Muted"),
    controls: __("VideoSettings.Controls"),
    playsInline: __("VideoSettings.PlaysInline"),
    preload: __("VideoSettings.Preload"),
    poster: __("VideoSettings.Poster"),
  };
  const autoplay = node.attrs.autoplay === true;
  const help = {
    autoplay: autoplay ? __("AudioSettings.AutoplayHelp") : undefined,
    loop: undefined,
    muted: autoplay ? __("VideoSettings.MutedAutoplayHelp") : undefined,
    controls: undefined,
    playsInline: autoplay
      ? __("VideoSettings.PlaysInlineAutoplayHelp")
      : __("VideoSettings.PlaysInlineHelp"),
  };
  const preload = typeof node.attrs.preload === "string" ? node.attrs.preload : "";
  const content = (
    <>
      <div class="npe-finite-settings__heading" ref={heading}>
        {sidebar ? <h2>{title}</h2> : <span />}
        <DropdownMenu
          icon="more-vertical"
          label={__("GallerySettings.Options")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: title,
              items: settings
                .filter((name) => name !== "poster" || store.media.canPick || poster)
                .map((name) => {
                  const modified = valueOf(node, name) !== defaults[name];
                  return {
                    id: name,
                    label: labels[name],
                    ariaLabel: modified ? sprintf(__("DimensionsPanel.Reset"), labels[name]) : undefined,
                    checked: modified ? undefined : true,
                    shortcut: modified ? __("Common.Reset") : undefined,
                    disabled: !current || !resetPatch(current, pending, name),
                    accessibleWhenDisabled: true,
                    onSelect: () => reset(name),
                  };
                }),
            },
            {
              items: [
                {
                  id: "reset-all",
                  label: __("GallerySettings.ResetAll"),
                  disabled: !current || !resetPatch(current, pending),
                  onSelect: () => reset(),
                },
              ],
            },
          ]}
        />
      </div>
      <div class="npe-video-settings" style={{ display: "grid", gap: "16px" }}>
        {toggles.map((name) => (
          <ToggleControl
            key={name}
            id={`${prefix}-${name}`}
            label={labels[name]}
            value={valueOf(node, name) === true}
            disabled={!current || !canChangePlayback(current, name)}
            help={help[name]}
            onChange={(value) => change(name, value)}
          />
        ))}
        <SelectControl
          id={`${prefix}-preload`}
          label={labels.preload}
          value={preload || defaults.preload}
          disabled={!current || !canChangePlayback(current, "preload")}
          segmented={false}
          options={[
            { value: "auto", label: __("VideoSettings.Auto") },
            { value: "metadata", label: __("VideoSettings.Metadata") },
            { value: "none", label: __("VideoSettings.None") },
            ...(!preload || ["none", "metadata", "auto"].includes(preload)
              ? []
              : [{ value: preload, label: preload }]),
          ]}
          onChange={(value) => change("preload", value)}
        />
        <FieldFrame
          id={`${prefix}-poster`}
          label={labels.poster}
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
                disabled={!canPoster}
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
                disabled={!canPoster}
                onClick={() => {
                  if (!pending && currentPoster()) onChange({ poster: "" }, true);
                }}
              >
                {__("VideoSettings.RemovePoster")}
              </button>
            )}
          </div>
        </FieldFrame>
      </div>
    </>
  );
  return sidebar ? (
    <section class="npe-finite-settings" aria-label={title}>
      {content}
    </section>
  ) : (
    <Box title={title}>{content}</Box>
  );
}
