/** 媒体和文本的设置随当前媒体类型变化，特色图使用文章实时来源。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { ComponentChildren } from "preact";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { setMediaTextAttrs } from "../canvas/media-text";
import { variantOf, type MediaInfo } from "../media/service";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { enumLabel } from "./labels";
import { SupportsPanels } from "./supports";
import { AllowedBlocksDialog } from "./AllowedBlocksDialog";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Button } from "../app/components/Button";
import "./MediaTextPanel.css";

export function MediaTextPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const [tab, setTab] = useState<"settings" | "styles">("settings");
  const [loadedMedia, setMedia] = useState<MediaInfo | null>(null);
  const [featuredId, setFeaturedId] = useState(store.canvas.featuredMediaId?.());
  const [widthDraft, setWidthDraft] = useState<number | null>(null);
  const heading = useRef<HTMLDivElement>(null);
  const cancelDrag = useRef<(() => void) | null>(null);
  const [preview, setPreview] = useState<{ x: number; y: number } | null>(null);
  const [allowedOpen, setAllowedOpen] = useState(false);
  const attrs = node.attrs,
    id = String(attrs.id);
  const featured = attrs.useFeaturedImage === true;
  const image = attrs.mediaType === "image";
  const mediaId = featured ? featuredId : attrs.mediaId;
  const media = loadedMedia?.id === mediaId ? loadedMedia : null;
  useEffect(() => {
    const update = () => setFeaturedId(store.canvas.featuredMediaId?.());
    store.canvas.events.addEventListener("npe:featured-media", update);
    update();
    return () => store.canvas.events.removeEventListener("npe:featured-media", update);
  }, [store]);
  useEffect(() => {
    let cancelled = false;
    setMedia(null);
    if (typeof mediaId === "number" && mediaId > 0)
      void store.media
        .get(mediaId)
        .then((value) => {
          if (!cancelled) setMedia(value);
        })
        .catch(() => {
          /* 无真实媒体不虚构分辨率。 */
        });
    return () => {
      cancelled = true;
    };
  }, [store, mediaId]);
  const source = featured ? media?.url || "" : attrs.mediaUrl || "";
  const disabled = (...keys: string[]) =>
    !store.canvas.view.editable || keys.some((key) => !!bindingsOf(node)[key]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view;
    setMediaTextAttrs(id, patch, node)(view.state, view.dispatch, view);
  };
  const sharedChange = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view,
      found = findById(view.state.doc, id);
    if (
      !view.editable ||
      !found ||
      found.node.type !== node.type ||
      blockTarget(view.state)?.node.attrs.id !== id ||
      Object.keys(patch).some((key) => !(key in found.node.attrs) || bindingsOf(found.node)[key])
    )
      return;
    setBlockAttrs(patch)(view.state, (transaction) => view.dispatch(closeHistory(transaction)));
  };
  const can = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view;
    return setMediaTextAttrs(id, patch, node)(view.state, undefined, view);
  };
  const defaults = {
    mediaWidth: 50,
    isStackedOnMobile: true,
    imageFill: false,
    mediaAlt: "",
    focalPoint: null,
    ...(image && !featured && media
      ? { mediaSizeSlug: "full", mediaUrl: variantOf(media, "full").url }
      : {}),
  };
  const fields = [
    { label: __("MediaText.Width"), patch: { mediaWidth: 50 }, modified: attrs.mediaWidth !== 50 },
    {
      label: __("MediaText.Stack"),
      patch: { isStackedOnMobile: true },
      modified: attrs.isStackedOnMobile === false,
    },
    ...(image
      ? [
          {
            label: __("MediaText.Fill"),
            patch: { imageFill: false },
            modified: attrs.imageFill === true,
          },
        ]
      : []),
    ...(image && attrs.imageFill && source
      ? [
          {
            label: __("Cover.FocalPoint"),
            patch: { focalPoint: null },
            modified: attrs.focalPoint != null,
          },
        ]
      : []),
    ...(image && !featured && source
      ? [
          {
            label: __("Common.AlternativeText"),
            patch: { mediaAlt: "" },
            modified: !!attrs.mediaAlt,
          },
        ]
      : []),
    ...(image && !featured && media
      ? [
          {
            label: __("Cover.Resolution"),
            patch: { mediaSizeSlug: "full", mediaUrl: variantOf(media, "full").url },
            modified: (attrs.mediaSizeSlug || "full") !== "full",
          },
        ]
      : []),
  ];
  const reset = (patch: Readonly<Record<string, unknown>>) => {
    change(patch);
    heading.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  useLayoutEffect(() => {
    cancelDrag.current?.();
    return () => cancelDrag.current?.();
  }, [
    store,
    id,
    source,
    featuredId,
    attrs.mediaId,
    attrs.mediaType,
    attrs.imageFill,
    attrs.useFeaturedImage,
    JSON.stringify(bindingsOf(node)),
    store.canvas.view.editable,
  ]);
  const point = preview ?? attrs.focalPoint ?? { x: 0.5, y: 0.5 };
  const x = Math.max(0, Math.min(1, Number(point.x) || 0));
  const y = Math.max(0, Math.min(1, Number(point.y) || 0));
  const setPoint = (left: number, top: number) =>
    change({
      focalPoint: {
        x: Math.max(0, Math.min(1, left)),
        y: Math.max(0, Math.min(1, top)),
      },
    });
  const startDrag = (event: PointerEvent & { currentTarget: HTMLButtonElement }) => {
    if (!can({ focalPoint: attrs.focalPoint }) || !image || !attrs.imageFill || !source) return;
    cancelDrag.current?.();
    const button = event.currentTarget;
    const owner = button.ownerDocument;
    const view = store.canvas.view;
    const expected = node;
    const pointerId = event.pointerId;
    let latest = { x, y };
    let finished = false;
    const valid = () => {
      const current = findById(view.state.doc, id)?.node;
      return (
        !!current &&
        current.attrs.imageFill === true &&
        JSON.stringify(bindingsOf(current)) === JSON.stringify(bindingsOf(expected)) &&
        (!featured || store.canvas.featuredMediaId?.() === featuredId) &&
        setMediaTextAttrs(id, { focalPoint: latest }, expected)(view.state, undefined, view)
      );
    };
    const imageElement = () => {
      const found = findById(view.state.doc, id);
      const dom = found && view.nodeDOM(found.pos);
      return dom instanceof owner.defaultView!.HTMLElement
        ? dom.querySelector<HTMLImageElement>(".np-media-text__media img")
        : null;
    };
    const restore = () => {
      const current = findById(view.state.doc, id)?.node;
      const img = imageElement();
      const point = current?.attrs.focalPoint ?? { x: 0.5, y: 0.5 };
      if (img)
        img.style.objectPosition =
          current?.attrs.imageFill === true
            ? `${Math.round(point.x * 100)}% ${Math.round(point.y * 100)}%`
            : "";
    };
    const finish = (commit: boolean) => {
      if (finished) return;
      finished = true;
      owner.removeEventListener("pointermove", move);
      owner.removeEventListener("pointerup", up);
      owner.removeEventListener("pointercancel", cancel);
      owner.removeEventListener("keydown", key);
      unsubscribe();
      cancelDrag.current = null;
      setPreview(null);
      if (commit && valid())
        setMediaTextAttrs(id, { focalPoint: latest }, expected)(view.state, view.dispatch, view);
      restore();
    };
    const move = (next: PointerEvent) => {
      if (next.pointerId !== pointerId) return;
      if (!valid()) {
        finish(false);
        return;
      }
      const rect = button.getBoundingClientRect();
      if (!rect.width || !rect.height) return;
      latest = {
        x: Math.max(0, Math.min(1, (next.clientX - rect.left) / rect.width)),
        y: Math.max(0, Math.min(1, (next.clientY - rect.top) / rect.height)),
      };
      setPreview(latest);
      const img = imageElement();
      if (img)
        img.style.objectPosition = `${Math.round(latest.x * 100)}% ${Math.round(latest.y * 100)}%`;
    };
    const up = (next: PointerEvent) => {
      if (next.pointerId === pointerId) {
        move(next);
        finish(true);
      }
    };
    const cancel = () => finish(false);
    const key = (next: KeyboardEvent) => {
      if (next.key === "Escape") {
        next.preventDefault();
        finish(false);
      }
    };
    const unsubscribe = store.subscribe(() => {
      if (!valid()) finish(false);
    });
    cancelDrag.current = cancel;
    owner.addEventListener("pointermove", move);
    owner.addEventListener("pointerup", up);
    owner.addEventListener("pointercancel", cancel);
    owner.addEventListener("keydown", key);
    event.preventDefault();
    move(event);
  };
  return (
    <>
      <div class="npe-media-text-tabs" role="tablist" aria-label={__("MediaText.Inspector")}>
        {(["settings", "styles"] as const).map((value) => (
          <button
            type="button"
            role="tab"
            id={`${prefix}-tab-${value}`}
            aria-selected={tab === value}
            aria-controls={`${prefix}-${value}`}
            onClick={() => setTab(value)}
          >
            <WpIcon name={value === "settings" ? "settings" : "styles"} />
            <span class="np-sr">
              {value === "settings" ? __("Cover.Settings") : __("Cover.Styles")}
            </span>
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
        {tab === "settings" && (
          <section class="npe-media-text-settings" aria-label={__("Cover.Settings")}>
            <div class="npe-media-text-settings__heading" ref={heading}>
              <h2>{__("Cover.Settings")}</h2>
              <DropdownMenu
                icon="more-vertical"
                label={__("GallerySettings.Options")}
                toggleProps={{ size: "small" }}
                groups={[
                  {
                    label: __("Cover.Settings"),
                    items: fields.map((field, index) => ({
                      id: String(index),
                      label: field.label,
                      checked: field.modified ? undefined : true,
                      shortcut: field.modified ? __("Common.Reset") : undefined,
                      disabled: !field.modified || !can(field.patch),
                      accessibleWhenDisabled: true,
                      onSelect: () => reset(field.patch),
                    })),
                  },
                  {
                    items: [
                      {
                        id: "reset-all",
                        label: __("GallerySettings.ResetAll"),
                        disabled: !fields.some((field) => field.modified) || !can(defaults),
                        onSelect: () => reset(defaults),
                      },
                    ],
                  },
                ]}
              />
            </div>
            <div class="npe-media-text-settings__fields">
              <div class="npe-media-text-width">
                <NumberControl
                  id={`${prefix}-media-width`}
                  label={__("MediaText.Width")}
                  value={attrs.mediaWidth ?? 50}
                  min={15}
                  max={85}
                  disabled={disabled("mediaWidth")}
                  onChange={(value) => {
                    if (value !== null) change({ mediaWidth: Math.max(15, Math.min(85, value)) });
                  }}
                />
                <input
                  type="range"
                  aria-label={__("MediaText.Width")}
                  min={15}
                  max={85}
                  value={widthDraft ?? attrs.mediaWidth ?? 50}
                  disabled={disabled("mediaWidth")}
                  onInput={(event) => setWidthDraft(Number(event.currentTarget.value))}
                  onChange={(event) => {
                    change({ mediaWidth: Number(event.currentTarget.value) });
                    setWidthDraft(null);
                  }}
                />
              </div>
              <ToggleControl
                id={`${prefix}-stack`}
                label={__("MediaText.Stack")}
                value={attrs.isStackedOnMobile !== false}
                disabled={disabled("isStackedOnMobile")}
                onChange={(value) => change({ isStackedOnMobile: value })}
              />
              {image && (
                <ToggleControl
                  id={`${prefix}-fill`}
                  label={__("MediaText.Fill")}
                  value={attrs.imageFill === true}
                  disabled={disabled("imageFill")}
                  onChange={(value) => change({ imageFill: value })}
                />
              )}
              {image && attrs.imageFill && source && (
                <>
                  <p>{__("Cover.FocalPoint")}</p>
                  <button
                    type="button"
                    class="npe-media-text-focal"
                    aria-label={__("Cover.FocalPoint")}
                    disabled={disabled("focalPoint")}
                    style={{ backgroundImage: `url(${JSON.stringify(source)})` }}
                    onPointerDown={startDrag}
                    onKeyDown={(event) => {
                      if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key))
                        return;
                      event.preventDefault();
                      setPoint(
                        x +
                          (event.key === "ArrowLeft"
                            ? -0.01
                            : event.key === "ArrowRight"
                              ? 0.01
                              : 0),
                        y +
                          (event.key === "ArrowUp" ? -0.01 : event.key === "ArrowDown" ? 0.01 : 0),
                      );
                    }}
                  >
                    <span style={{ left: `${x * 100}%`, top: `${y * 100}%` }} />
                  </button>
                  <div class="npe-media-text-coordinates">
                    <NumberControl
                      id={`${prefix}-x`}
                      label={__("Cover.FocalLeft")}
                      value={Math.round(x * 100)}
                      min={0}
                      max={100}
                      disabled={disabled("focalPoint")}
                      onChange={(value) => {
                        if (value !== null) setPoint(value / 100, y);
                      }}
                    />
                    <NumberControl
                      id={`${prefix}-y`}
                      label={__("Cover.FocalTop")}
                      value={Math.round(y * 100)}
                      min={0}
                      max={100}
                      disabled={disabled("focalPoint")}
                      onChange={(value) => {
                        if (value !== null) setPoint(x, value / 100);
                      }}
                    />
                  </div>
                </>
              )}
              {image && !featured && source && (
                <TextControl
                  id={`${prefix}-alt`}
                  label={__("Common.AlternativeText")}
                  multiline
                  value={attrs.mediaAlt || ""}
                  disabled={disabled("mediaAlt")}
                  onChange={(value) => change({ mediaAlt: value })}
                />
              )}
              {image && !featured && media && (
                <SelectControl
                  id={`${prefix}-resolution`}
                  label={__("Cover.Resolution")}
                  segmented={false}
                  value={attrs.mediaSizeSlug || "full"}
                  disabled={disabled("mediaSizeSlug", "mediaUrl")}
                  options={[
                    ...Object.keys(media.variants ?? {})
                      .filter((value) => value !== "full" && !!media.variants?.[value]?.url)
                      .map((value) => ({ value, label: enumLabel("size", value) })),
                    { value: "full", label: __("Labels.FullSize") },
                  ]}
                  onChange={(value) =>
                    change({ mediaSizeSlug: value, mediaUrl: variantOf(media, value).url })
                  }
                />
              )}
              <Button
                variant="secondary"
                disabled={disabled("allowedBlocks")}
                onClick={() => setAllowedOpen(true)}
              >
                {__("AllowedBlocks.Manage")}
              </Button>
              {allowedOpen && (
                <AllowedBlocksDialog
                  store={store}
                  blockId={id}
                  onClose={() => setAllowedOpen(false)}
                />
              )}
            </div>
          </section>
        )}
        <SupportsPanels
          store={store}
          node={node}
          definition={definition}
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={tab === "settings" ? "advanced" : "styles"}
          announce={announce}
          beforeAdvanced={beforeAdvanced}
          onChange={(name, value) => sharedChange({ [name]: value })}
          onChangeMany={sharedChange}
        />
      </div>
    </>
  );
}
