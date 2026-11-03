/** 封面媒体操作复用图片菜单；稳定 ID 保证异步返回时仍写原区块。 */
import { __ } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { setBlockMarkup } from "../canvas/blocks";
import { safeAddress } from "../canvas/figure-html";
import { setCoverBackground } from "../canvas/cover";
import type { ImageReplacement } from "../canvas/image-replace";
import type { CropAsset } from "../media/image-editor";
import { variantOf } from "../media/service";
import { imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import { ImageCropControl } from "./ImageCropControl";
import { ImageDuotoneControl } from "./ImageDuotoneControl";
import { ImageReplaceMenu } from "./ImageReplaceMenu";
import { ToolbarButton } from "./ToolbarParts";
import { Sep } from "./parts";
import type { SegmentProps } from "./segments";
import "./CoverControls.css";

export function coverPatch(
  id: string,
  patch: Readonly<Record<string, unknown>>,
  media?: number,
): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (
      view?.editable === false ||
      !found ||
      found.node.type.name !== "core_cover" ||
      (media !== undefined && found.node.attrs.media !== media)
    )
      return false;
    const bindings = bindingsOf(found.node);
    if (Object.keys(patch).some((key) => !(key in found.node.attrs) || bindings[key])) return false;
    if (dispatch)
      dispatch(
        setBlockMarkup(closeHistory(state.tr), found.pos, { ...found.node.attrs, ...patch }),
      );
    return true;
  };
}

export function replaceCover(id: string, replacement: ImageReplacement): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!found) return false;
    let patch: Record<string, unknown>;
    if (replacement.kind === "reset") {
      patch = {
        src: "",
        media: null,
        alt: null,
        size: null,
        backgroundType: "image",
        dimRatio: 100,
      };
    } else if (replacement.kind === "url") {
      if (!safeAddress(replacement.url)) return false;
      patch = { src: replacement.url, media: null, size: null, dimRatio: 50 };
    } else {
      const item = replacement.item;
      if (!item.mimeType.startsWith("image/") && !item.mimeType.startsWith("video/")) return false;
      patch = {
        src: item.url,
        media: item.id,
        alt: found.node.attrs.alt || item.alt,
        size: "full",
        backgroundType: item.mimeType.startsWith("video/") ? "video" : "image",
        dimRatio: 50,
      };
    }
    patch.useFeaturedImage = false;
    if (!coverPatch(id, patch)(state)) return false;
    return replacement.kind === "reset"
      ? coverPatch(id, patch)(state, dispatch, view)
      : setCoverBackground(id, patch)(state, dispatch, view);
  };
}

function syncCover(id: string, source: CropAsset, saved: CropAsset): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!found || found.node.attrs.useFeaturedImage || found.node.attrs.backgroundType === "video")
      return false;
    const size = found.node.attrs.size;
    const image = variantOf(saved, typeof size === "string" ? size : undefined);
    const patch: Record<string, unknown> = { media: saved.id, src: image.url };
    if (size && size !== "full" && !saved.variants?.[size]) patch.size = "full";
    if (!found.node.attrs.alt || found.node.attrs.alt === source.alt) patch.alt = saved.alt;
    return coverPatch(id, patch, source.id)(state, dispatch, view);
  };
}

export function CoverSegment(props: SegmentProps) {
  const attrs = props.target.node.attrs;
  const id = String(attrs.id);
  const anchor = useRef<HTMLDivElement>(null);
  const previousHeight = useRef<unknown>(null);
  const [open, setOpen] = useState(false);
  const patch = (value: Record<string, unknown>) => coverPatch(id, value);
  const full = attrs.minHeight === "100vh";
  const hasMedia = !!(imageSource(attrs) || attrs.media);
  const image = attrs.backgroundType !== "video" && !attrs.useFeaturedImage;
  const positions = [
    "top left",
    "top center",
    "top right",
    "center left",
    "center center",
    "center right",
    "bottom left",
    "bottom center",
    "bottom right",
  ];
  return (
    <>
      <Sep />
      {image && <ImageDuotoneControl props={props} />}
      <div ref={anchor} class="npe-wbt__menu">
        <ToolbarButton
          label={__("Cover.ContentPosition")}
          aria-haspopup="dialog"
          aria-expanded={open}
          disabled={
            !props.store.canvas.view.editable ||
            !props.can(patch({ contentPosition: "center center" }))
          }
          onClick={() => setOpen(!open)}
        >
          <span class="npe-cover-position-icon" aria-hidden="true">
            {Array.from({ length: 9 }, (_, index) => (
              <i key={index} />
            ))}
          </span>
        </ToolbarButton>
        {open && (
          <Popover
            anchor={anchor.current?.querySelector("button") ?? null}
            label={__("Cover.ContentPosition")}
            onClose={() => setOpen(false)}
            trapFocus
          >
            <div
              class="npe-cover-position"
              role="group"
              aria-label={__("Cover.ContentPosition")}
              onKeyDown={(event) => {
                const delta = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -3, ArrowDown: 3 }[
                  event.key
                ];
                if (delta === undefined) return;
                const buttons = [...event.currentTarget.querySelectorAll("button")];
                const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
                event.preventDefault();
                event.stopPropagation();
                buttons[(index + delta + 9) % 9]?.focus();
              }}
            >
              {positions.map((position) => (
                <button
                  type="button"
                  aria-label={position}
                  title={position}
                  aria-pressed={(attrs.contentPosition || "center center") === position}
                  onClick={() => {
                    props.run(patch({ contentPosition: position }));
                    setOpen(false);
                  }}
                >
                  <span aria-hidden="true" />
                </button>
              ))}
            </div>
          </Popover>
        )}
      </div>
      <ToolbarButton
        label={__("Cover.FullHeight")}
        pressed={full}
        disabled={
          !props.store.canvas.view.editable ||
          !props.can(patch({ minHeight: full ? previousHeight.current : "100vh" }))
        }
        onClick={() => {
          if (!full) previousHeight.current = attrs.minHeight;
          props.run(patch({ minHeight: full ? previousHeight.current : "100vh" }));
        }}
      >
        <span aria-hidden="true">↕</span>
      </ToolbarButton>
      {image && (
        <ImageCropControl props={props} sync={syncCover} label={__("Cover.CropBackground")} />
      )}
      {
        <ImageReplaceMenu
          props={props}
          replacement={replaceCover}
          mime={attrs.backgroundType === "video" ? "video/" : "image/"}
          label={
            (attrs.useFeaturedImage ? !props.store.canvas.featuredMediaId?.() : !hasMedia)
              ? __("Cover.AddMedia")
              : __("ImageReplace.Replace")
          }
          showCurrentURL={!attrs.useFeaturedImage}
          showReset={!attrs.useFeaturedImage}
        />
      }
    </>
  );
}
