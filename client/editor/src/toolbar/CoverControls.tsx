/** 封面媒体操作复用图片菜单；稳定 ID 保证异步返回时仍写原区块。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { setBlockMarkup } from "../canvas/blocks";
import { safeAddress } from "../canvas/figure-html";
import { setCoverBackground, setCoverFeaturedImage } from "../canvas/cover";
import { coverIsDark, coverOverlayIsManual, emptyCoverColor } from "../canvas/cover-color";
import type { ImageReplacement } from "../canvas/image-replace";
import type { CropAsset } from "../media/image-editor";
import { variantOf, type EmbedInfo } from "../media/service";
import { imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import { ImageCropControl } from "./ImageCropControl";
import { ImageDuotoneControl } from "./ImageDuotoneControl";
import { ImageReplaceMenu } from "./ImageReplaceMenu";
import { ToolbarButton } from "./ToolbarParts";
import { Sep } from "./parts";
import type { SegmentProps } from "./segments";
import "./CoverControls.css";
import { containerAspectRatio } from "../schema/dimensions";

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
    const nextPatch = "minHeight" in patch && patch.minHeight != null && "aspectRatio" in found.node.attrs
      ? { ...patch, aspectRatio: null } : patch;
    if (Object.keys(nextPatch).some((key) => !(key in found.node.attrs) || bindings[key])) return false;
    if (dispatch)
      dispatch(
        setBlockMarkup(closeHistory(state.tr), found.pos, { ...found.node.attrs, ...nextPatch }),
      );
    return true;
  };
}

export function replaceCover(id: string, replacement: ImageReplacement): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!found) return false;
    const attrs = found.node.attrs;
    const manual = coverOverlayIsManual(attrs);
    const dimRatio = !imageSource(attrs) && attrs.dimRatio === 100 ? 50 : attrs.dimRatio;
    let patch: Record<string, unknown>;
    if (replacement.kind === "reset") {
      patch = {
        src: "",
        media: null,
        backgroundType: "image",
        focalPoint: null,
        hasParallax: false,
        isRepeated: false,
        ...(manual ? {} : { overlayColor: null, customOverlayColor: null }),
        isDark: coverIsDark(attrs.dimRatio, manual ? attrs.customOverlayColor : null, emptyCoverColor),
      };
    } else if (replacement.kind === "url") {
      if (!safeAddress(replacement.url)) return false;
      patch = {
        src: replacement.url,
        media: null,
        size: null,
        backgroundType: "image",
        dimRatio,
        focalPoint: null,
      };
    } else {
      const item = replacement.item;
      if (!item.mimeType.startsWith("image/") && !item.mimeType.startsWith("video/")) return false;
      const image = item.mimeType.startsWith("image/");
      const size = image && typeof attrs.size === "string" && item.variants?.[attrs.size] ? attrs.size : "full";
      patch = {
        src: variantOf(item, size).url,
        media: item.id,
        alt: attrs.alt || item.alt,
        size,
        backgroundType: image ? "image" : "video",
        dimRatio,
        focalPoint: null,
      };
    }
    patch.useFeaturedImage = false;
    if (replacement.kind !== "reset" || manual) patch.isUserOverlayColor = manual;
    if (!coverPatch(id, patch)(state)) return false;
    return replacement.kind === "reset"
      ? coverPatch(id, patch)(state, dispatch, view)
      : setCoverBackground(id, patch)(state, dispatch, view);
  };
}

/** 只保存服务端确认的媒体页面地址，播放器地址由渲染端重新解析。 */
export function replaceCoverEmbed(id: string, embed: EmbedInfo): Command {
  return (state, dispatch, view) => {
    if (!embed.backgroundPlayerUrl || !safeAddress(embed.url)) return false;
    const found = findById(state.doc, id);
    if (!found) return false;
    const patch = {
      src: embed.url,
      backgroundType: "embed-video",
      media: null,
      useFeaturedImage: false,
      hasParallax: false,
      isRepeated: false,
      focalPoint: null,
      alt: null,
      size: null,
      dimRatio:
        !imageSource(found.node.attrs) && found.node.attrs.dimRatio === 100 ? 50 : found.node.attrs.dimRatio,
    };
    if (!coverPatch(id, patch)(state, undefined, view)) return false;
    return setCoverBackground(id, patch)(state, dispatch, view);
  };
}

