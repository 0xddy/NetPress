/** 媒体和文本的设置随当前媒体类型变化，特色图使用文章实时来源。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { ComponentChildren } from "preact";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { mediaTextWidthPreviewEvent, setMediaTextAttrs, type MediaTextWidthPreview } from "../canvas/media-text";
import { variantOf, type MediaInfo } from "../media/service";
import type { BlockDefinition } from "../schema/definitions";
import { readFocalPoint } from "../schema/dimensions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { enumLabel } from "./labels";
import { SupportsPanels } from "./supports";
import { AllowedBlocksDialog } from "./AllowedBlocksDialog";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Button } from "../app/components/Button";
import { FocalPointControl } from "./FocalPointControl";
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
  const [allowedOpen, setAllowedOpen] = useState(false);
  const attrs = node.attrs,
    id = String(attrs.id);
  const featured = attrs.useFeaturedImage === true;
  const image = featured || attrs.mediaType === "image";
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
  const variant = media ? variantOf(media, attrs.mediaSizeSlug).url : "";
  const source = featured ? variant : attrs.mediaUrl || variant;
  useEffect(() => {
    setWidthDraft(null);
    const update = (event: Event) => {
      const preview = (event as CustomEvent<MediaTextWidthPreview>).detail;
      if (preview?.id === id) setWidthDraft(preview.width);
    };
    store.canvas.events.addEventListener(mediaTextWidthPreviewEvent, update);
    return () => store.canvas.events.removeEventListener(mediaTextWidthPreviewEvent, update);
  }, [store, id]);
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
  const focalDisabled = disabled("focalPoint");
  const point = readFocalPoint(attrs.focalPoint);
  const bindingIdentity = JSON.stringify(bindingsOf(node));
  const focalCurrent = () => {
    const view = store.canvas.view;
    const current = findById(view.state.doc, id)?.node;
    return !!current && current.attrs.imageFill === true &&
      JSON.stringify(bindingsOf(current)) === bindingIdentity &&
      (!featured || store.canvas.featuredMediaId?.() === featuredId) &&
      can({ focalPoint: point });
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
                  value={widthDraft ?? attrs.mediaWidth ?? 50}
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
                <FocalPointControl
                  key={JSON.stringify([id, source, featuredId, mediaId, bindingIdentity, focalDisabled])}
                  prefix={prefix}
                  blockId={id}
                  events={store.canvas.events}
                  source={source}
                  disabled={focalDisabled}
                  value={point}
                  isCurrent={focalCurrent}
                  onChange={(focalPoint) => change({ focalPoint })}
                />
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
