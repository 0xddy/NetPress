/** 封面设置与样式对应 WordPress 两个检查器标签。 */
import { __, sprintf, WpIcon, type ThemePalette } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Popover } from "../app/components/Popover";
import type { BlockDefinition } from "../schema/definitions";
import { bindingsOf } from "../bindings/service";
import { variantOf, type MediaInfo } from "../media/service";
import { isColorSlug } from "../schema/colors";
import { imageSource } from "../schema/schema";
import { parseGradient } from "../schema/gradient";
import { coverPatch } from "../toolbar/CoverControls";
import type { EditorStore } from "../ui/store";
import { Box, SupportsPanels } from "./supports";
import { NumberControl, SelectControl, TextControl, ToggleControl } from "./controls";
import { ColorRow } from "./colors/ColorRow";
import { GradientRow } from "./colors/GradientRow";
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
  const attrs = node.attrs;
  const bindings = bindingsOf(node);
  const id = String(attrs.id);
  const featured = attrs.useFeaturedImage === true;
  const embed = !featured && attrs.backgroundType === "embed-video";
  const image = !embed && attrs.backgroundType !== "video";
  const source = imageSource(attrs) || media?.url || "";
  const hasBackground = featured
    ? !!store.canvas.featuredMediaId?.()
    : !!source || (typeof attrs.media === "number" && attrs.media > 0);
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
              <CoverColorPanel
                attrs={attrs}
                palette={store.palette}
                prefix={prefix}
                defaultOpacity={hasBackground ? 50 : 100}
                disabled={disabled}
                change={change}
              />
            }
          />
        </div>
      )}
    </>
  );
}

const clearOverlay = {
  overlayColor: null,
  customOverlayColor: null,
  overlayGradient: null,
  customOverlayGradient: null,
};
const emptyGradients: NonNullable<ThemePalette["gradients"]> = [];
const overlayTabs = ["color", "gradient"] as const;
type OverlayTab = (typeof overlayTabs)[number];

