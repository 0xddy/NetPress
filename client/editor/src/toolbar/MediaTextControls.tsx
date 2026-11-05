/** 媒体和文本工具栏：媒体操作捕获来源快照，异步确认只回写原区块。 */
import { __ } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { safeAddress } from "../canvas/figure-html";
import {
  setMediaTextAttrs,
  setMediaTextMedia,
  toggleMediaTextFeatured,
} from "../canvas/media-text";
import { bindingsOf } from "../bindings/service";
import { findById } from "../serialize/ids";
import { ToolbarButton, ToolbarMenu } from "./ToolbarParts";
import { Sep } from "./parts";
import type { SegmentProps } from "./segments";
import "./ImageReplaceMenu.css";

export function MediaTextControls(props: SegmentProps) {
  const { store, target } = props;
  const node = target.node,
    attrs = node.attrs,
    id = String(attrs.id);
  const host = useRef<HTMLDivElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const fileTarget = useRef<Node | null>(null);
  const expected = useRef(node);
  const [open, setOpen] = useState(false);
  const [urlOpen, setUrlOpen] = useState(false);
  const [draft, setDraft] = useState("");
  const [type, setType] = useState("image");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const patch = (value: Readonly<Record<string, unknown>>, source?: Node) =>
    setMediaTextAttrs(id, value, source);
  const writable = (command: Command) => store.canvas.view.editable && props.can(command);
  const apply = (command: Command) => {
    const view = store.canvas.view;
    if (view.isDestroyed || !view.editable || !command(view.state, undefined, view)) return false;
    command(view.state, view.dispatch, view);
    return true;
  };
  const reset = {
    mediaId: null,
    mediaUrl: "",
    mediaType: null,
    mediaAlt: "",
    mediaLink: null,
    useFeaturedImage: false,
    mediaSizeSlug: null,
    focalPoint: null,
    imageFill: false,
    href: null,
    linkDestination: null,
    linkTarget: null,
    rel: null,
    linkClass: null,
  };
  const canReplace = writable(patch(reset));
  const choose = async (original: Node, file?: File) => {
    if (busy || !canReplace) return;
    const originalId = String(original.attrs.id);
    const signature = JSON.stringify(bindingsOf(original));
    const sourceFields = ["mediaId", "mediaUrl", "mediaType", "useFeaturedImage"] as const;
    let invalidated = false;
    const observe = () => {
      const view = store.canvas.view;
      const live = view.isDestroyed ? null : findById(view.state.doc, originalId)?.node;
      if (
        !live ||
        live.type !== original.type ||
        sourceFields.some((key) => live.attrs[key] !== original.attrs[key]) ||
        JSON.stringify(bindingsOf(live)) !== signature
      )
        invalidated = true;
    };
    const unsubscribe = store.subscribe(observe);
    observe();
    setBusy(true);
    setError("");
    setOpen(false);
    try {
      const item = file
        ? await store.media.upload(file)
        : (await store.media.pick({ mimePrefixes: ["image/", "video/"] }))?.[0];
      if (!item) return;
      const view = store.canvas.view;
      const live = view.isDestroyed ? null : findById(view.state.doc, originalId)?.node;
      if (
        invalidated ||
        !live ||
        JSON.stringify(bindingsOf(live)) !== signature ||
        !apply(setMediaTextMedia(originalId, item, original))
      )
        throw new Error(__("ImageReplace.Unavailable"));
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : __("ImageReplace.Failed"));
      setOpen(true);
    } finally {
      unsubscribe();
      setBusy(false);
    }
  };
  const linkPatch = (href: string | null, newTab = false) =>
    patch(
      { href, linkDestination: href ? "custom" : "none", linkTarget: newTab ? "_blank" : null },
      node,
    );
  return (
    <>
      <Sep />
      <ToolbarMenu
        label={__("Common.VerticalAlignment")}
        icon="position-center"
        disabled={!writable(patch({ verticalAlignment: "center" }))}
        groups={[
          {
            items: (["top", "center", "bottom"] as const).map((value, index) => ({
              id: value,
              label: [
                __("ButtonGroupLayout.Top"),
                __("BlockTools.AlignCenter"),
                __("ButtonGroupLayout.Bottom"),
              ][index]!,
              checked: (attrs.verticalAlignment || "center") === value,
              onSelect: () => props.run(patch({ verticalAlignment: value })),
            })),
          },
        ]}
      />
      {(["left", "right"] as const).map((value) => (
        <ToolbarButton
          label={value === "left" ? __("MediaText.Left") : __("MediaText.Right")}
          icon={`pull-${value}`}
          pressed={(attrs.mediaPosition || "left") === value}
          disabled={!writable(patch({ mediaPosition: value }))}
          onClick={() => props.run(patch({ mediaPosition: value }))}
        />
      ))}
      {attrs.mediaType === "image" && !attrs.useFeaturedImage && (
        <ToolbarButton
          label={__("Common.Link")}
          icon="link"
          pressed={!!attrs.href}
          disabled={!writable(linkPatch("https://example.com"))}
          onClick={() =>
            props.openLink({
              label: __("Segments.ImageLink"),
              value: attrs.href || "",
              newTab: attrs.linkTarget === "_blank",
              onApply: (href, newTab) => apply(linkPatch(href, newTab)),
              onRemove: () => apply(linkPatch(null)),
            })
          }
        />
      )}
      <div ref={host} class="npe-wbt__menu">
        <ToolbarButton
          label={
            attrs.mediaUrl || attrs.useFeaturedImage
              ? __("ImageReplace.Replace")
              : __("Cover.AddMedia")
          }
          disabled={!canReplace || busy}
          aria-haspopup="dialog"
          aria-expanded={open}
          onClick={() => {
            expected.current = node;
            setError("");
            setUrlOpen(false);
            setOpen(!open);
          }}
        >
          {attrs.mediaUrl || attrs.useFeaturedImage
            ? __("ImageReplace.Replace")
            : __("Cover.AddMedia")}
        </ToolbarButton>
        {open && (
          <Popover
            anchor={host.current?.querySelector("button") ?? null}
            label={__("ImageReplace.Replace")}
            role="dialog"
            onClose={() => {
              setOpen(false);
              setUrlOpen(false);
            }}
            trapFocus
            width={332}
            class="npe-image-replace"
          >
            {urlOpen ? (
              <form
                class="npe-image-replace__add-url"
                onSubmit={(event) => {
                  event.preventDefault();
                  const url = draft.trim();
                  if (!safeAddress(url)) {
                    setError(__("ImageReplace.InvalidURL"));
                    return;
                  }
                  const original = expected.current;
                  const live = findById(
                    store.canvas.view.state.doc,
                    String(original.attrs.id),
                  )?.node;
                  if (
                    !live ||
                    JSON.stringify(bindingsOf(live)) !== JSON.stringify(bindingsOf(original)) ||
                    !apply(
                      setMediaTextAttrs(
                        String(original.attrs.id),
                        { ...reset, mediaUrl: url, mediaType: type },
                        original,
                      ),
                    )
                  ) {
                    setError(__("ImageReplace.Unavailable"));
                    return;
                  }
                  setOpen(false);
                  setUrlOpen(false);
                }}
              >
                <label>
                  {__("MediaText.Type")}
                  <select value={type} onChange={(event) => setType(event.currentTarget.value)}>
                    <option value="image">{__("MediaText.Image")}</option>
                    <option value="video">{__("MediaText.Video")}</option>
                  </select>
                </label>
                <label>
                  {__("ImageReplace.PasteOrTypeURL")}
                  <input
                    type="text"
                    value={draft}
                    onInput={(event) => {
                      setDraft(event.currentTarget.value);
                      setError("");
                    }}
                  />
                </label>
                <Button
                  variant="tertiary"
                  onClick={() => {
                    setUrlOpen(false);
                    setError("");
                  }}
                >
                  {__("Common.Cancel")}
                </Button>
                <Button type="submit" variant="primary" disabled={!draft.trim() || !canReplace}>
                  {__("ImageReplace.Apply")}
                </Button>
              </form>
            ) : (
              <div class="npe-image-replace__actions">
                {store.media.canPick && (
                  <Button disabled={!canReplace} onClick={() => void choose(expected.current)}>
                    {__("ImageReplace.OpenLibrary")}
                  </Button>
                )}
                {store.media.canUpload && (
                  <Button
                    disabled={!canReplace}
                    onClick={() => {
                      fileTarget.current = expected.current;
                      fileInput.current?.click();
                    }}
                  >
                    {__("ImageReplace.Upload")}
                  </Button>
                )}
                <Button
                  disabled={!canReplace}
                  onClick={() => {
                    setDraft(attrs.useFeaturedImage ? "" : attrs.mediaUrl || "");
                    setType(attrs.mediaType === "video" ? "video" : "image");
                    setUrlOpen(true);
                  }}
                >
                  {__("ImageReplace.EditURL")}
                </Button>
                <Button
                  pressed={attrs.useFeaturedImage === true}
                  disabled={!writable(toggleMediaTextFeatured(id))}
                  onClick={() => {
                    if (apply(toggleMediaTextFeatured(id))) setOpen(false);
                  }}
                >
                  {__("Cover.UseFeatured")}
                </Button>
                {!attrs.useFeaturedImage && !!attrs.mediaUrl && (
                  <Button
                    disabled={!canReplace}
                    onClick={() => {
                      if (apply(patch(reset, expected.current))) setOpen(false);
                    }}
                  >
                    {__("ImageReplace.Reset")}
                  </Button>
                )}
              </div>
            )}
            {error && <p role="alert">{error}</p>}
          </Popover>
        )}
      </div>
      <input
        ref={fileInput}
        type="file"
        accept="image/*,video/*"
        hidden
        onChange={(event) => {
          const file = event.currentTarget.files?.[0],
            original = fileTarget.current;
          event.currentTarget.value = "";
          fileTarget.current = null;
          if (file && original) void choose(original, file);
        }}
      />
    </>
  );
}