function CoverVideoDialog({
  props,
  onClose,
}: {
  readonly props: SegmentProps;
  readonly onClose: () => void;
}) {
  const id = String(props.target.node.attrs.id);
  const [draft, setDraft] = useState(
    props.target.node.attrs.backgroundType === "embed-video"
      ? imageSource(props.target.node.attrs)
      : "",
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const request = useRef(0);
  const mounted = useRef(true);
  useLayoutEffect(
    () => () => {
      mounted.current = false;
      request.current++;
    },
    [],
  );
  const cancel = () => {
    request.current++;
    onClose();
  };
  const editable =
    props.store.canvas.view.editable && props.can(replaceCover(id, { kind: "reset" }));
  const submit = async () => {
    if (busy || !editable) return;
    const url = draft.trim();
    if (!safeAddress(url)) {
      setError(__("Cover.UnsupportedVideoURL"));
      return;
    }
    const ticket = ++request.current;
    setBusy(true);
    setError("");
    let timer: ReturnType<typeof setTimeout> | undefined;
    try {
      const embed = await Promise.race([
        props.store.media.resolveEmbed(url),
        new Promise<never>((_, reject) => {
          timer = setTimeout(() => reject(new Error("timeout")), 15000);
        }),
      ]);
      if (!mounted.current || ticket !== request.current) return;
      if (!embed?.backgroundPlayerUrl) {
        setError(__("Cover.UnsupportedVideoURL"));
        return;
      }
      const command = replaceCoverEmbed(id, embed);
      if (!props.store.canvas.view.editable || !props.can(command)) {
        setError(__("ImageReplace.Unavailable"));
        return;
      }
      props.run(command);
      onClose();
      props.store.canvas.view.focus();
    } catch {
      if (mounted.current && ticket === request.current) setError(__("Cover.VideoURLFailed"));
    } finally {
      clearTimeout(timer);
      if (mounted.current && ticket === request.current) setBusy(false);
    }
  };
  return (
    <Modal
      title={__("Cover.VideoURL")}
      showHeader={false}
      class="npe-cover-video-url"
      onClose={cancel}
      busy={busy}
      initialFocus="input"
    >
      <form
        onSubmit={(event) => {
          event.preventDefault();
          void submit();
        }}
      >
        <label>
          <span>{__("Cover.VideoURL")}</span>
          <input
            type="text"
            value={draft}
            disabled={busy || !editable}
            placeholder={__("Cover.VideoURLPlaceholder")}
            aria-invalid={!!error || undefined}
            aria-describedby="npe-cover-video-description"
            onInput={(event) => {
              setDraft(event.currentTarget.value);
              setError("");
            }}
          />
        </label>
        <p id="npe-cover-video-description">{__("Cover.VideoURLDescription")}</p>
        {error && <p role="alert">{error}</p>}
        <div class="npe-cover-video-url__footer">
          <Button variant="tertiary" onClick={cancel}>
            {__("ImageReplace.Cancel")}
          </Button>
          <Button
            type="submit"
            variant="primary"
            disabled={busy || !editable || !draft.trim()}
            busy={busy}
          >
            {__("Cover.AddVideo")}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function syncCover(id: string, source: CropAsset, saved: CropAsset): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!found || found.node.attrs.useFeaturedImage || found.node.attrs.backgroundType !== "image")
      return false;
    const size = found.node.attrs.size;
    const image = variantOf(saved, typeof size === "string" ? size : undefined);
    const patch: Record<string, unknown> = {
      media: saved.id,
      src: image.url,
      isUserOverlayColor: coverOverlayIsManual(found.node.attrs),
    };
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
  const ratio = containerAspectRatio(attrs.aspectRatio);
  const full = attrs.minHeight === "100vh" && (ratio === null || ratio === "auto");
  const restoredHeight = previousHeight.current === "100vh" ? null : previousHeight.current;
  const hasMedia = !!(imageSource(attrs) || attrs.media);
  const featured = attrs.useFeaturedImage === true;
  const hasFeatured = !!props.store.canvas.featuredMediaId?.();
  const image = attrs.backgroundType === "image" && !attrs.useFeaturedImage;
  const [videoDialog, setVideoDialog] = useState(false);
  useLayoutEffect(() => setVideoDialog(false), [id]);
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
      {!props.contentOnly && (image || attrs.useFeaturedImage) && <ImageDuotoneControl props={props} />}
      {!props.contentOnly && <>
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
          !props.can(patch({ minHeight: full ? restoredHeight : "100vh" }))
        }
        onClick={() => {
          if (!full) previousHeight.current = attrs.minHeight;
          props.run(patch({ minHeight: full ? restoredHeight : "100vh" }));
        }}
      >
        <span aria-hidden="true">↕</span>
      </ToolbarButton>
      </>}
      {!props.contentOnly && image && (
        <ImageCropControl props={props} sync={syncCover} label={__("Cover.CropBackground")} />
      )}
      {
        <ImageReplaceMenu
          props={props}
          replacement={replaceCover}
          mimePrefixes={["image/", "video/"]}
          label={
            (featured ? !hasFeatured : !hasMedia)
              ? __("Cover.AddMedia")
              : __("ImageReplace.Replace")
          }
          embedVideo={() => setVideoDialog(true)}
          featuredToggle={props.store.canvas.featuredMediaId ? {
            checked: featured,
            command: setCoverFeaturedImage(id, !featured),
          } : undefined}
          showCurrentURL={!featured && attrs.backgroundType !== "embed-video"}
          showReset={featured ? hasFeatured : hasMedia}
        />
      }
      {videoDialog && (
        <CoverVideoDialog key={id} props={props} onClose={() => setVideoDialog(false)} />
      )}
    </>
  );
}
