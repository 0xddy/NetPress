/** 封面设置与样式对应 WordPress 两个检查器标签。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useCallback, useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import { bindingsOf } from "../bindings/service";
import { coverFocalPreviewEvent, type CoverFocalPreview } from "../canvas/cover";
import { variantOf, type MediaInfo } from "../media/service";
import { imageSource } from "../schema/schema";
import { readCoverFocalPoint, type CoverFocalPoint } from "../schema/cover";
import { coverPatch } from "../toolbar/CoverControls";
import type { EditorStore } from "../ui/store";
import { Box, SupportsPanels } from "./supports";
import { SelectControl, TextControl, ToggleControl } from "./controls";
import { CoverFocalPointControl } from "./CoverFocalPointControl";
import { OverlayColorPanel } from "./OverlayColorPanel";
import { PosterImageControl } from "./PosterImageControl";
import type { ComponentChildren } from "preact";
import "./CoverInspector.css";
import { enumLabel } from "./labels";

export function CoverInspector({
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
  const attrs = node.attrs;
  const bindings = bindingsOf(node);
  const id = String(attrs.id);
  const featured = attrs.useFeaturedImage === true;
  const embed = !featured && attrs.backgroundType === "embed-video";
  const image = featured || (!embed && attrs.backgroundType !== "video");
  const mediaId = featured ? featuredId : attrs.media;
  const media = loadedMedia?.id === mediaId ? loadedMedia : null;
  const source = featured
    ? (media ? variantOf(media, attrs.size).url : "")
    : imageSource(attrs) || media?.url || "";
  const hasBackground = !!source || (typeof mediaId === "number" && mediaId > 0);
  useEffect(() => {
    const update = () => setFeaturedId(store.canvas.featuredMediaId?.());
    store.canvas.events.addEventListener("npe:featured-media", update);
    return () => store.canvas.events.removeEventListener("npe:featured-media", update);
  }, [store]);
  useEffect(() => {
    let cancelled = false;
    if (typeof mediaId === "number" && mediaId > 0)
      void store.media
        .get(mediaId)
        .then((item) => {
          if (!cancelled) setMedia(item);
        })
        .catch(() => {
          /* 无媒体时不虚构尺寸档。 */
        });
    return () => {
      cancelled = true;
    };
  }, [mediaId, store]);
  const disabled = (...names: string[]) =>
    !store.canvas.view.editable || names.some((key) => !!bindings[key]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view;
    if (view.editable) coverPatch(id, patch)(view.state, view.dispatch, view);
  };
  const focalDisabled = Boolean(disabled("focalPoint"));
  const previewFocalPoint = useCallback((point: CoverFocalPoint | null) => {
    store.canvas.events.dispatchEvent(new CustomEvent<CoverFocalPreview>(coverFocalPreviewEvent, {
      detail: { id, point },
    }));
  }, [store, id]);
  const settingsId = `${prefix}-cover-settings`,
    stylesId = `${prefix}-cover-styles`;
  return (
    <>
      <div class="npe-cover-tabs" role="tablist" aria-label={__("Cover.Inspector")}>
        {(["settings", "styles"] as const).map((value) => (
          <button
            type="button"
            role="tab"
            id={`${prefix}-tab-${value}`}
            aria-selected={tab === value}
            aria-controls={value === "settings" ? settingsId : stylesId}
            onClick={() => setTab(value)}
          >
            <WpIcon name={value === "settings" ? "settings" : "styles"} />
            <span class="np-sr">
              {value === "settings" ? __("Cover.Settings") : __("Cover.Styles")}
            </span>
          </button>
        ))}
      </div>
      {tab === "settings" ? (
        <div role="tabpanel" id={settingsId} aria-labelledby={`${prefix}-tab-settings`}>
          <Box title={__("Cover.Settings")} sidebar={sidebar}>
            {(source || featured) && image && (
              <>
                <ToggleControl
                  id={`${prefix}-parallax`}
                  label={__("Cover.FixedBackground")}
                  value={attrs.hasParallax === true}
                  disabled={disabled("hasParallax") || (!attrs.hasParallax && disabled("focalPoint"))}
                  onChange={(value) =>
                    change({ hasParallax: value, ...(value ? { focalPoint: null } : {}) })
                  }
                />
                <ToggleControl
                  id={`${prefix}-repeated`}
                  label={__("Cover.RepeatedBackground")}
                  value={attrs.isRepeated === true}
                  disabled={disabled("isRepeated")}
                  onChange={(value) => change({ isRepeated: value })}
                />
              </>
            )}
            {source && !embed && (
              <CoverFocalPointControl
                key={JSON.stringify([id, source, image, focalDisabled])}
                prefix={prefix}
                source={source}
                poster={attrs.poster}
                video={!image}
                disabled={focalDisabled}
                value={readCoverFocalPoint(attrs.focalPoint)}
                onPreview={previewFocalPoint}
                onChange={(point) => change({ focalPoint: point })}
              />
            )}
            {source && !image && !featured && !embed && (
              <PosterImageControl
                key={id}
                store={store}
                node={node}
                prefix={prefix}
                onChange={change}
              />
            )}
            {image && !featured && source && (
              <TextControl
                id={`${prefix}-cover-alt`}
                label={__("Common.AlternativeText")}
                multiline
                value={attrs.alt || ""}
                disabled={disabled("alt")}
                onChange={(value) => change({ alt: value })}
              />
            )}
            {image && media && (!featured || Object.keys(media.variants ?? {}).length > 0) && (
              <SelectControl
                id={`${prefix}-cover-size`}
                label={__("Cover.Resolution")}
                value={attrs.size || "full"}
                disabled={featured ? disabled("size") : disabled("size", "src")}
                options={[
                  ...Object.keys(media.variants ?? {})
                    .filter((value) => value !== "full")
                    .map((value) => ({ value, label: enumLabel("size", value) })),
                  { value: "full", label: __("Labels.FullSize") },
                ]}
                onChange={(size) => change(featured ? { size } : { size, src: variantOf(media, size).url })}
              />
            )}
          </Box>
          <SupportsPanels
            store={store}
            announce={announce}
            sidebar={sidebar}
            section="advanced"
            definition={definition}
            node={node}
            palette={store.palette}
            prefix={prefix}
            onChange={(name, value) => change({ [name]: value })}
            onChangeMany={change}
            beforeAdvanced={beforeAdvanced}
          />
        </div>
      ) : (
        <div role="tabpanel" id={stylesId} aria-labelledby={`${prefix}-tab-styles`}>
          <SupportsPanels
            store={store}
            announce={announce}
            sidebar={sidebar}
            section="styles"
            definition={definition}
            node={node}
            palette={store.palette}
            prefix={prefix}
            onChange={(name, value) => change({ [name]: value })}
            onChangeMany={change}
            afterTypography={
              <OverlayColorPanel
                attrs={attrs}
                palette={store.palette}
                prefix={prefix}
                defaultOpacity={hasBackground ? 50 : 100}
                disabled={disabled}
                change={(patch) => change(
                  "overlayColor" in patch || "customOverlayColor" in patch
                    ? { ...patch, isUserOverlayColor: true }
                    : patch,
                )}
              />
            }
          />
        </div>
      )}
    </>
  );
}
