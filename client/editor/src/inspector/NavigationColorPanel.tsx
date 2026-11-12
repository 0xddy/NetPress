import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import type { EditorStore } from "../ui/store";
import { useCanvasContrast } from "./ElementsPanel";
import { ColorRow } from "./colors/ColorRow";
import type { ThemePalette } from "./controls/types";

/** 导航的四个原生颜色入口共享一个面板，子菜单的颜色不写入导航本身。 */
export function NavigationColorPanel({ node, store, palette, prefix, disabled, onChange }: {
  readonly node: Node;
  readonly store: EditorStore | undefined;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly disabled: boolean;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const attrs = node.attrs;
  const bindings = bindingsOf(node);
  const submenuOnly = Boolean(attrs.overlay) || store?.canvas.plugins?.host.contentType === "navigation-overlay";
  const controls = [
    { preset: "textColor", custom: "customTextColor", label: __("Catalog.Text") },
    { preset: "backgroundColor", custom: "customBackgroundColor", label: __("Supports.Background") },
    { preset: "overlayTextColor", custom: "customOverlayTextColor",
      label: submenuOnly ? __("Navigation.SubmenuText") : __("Navigation.SubmenuOverlayText") },
    { preset: "overlayBackgroundColor", custom: "customOverlayBackgroundColor",
      label: submenuOnly ? __("Navigation.SubmenuBackground") : __("Navigation.SubmenuOverlayBackground") },
  ];
  const available = controls.filter(({ preset, custom }) => !bindings[preset] && !bindings[custom]);
  const reset = Object.fromEntries(available.flatMap(({ preset, custom }) => [[preset, null], [custom, null]]));
  const id = String(attrs.id);
  const rootWarning = useCanvasContrast(store, id, true, "");
  const submenuWarning = useCanvasContrast(store, id,
    Boolean(attrs.overlayTextColor || attrs.customOverlayTextColor || attrs.overlayBackgroundColor || attrs.customOverlayBackgroundColor),
    ".npe-navigation-submenu .npe-navigation-link .npe-navigation-label, .np-navigation__submenu-list .np-navigation-item__content",
    true);
  const warning = (value: ReturnType<typeof useCanvasContrast>) => value === "transparent"
    ? __("Elements.TransparentTextWarning")
    : __("Navigation.ColorContrastWarning");
  return (
    <section class="npe-typography" aria-labelledby={`${prefix}-navigation-color`}>
      <div class="npe-typography__heading">
        <h2 id={`${prefix}-navigation-color`}>{__("ColorRow.Color")}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("ThemeDesignElements.ColorOptions")}
          toggleProps={{ size: "small", disabled }}
          groups={[{ items: [{
            id: "reset",
            label: __("BindingsPanel.ResetAll"),
            disabled: !Object.keys(reset).some((name) => attrs[name] != null),
            onSelect: () => onChange(reset, true),
          }] }]}
        />
      </div>
      {controls.map(({ preset, custom, label }) => (
        <ColorRow
          key={preset}
          id={`${prefix}-${preset}`}
          label={label}
          preset={attrs[preset] ?? null}
          custom={attrs[custom] ?? null}
          palette={palette.colors}
          disabled={disabled || !!bindings[preset] || !!bindings[custom]}
          onChange={(slug, value) => onChange({ [preset]: slug, [custom]: value }, value === null)}
        />
      ))}
      {rootWarning && <p class="npe-elements__warning" role="status">{warning(rootWarning)}</p>}
      {submenuWarning && <p class="npe-elements__warning" role="status">{warning(submenuWarning)}</p>}
    </section>
  );
}
