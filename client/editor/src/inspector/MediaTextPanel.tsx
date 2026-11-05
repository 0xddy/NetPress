/** 媒体和文本的设置随当前媒体类型变化，特色图使用文章实时来源。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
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
import { Box, SupportsPanels } from "./supports";
import { AllowedBlocksDialog } from "./AllowedBlocksDialog";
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
  const [media, setMedia] = useState<MediaInfo | null>(null);
  const [featuredId, setFeaturedId] = useState(store.canvas.featuredMediaId?.());
  const [widthDraft, setWidthDraft] = useState<number | null>(null);
  const [allowedOpen, setAllowedOpen] = useState(false);
  const attrs = node.attrs,
    id = String(attrs.id);
  const featured = attrs.useFeaturedImage === true;
  const image = attrs.mediaType === "image";
  const mediaId = featured ? featuredId : attrs.mediaId;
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
  const point = attrs.focalPoint ?? { x: 0.5, y: 0.5 };
  const x = Math.max(0, Math.min(1, Number(point.x) || 0));
  const y = Math.max(0, Math.min(1, Number(point.y) || 0));
  const setPoint = (left: number, top: number) =>
    change({
      focalPoint: {
        x: Math.max(0, Math.min(1, left)),
        y: Math.max(0, Math.min(1, top)),
      },
    });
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
          <Box title={__("Cover.Settings")} sidebar={sidebar}>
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
                  onPointerDown={(event) => event.currentTarget.setPointerCapture(event.pointerId)}
                  onPointerUp={(event) => {
                    const rect = event.currentTarget.getBoundingClientRect();
                    if (rect.width && rect.height)
                      setPoint(
                        (event.clientX - rect.left) / rect.width,
                        (event.clientY - rect.top) / rect.height,
                      );
                  }}
                  onKeyDown={(event) => {
                    if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key))
                      return;
                    event.preventDefault();
                    setPoint(
                      x +
                        (event.key === "ArrowLeft" ? -0.01 : event.key === "ArrowRight" ? 0.01 : 0),
                      y + (event.key === "ArrowUp" ? -0.01 : event.key === "ArrowDown" ? 0.01 : 0),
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
          </Box>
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