function CoverColorPanel({ attrs, palette, prefix, defaultOpacity, disabled, change }: {
  readonly attrs: Node["attrs"];
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly defaultOpacity: number;
  readonly disabled: (...names: string[]) => boolean;
  readonly change: (patch: Readonly<Record<string, unknown>>) => void;
}) {
  const [requestedTab, setTab] = useState<OverlayTab | null>(null);
  const [opacityDraft, setOpacityDraft] = useState<number | null>(null);
  const anchor = useRef<HTMLButtonElement>(null);
  const selectedTab = useRef<HTMLButtonElement>(null);
  const heading = useRef<HTMLDivElement>(null);
  const overlayDisabled = disabled(...Object.keys(clearOverlay));
  const solidDisabled = disabled("isDark");
  const opacityDisabled = disabled("dimRatio");
  const tab = solidDisabled && requestedTab === "color" ? "gradient" : requestedTab;
  const hasOverlay = Object.keys(clearOverlay).some((name) => !!attrs[name]);
  const hasGradient = !!(attrs.overlayGradient || attrs.customOverlayGradient);
  const opacity = attrs.dimRatio ?? defaultOpacity;
  const canResetOverlay = hasOverlay && !overlayDisabled;
  const canResetOpacity = opacity !== defaultOpacity && !opacityDisabled;
  const colorTitle = __("ColorRow.Color");
  const overlayTitle = __("Cover.Overlay");
  const opacityTitle = __("Cover.Opacity");
  const overlayId = `${prefix}-overlay`;
  const opacityId = `${prefix}-dim`;
  const gradients = palette.gradients ?? emptyGradients;
  const solid = attrs.overlayColor
    ? palette.colors.find((item) => item.slug === attrs.overlayColor)?.value
    : attrs.customOverlayColor;
  const gradient = attrs.overlayGradient
    ? gradients.find((item) => item.slug === attrs.overlayGradient)?.value
    : attrs.customOverlayGradient;
  const swatch = [
    parseGradient(gradient) ? gradient : null,
    solid && colord(solid).isValid() ? solid : null,
  ].filter(Boolean).join(" ");
  const open = tab !== null && !overlayDisabled;
  const sidebar = open ? anchor.current?.closest(".npe-app__sidebar") : null;
  const sidebarLeft = sidebar?.getBoundingClientRect().left;
  const compact = sidebarLeft !== undefined && sidebarLeft < 284;
  const offset = sidebarLeft !== undefined && !compact
    ? 15 + anchor.current!.getBoundingClientRect().left - sidebarLeft
    : 8;

  useLayoutEffect(() => {
    if (open) selectedTab.current?.focus({ preventScroll: true });
    else if (overlayDisabled) setTab(null);
  }, [open, overlayDisabled, solidDisabled]);

  const reset = (overlay: boolean, dimRatio: boolean) => {
    if (!overlay && !dimRatio) return;
    if (overlay) setTab(null);
    if (dimRatio) setOpacityDraft(null);
    change({ ...(overlay ? clearOverlay : {}), ...(dimRatio ? { dimRatio: defaultOpacity } : {}) });
  };
  const resetFromMenu = (overlay: boolean, dimRatio: boolean) => {
    reset(overlay, dimRatio);
    heading.current?.querySelector("button")?.focus();
  };
  return (
    <section class="npe-cover-color npe-typography" aria-labelledby={`${prefix}-color-heading`}>
      <div class="npe-typography__heading" ref={heading}>
        <h2 id={`${prefix}-color-heading`}>{colorTitle}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={sprintf(__("QueryPanel.Options"), colorTitle)}
          toggleProps={{ size: "small", disabled: disabled() }}
          groups={[
            {
              items: [
                {
                  id: "overlay",
                  label: sprintf(__("DimensionsPanel.Reset"), overlayTitle),
                  disabled: !canResetOverlay,
                  onSelect: () => resetFromMenu(true, false),
                },
                {
                  id: "opacity",
                  label: sprintf(__("DimensionsPanel.Reset"), opacityTitle),
                  disabled: !canResetOpacity,
                  onSelect: () => resetFromMenu(false, true),
                },
              ],
            },
            {
              items: [{
                id: "reset-all",
                label: __("BindingsPanel.ResetAll"),
                disabled: !canResetOverlay && !canResetOpacity,
                onSelect: () => resetFromMenu(canResetOverlay, canResetOpacity),
              }],
            },
          ]}
        />
      </div>
      <div class="npe-color-row">
        <button
          ref={anchor}
          id={overlayId}
          type="button"
          class={`npe-color-row__button${open ? " is-open" : ""}`}
          aria-expanded={open}
          aria-haspopup="dialog"
          disabled={overlayDisabled}
          onClick={() => setTab(open ? null : hasGradient || solidDisabled ? "gradient" : "color")}
        >
          <span class="npe-color-row__swatch" style={{ background: swatch || undefined }} aria-hidden="true" />
          <span class="npe-color-row__label">{overlayTitle}</span>
        </button>
        {hasOverlay && (
          <Button
            class="npe-color-row__reset"
            icon="reset"
            size="small"
            label={__("ColorRow.Reset")}
            disabled={!canResetOverlay}
            onClick={() => {
              reset(true, false);
              anchor.current?.focus();
            }}
          />
        )}
      </div>
      <div class="npe-range-number">
        <label class="np-label" for={`${opacityId}-range`}>{opacityTitle}</label>
        <input
          id={`${opacityId}-range`}
          type="range"
          min={0}
          max={100}
          step={10}
          value={opacityDraft ?? opacity}
          disabled={opacityDisabled}
          onInput={(event) => setOpacityDraft(event.currentTarget.valueAsNumber)}
          onChange={(event) => {
            change({ dimRatio: event.currentTarget.valueAsNumber });
            setOpacityDraft(null);
          }}
        />
        <NumberControl
          id={opacityId}
          label={opacityTitle}
          value={opacityDraft ?? opacity}
          min={0}
          max={100}
          disabled={opacityDisabled}
          onChange={(value) => {
            if (value !== null) change({ dimRatio: value });
          }}
        />
      </div>
      {open && (
        <Popover
          anchor={anchor.current}
          placement={compact ? "bottom-end" : "left-start"}
          offset={offset}
          class="npe-cover-color__popover"
          role="dialog"
          label={overlayTitle}
          focusOnMount={false}
          trapFocus
          onClose={() => setTab(null)}
        >
          <div
            class="npe-cover-color__tabs"
            role="tablist"
            aria-label={overlayTitle}
            onKeyDown={(event) => {
              if (solidDisabled) return;
              let next: OverlayTab;
              if (event.key === "Home") next = "color";
              else if (event.key === "End") next = "gradient";
              else if (event.key === "ArrowLeft" || event.key === "ArrowRight")
                next = tab === "color" ? "gradient" : "color";
              else return;
              event.preventDefault();
              setTab(next);
              event.currentTarget.querySelector<HTMLButtonElement>(`[data-tab="${next}"]`)?.focus();
            }}
          >
            {overlayTabs.map((value) => (
              <button
                type="button"
                key={value}
                role="tab"
                id={`${overlayId}-${value}`}
                data-tab={value}
                ref={tab === value ? selectedTab : null}
                aria-controls={`${overlayId}-panel`}
                aria-selected={tab === value}
                tabIndex={tab === value ? 0 : -1}
                disabled={value === "color" && solidDisabled}
                onClick={() => setTab(value)}
              >
                {value === "color" ? colorTitle : __("GradientRow.Gradient")}
              </button>
            ))}
          </div>
          <div role="tabpanel" id={`${overlayId}-panel`} aria-labelledby={`${overlayId}-${tab}`}>
            {tab === "gradient" ? (
              <GradientRow
                inline
                id={`${overlayId}-gradient-picker`}
                preset={attrs.overlayGradient ?? null}
                custom={attrs.customOverlayGradient ?? null}
                palette={gradients}
                disabled={overlayDisabled}
                onChange={(overlayGradient, customOverlayGradient) => {
                  if (isColorSlug(overlayGradient) || parseGradient(customOverlayGradient))
                    change({ overlayGradient, customOverlayGradient });
                  else if (overlayGradient === null && customOverlayGradient === null) {
                    change(clearOverlay);
                    selectedTab.current?.focus();
                  }
                }}
              />
            ) : (
              <ColorRow
                inline
                id={`${overlayId}-color-picker`}
                preset={attrs.overlayColor ?? null}
                custom={attrs.customOverlayColor ?? null}
                palette={palette.colors}
                disabled={solidDisabled}
                onChange={(overlayColor, customOverlayColor) => {
                  if (solidDisabled) return;
                  if (!overlayColor && !customOverlayColor) {
                    change(clearOverlay);
                    return;
                  }
                  const color = customOverlayColor ||
                    palette.colors.find((item) => item.slug === overlayColor)?.value;
                  change({
                    overlayColor,
                    customOverlayColor,
                    ...(color ? { isDark: colord(color).isDark() } : {}),
                  });
                }}
              />
            )}
          </div>
        </Popover>
      )}
    </section>
  );
}
