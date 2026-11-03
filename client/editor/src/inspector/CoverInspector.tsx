/** 封面设置与样式对应 WordPress 两个检查器标签。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import { bindingsOf } from "../bindings/service";
import { variantOf, type MediaInfo } from "../media/service";
import { imageSource } from "../schema/schema";
import { coverPatch } from "../toolbar/CoverControls";
import type { EditorStore } from "../ui/store";
import { Box, SupportsPanels } from "./supports";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { ColorRow } from "./colors/ColorRow";
import { PosterImageControl } from "./PosterImageControl";
import type { ComponentChildren } from "preact";
import "./CoverInspector.css";
import { enumLabel } from "./labels";
import { colord } from "colord";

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
  const [media, setMedia] = useState<MediaInfo | null>(null);
  const [opacityDraft, setOpacityDraft] = useState<number | null>(null);
  const attrs = node.attrs;
  const bindings = bindingsOf(node);
  const id = String(attrs.id);
  const featured = attrs.useFeaturedImage === true;
  const embed = !featured && attrs.backgroundType === "embed-video";
  const image = !embed && attrs.backgroundType !== "video";
  const source = imageSource(attrs) || media?.url || "";
  useEffect(() => {
    let cancelled = false;
    setMedia(null);
    if (!featured && typeof attrs.media === "number")
      void store.media
        .get(attrs.media)
        .then((item) => {
          if (!cancelled) setMedia(item);
        })
        .catch(() => {
          /* 无媒体时不虚构尺寸档。 */
        });
    return () => {
      cancelled = true;
    };
  }, [attrs.media, featured, store]);
  const disabled = (...names: string[]) =>
    !store.canvas.view.editable || names.some((key) => !!bindings[key]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view;
    if (view.editable) coverPatch(id, patch)(view.state, view.dispatch, view);
  };
  const point = attrs.focalPoint && typeof attrs.focalPoint === "object" ? attrs.focalPoint : {};
  const x = typeof point.x === "number" ? Math.max(0, Math.min(1, point.x)) : 0.5;
  const y = typeof point.y === "number" ? Math.max(0, Math.min(1, point.y)) : 0.5;
  const focalDisabled = disabled("focalPoint") || attrs.hasParallax || attrs.isRepeated;
  const setPoint = (left: number, top: number) =>
    change({
      focalPoint: {
        x: Math.max(0, Math.min(1, left)),
        y: Math.max(0, Math.min(1, top)),
      },
    });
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
            {source && image && !featured && (
              <>
                <ToggleControl
                  id={`${prefix}-parallax`}
                  label={__("Cover.FixedBackground")}
                  value={attrs.hasParallax === true}
                  disabled={disabled("hasParallax", "isRepeated")}
                  onChange={(value) =>
                    change({ hasParallax: value, ...(value ? { isRepeated: false } : {}) })
                  }
                />
                <ToggleControl
                  id={`${prefix}-repeated`}
                  label={__("Cover.RepeatedBackground")}
                  value={attrs.isRepeated === true}
                  disabled={disabled("hasParallax", "isRepeated")}
                  onChange={(value) =>
                    change({ isRepeated: value, ...(value ? { hasParallax: false } : {}) })
                  }
                />
              </>
            )}
            {source && !featured && !embed && !attrs.hasParallax && !attrs.isRepeated && (
              <>
                <p>{__("Cover.FocalPoint")}</p>
                {image && (
                  <button
                    type="button"
                    class="npe-cover-focal"
                    aria-label={__("Cover.FocalPoint")}
                    disabled={!!focalDisabled}
                    style={{ backgroundImage: `url(${JSON.stringify(source)})` }}
                    onPointerDown={(event) =>
                      event.currentTarget.setPointerCapture(event.pointerId)
                    }
                    onPointerUp={(event) => {
                      const rect = event.currentTarget.getBoundingClientRect();
                      if (rect.width && rect.height)
                        setPoint(
                          (event.clientX - rect.left) / rect.width,
                          (event.clientY - rect.top) / rect.height,
                        );
                    }}
                    onKeyDown={(event) => {
                      const keys = ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"];
                      if (!keys.includes(event.key)) return;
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
                )}
                <div class="npe-cover-coordinates">
                  <NumberControl
                    id={`${prefix}-focal-x`}
                    label={__("Cover.FocalLeft")}
                    value={Math.round(x * 100)}
                    min={0}
                    max={100}
                    disabled={!!focalDisabled}
                    onChange={(value) => {
                      if (value !== null) setPoint(value / 100, y);
                    }}
                  />
                  <NumberControl
                    id={`${prefix}-focal-y`}
                    label={__("Cover.FocalTop")}
                    value={Math.round(y * 100)}
                    min={0}
                    max={100}
                    disabled={!!focalDisabled}
                    onChange={(value) => {
                      if (value !== null) setPoint(x, value / 100);
                    }}
                  />
                </div>
              </>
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
            {image && !featured && media && (
              <SelectControl
                id={`${prefix}-cover-size`}
                label={__("Cover.Resolution")}
                value={attrs.size || "full"}
                disabled={disabled("size", "src")}
                options={[
                  ...Object.keys(media.variants ?? {})
                    .filter((value) => value !== "full")
                    .map((value) => ({ value, label: enumLabel("size", value) })),
                  { value: "full", label: __("Labels.FullSize") },
                ]}
                onChange={(size) => change({ size, src: variantOf(media, size).url })}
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
          <Box title={__("Cover.Overlay")} sidebar={sidebar}>
            <ColorRow
              id={`${prefix}-overlay`}
              preset={attrs.overlayColor ?? null}
              custom={attrs.customOverlayColor ?? null}
              palette={store.palette.colors}
              disabled={disabled("overlayColor", "customOverlayColor", "isDark")}
              onChange={(overlayColor, customOverlayColor) => {
                const color =
                  customOverlayColor ||
                  store.palette.colors.find((item) => item.slug === overlayColor)?.value;
                change({
                  overlayColor,
                  customOverlayColor,
                  ...(color ? { isDark: isDark(color) } : {}),
                });
              }}
            />
            <NumberControl
              id={`${prefix}-dim`}
              label={__("Cover.Opacity")}
              value={attrs.dimRatio ?? 100}
              min={0}
              max={100}
              disabled={disabled("dimRatio")}
              onChange={(value) => {
                if (value !== null) change({ dimRatio: value });
              }}
            />
            <input
              type="range"
              min={0}
              max={100}
              aria-label={__("Cover.Opacity")}
              value={opacityDraft ?? attrs.dimRatio ?? 100}
              disabled={disabled("dimRatio")}
              onInput={(event) => setOpacityDraft(Number(event.currentTarget.value))}
              onChange={(event) => {
                change({ dimRatio: Number(event.currentTarget.value) });
                setOpacityDraft(null);
              }}
            />
          </Box>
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
          />
        </div>
      )}
    </>
  );
}

function isDark(color: string) {
  return colord(color).isDark();
}
