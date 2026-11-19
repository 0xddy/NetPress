/** 封面海报沿用媒体服务；异步结果只应用到仍选中的原生视频封面。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import { blockTarget } from "../canvas/blocks";
import { safeAddress } from "../canvas/figure-html";
import type { MediaInfo } from "../media/service";
import type { EditorStore } from "../ui/store";
import { FieldFrame } from "./controls";
import "./PosterImageControl.css";

export function PosterImageControl({
  store,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>) => void;
}) {
  const [pending, setPending] = useState(false);
  const [dragging, setDragging] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const working = useRef(false);
  const alive = useRef(false);
  const stopWatching = useRef<(() => void) | null>(null);
  const action = useRef<HTMLButtonElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const poster = typeof node.attrs.poster === "string" ? node.attrs.poster : "";
  const disabled = !store.canvas.view.editable || !!bindingsOf(node).poster || pending;
  useLayoutEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      stopWatching.current?.();
    };
  }, []);
  const currentTarget = () => {
    const view = store.canvas.view;
    const current = blockTarget(view.state)?.node;
    return (
      alive.current &&
      view.editable &&
      current?.type.name === "core_cover" &&
      current.attrs.id === node.attrs.id &&
      current.attrs.backgroundType === "video" &&
      !current.attrs.useFeaturedImage &&
      !bindingsOf(current).poster &&
      ["poster", "src", "media"].every((name) => current.attrs[name] === node.attrs[name])
    );
  };
  const load = async (getImage: () => Promise<MediaInfo | undefined>, failure: string) => {
    if (working.current || !currentTarget()) return;
    working.current = true;
    setPending(true);
    setError(null);
    // 选择离开后即使又切回，也丢弃旧媒体窗口的结果。
    let stale = false;
    const unsubscribe = store.subscribe(() => {
      if (!currentTarget()) stale = true;
    });
    stopWatching.current = unsubscribe;
    try {
      const image = await getImage();
      if (stale || !currentTarget() || !image) return;
      if (!image.mimeType.startsWith("image/") || !safeAddress(image.url)) return;
      unsubscribe();
      onChange({ poster: image.url });
    } catch {
      if (!stale && currentTarget()) setError(failure);
    } finally {
      unsubscribe();
      stopWatching.current = null;
      working.current = false;
      if (alive.current) {
        setPending(false);
        if (!stale && blockTarget(store.state)?.node.attrs.id === node.attrs.id)
          action.current?.focus();
      }
    }
  };
  const pick = () => {
    if (disabled) return;
    if (store.media.canPick)
      void load(
        async () =>
          (await store.media.pick({ mime: "image/", title: __("Cover.SelectPosterImage") }))?.[0],
        __("MediaControl.CouldNotOpenThePicker"),
      );
    else if (store.media.canUpload) input.current?.click();
  };
  if (!store.media.canPick && !store.media.canUpload) return null;
  const descriptionId = `${prefix}-poster-description`;
  return (
    <FieldFrame
      id={`${prefix}-poster`}
      label={__("VideoSettings.Poster")}
      htmlFor={false}
      error={error}
    >
      <div
        class={`npe-poster${poster ? " has-poster" : ""}${dragging ? " is-dragging" : ""}`}
        aria-busy={pending}
        onDragOver={(event) => {
          if (!event.dataTransfer?.types.includes("Files")) return;
          event.preventDefault();
          event.stopPropagation();
          event.dataTransfer.dropEffect = !disabled && store.media.canUpload ? "copy" : "none";
          if (!disabled && store.media.canUpload) setDragging(true);
        }}
        onDragLeave={(event) => {
          if (!event.currentTarget.contains(event.relatedTarget as globalThis.Node | null))
            setDragging(false);
        }}
        onDrop={(event) => {
          event.preventDefault();
          event.stopPropagation();
          setDragging(false);
          const file = event.dataTransfer?.files[0];
          if (!disabled && store.media.canUpload && file?.type.startsWith("image/"))
            void load(() => store.media.upload(file), __("Files.UploadFailed"));
        }}
      >
        {poster && safeAddress(poster) && (
          <button
            type="button"
            class="npe-poster__preview"
            disabled={disabled}
            aria-label={__("Cover.EditPoster")}
            aria-haspopup="dialog"
            onClick={pick}
          >
            <img src={poster} alt={__("Cover.PosterPreview")} />
          </button>
        )}
        <div class="npe-poster__actions">
          <button
            ref={action}
            type="button"
            class="np-btn"
            disabled={disabled}
            aria-describedby={descriptionId}
            aria-haspopup="dialog"
            onClick={pick}
          >
            {poster ? __("ImageReplace.Replace") : __("VideoSettings.SetPoster")}
          </button>
          {poster && (
            <button
              type="button"
              class="np-btn"
              disabled={disabled}
              onClick={() => {
                if (!working.current && currentTarget()) {
                  onChange({ poster: "" });
                  action.current?.focus();
                }
              }}
            >
              {__("MediaControl.Remove")}
            </button>
          )}
        </div>
        <p id={descriptionId} hidden>
          {poster ? sprintf(__("Cover.CurrentPosterURL"), poster) : __("Cover.NoPosterSelected")}
        </p>
        {pending && (
          <span class="npe-poster__status" role="status">
            {__("Linkoptions.Loading")}
          </span>
        )}
        {dragging && (
          <span class="npe-poster__drop">{__("Mediapicker.DropFilesHereToUpload")}</span>
        )}
        <input
          ref={input}
          type="file"
          accept="image/*"
          class="np-sr"
          tabIndex={-1}
          aria-label={__("VideoSettings.SetPoster")}
          disabled={disabled || !store.media.canUpload}
          onChange={(event) => {
            const file = event.currentTarget.files?.[0];
            event.currentTarget.value = "";
            if (store.media.canUpload && file?.type.startsWith("image/"))
              void load(() => store.media.upload(file), __("Files.UploadFailed"));
          }}
        />
      </div>
    </FieldFrame>
  );
}
