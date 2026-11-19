import { __, sprintf, type ThemePalette } from "@netpress/editor-sdk";
import { colord } from "colord";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Popover } from "../app/components/Popover";
import { isColorSlug } from "../schema/colors";
import { parseGradient } from "../schema/gradient";
import { ColorRow } from "./colors/ColorRow";
import { GradientRow } from "./colors/GradientRow";
import { NumberControl } from "./controls";
import "./CoverInspector.css";

const emptyGradients: NonNullable<ThemePalette["gradients"]> = [];
const overlayTabs = ["color", "gradient"] as const;
type OverlayTab = (typeof overlayTabs)[number];

/** 封面和特色图片共用遮罩颜色与透明度控件。 */
export function OverlayColorPanel({ attrs, palette, prefix, defaultOpacity, disabled, change, featuredImage = false }: {
  readonly attrs: Node["attrs"];
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly defaultOpacity: number;
  readonly featuredImage?: boolean;
  readonly disabled: (...names: string[]) => boolean;
  readonly change: (patch: Readonly<Record<string, unknown>>) => void;
}) {
  const [requestedTab, setTab] = useState<OverlayTab | null>(null);
  const [opacityDraft, setOpacityDraft] = useState<number | null>(null);
  const anchor = useRef<HTMLButtonElement>(null);
  const selectedTab = useRef<HTMLButtonElement>(null);
  const heading = useRef<HTMLDivElement>(null);
  const [gradientName, customGradientName] = featuredImage
    ? ["gradient", "customGradient"] as const
    : ["overlayGradient", "customOverlayGradient"] as const;
  const clearGradient = { [gradientName]: null, [customGradientName]: null };
  const clearSolid = { overlayColor: null, customOverlayColor: null };
  const clearOverlay = { ...clearSolid, ...clearGradient };
  const overlayDisabled = disabled(...Object.keys(clearOverlay));
  const solidDisabled = !featuredImage && disabled("isDark");
  const opacityDisabled = disabled("dimRatio");
  const tab = solidDisabled && requestedTab === "color" ? "gradient" : requestedTab;
  const hasOverlay = Object.keys(clearOverlay).some((name) => !!attrs[name]);
  const hasGradient = !!(attrs[gradientName] || attrs[customGradientName]);
  const opacity = attrs.dimRatio ?? defaultOpacity;
  const canResetOverlay = hasOverlay && !overlayDisabled;
  const canResetOpacity = opacity !== defaultOpacity && !opacityDisabled;
  const colorTitle = __("ColorRow.Color");
  const overlayTitle = __("Cover.Overlay");
  const opacityTitle = __("Cover.Opacity");
  const overlayId = `${prefix}-overlay`;
  const opacityId = `${prefix}-${featuredImage ? "dimRatio" : "dim"}`;
  const gradients = palette.gradients ?? emptyGradients;
  const solid = attrs.overlayColor
    ? palette.colors.find((item) => item.slug === attrs.overlayColor)?.value
    : attrs.customOverlayColor;
  const customGradient = attrs[customGradientName];
  const presetGradient = gradients.find((item) => item.slug === attrs[gradientName])?.value;
  const gradient = featuredImage && parseGradient(customGradient)
    ? customGradient
    : attrs[gradientName] ? presetGradient : customGradient;
  const swatch = [
    parseGradient(gradient) ? gradient : null,
    solid && colord(solid).isValid() && !(featuredImage && parseGradient(gradient)) ? solid : null,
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
          step={featuredImage ? 1 : 10}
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
          required={featuredImage}
          disabled={opacityDisabled}
          onChange={(value) => {
            if (value !== null) change({ dimRatio: featuredImage ? Math.round(value) : value });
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
                preset={attrs[gradientName] ?? null}
                custom={attrs[customGradientName] ?? null}
                palette={gradients}
                disabled={overlayDisabled}
                onChange={(overlayGradient, customOverlayGradient) => {
                  if (isColorSlug(overlayGradient) || parseGradient(customOverlayGradient))
                    change({
                      ...(featuredImage ? clearSolid : {}),
                      [gradientName]: overlayGradient,
                      [customGradientName]: customOverlayGradient,
                    });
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
                    ...(featuredImage ? clearGradient : {}),
                    ...(!featuredImage && color ? { isDark: colord(color).isDark() } : {}),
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
