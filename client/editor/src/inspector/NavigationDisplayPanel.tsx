import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import { navigationSubmenuVisibility } from "../canvas/navigation-menu";
import { ToggleControl } from "./controls";
import { layoutRecord } from "./layout/group-layout";

/** 显示选项写入当前导航引用，菜单内项和覆盖层模板仍由各自实体管理。 */
export function NavigationDisplayPanel({ node, prefix, disabled, change, announce }: {
  readonly node: Node;
  readonly prefix: string;
  readonly disabled: boolean;
  readonly change: (patch: Readonly<Record<string, unknown>>) => void;
  readonly announce: (text: string) => void;
}) {
  const bindings = bindingsOf(node);
  const visibility = navigationSubmenuVisibility(node.attrs);
  const vertical = layoutRecord(node.attrs.layout).orientation === "vertical";
  const showArrow = node.attrs.showSubmenuIcon !== false;
  const submenuBound = !!bindings.openSubmenusOnClick || !!bindings.submenuVisibility;
  const visibilityLabel = __("Navigation.SubmenuVisibility");
  const arrowLabel = __("Navigation.ShowSubmenuIcon");
  const visibilityReset = { submenuVisibility: "hover", openSubmenusOnClick: null };
  const canResetVisibility = !disabled && !submenuBound && visibility !== "hover";
  const canResetArrow = !disabled && !bindings.showSubmenuIcon && !showArrow;
  const resetItem = (label: string, active: boolean, patch: Readonly<Record<string, unknown>>) => ({
    id: label,
    label,
    ariaLabel: active ? sprintf(__("DimensionsPanel.Reset"), label) : undefined,
    checked: active ? undefined : true,
    shortcut: active ? __("Common.Reset") : undefined,
    disabled: !active,
    accessibleWhenDisabled: true,
    closeOnSelect: false,
    onSelect: () => change(patch),
  });
  return (
    <section class="npe-layout" aria-labelledby={`${prefix}-display-heading`}>
      <div class="npe-layout__heading">
        <h2 id={`${prefix}-display-heading`}>{__("Navigation.Display")}</h2>
        <DropdownMenu icon="more-vertical" label={__("Navigation.DisplayOptions")}
          toggleProps={{ size: "small", disabled }}
          groups={[
            {
              label: __("Navigation.Display"),
              items: [
                resetItem(visibilityLabel, canResetVisibility, visibilityReset),
                resetItem(arrowLabel, canResetArrow, { showSubmenuIcon: true }),
              ],
            },
            {
              items: [{
                id: "reset-all",
                label: __("BindingsPanel.ResetAll"),
                disabled: !canResetVisibility && !canResetArrow,
                accessibleWhenDisabled: true,
                closeOnSelect: false,
                onSelect: () => {
                  change({
                    ...(!submenuBound ? visibilityReset : {}),
                    ...(!bindings.showSubmenuIcon ? { showSubmenuIcon: true } : {}),
                    ...(!bindings.overlayMenu ? { overlayMenu: "mobile" } : {}),
                    ...(!bindings.hasIcon ? { hasIcon: true } : {}),
                    ...(!bindings.icon ? { icon: "handle" } : {}),
                  });
                  announce(__("LayoutPanel.AllOptionsReset"));
                },
              }],
            },
          ]}
        />
      </div>
      <h3 class="npe-sb-label">{__("Navigation.Submenus")}</h3>
      <fieldset class="npe-navigation-submenus" disabled={disabled || submenuBound}>
        <ToggleGroupControl
          label={visibilityLabel}
          hideLabel={false}
          isBlock
          value={!vertical && visibility === "always" ? "hover" : visibility}
          options={[
            { value: "hover", label: __("Navigation.SubmenuHover") },
            { value: "click", label: __("Navigation.SubmenuClick") },
            ...(vertical ? [{ value: "always", label: __("Navigation.OverlayAlways") }] : []),
          ]}
          onChange={(submenuVisibility) => {
            if (disabled || submenuBound || submenuVisibility === visibility) return;
            change({
              submenuVisibility,
              openSubmenusOnClick: null,
              ...(!bindings.showSubmenuIcon && (submenuVisibility !== "hover" || visibility === "always")
                ? { showSubmenuIcon: submenuVisibility !== "always" }
                : {}),
            });
          }}
        />
      </fieldset>
      <ToggleControl id={`${prefix}-showSubmenuIcon`} label={arrowLabel}
        value={showArrow} disabled={disabled || !!bindings.showSubmenuIcon || visibility !== "hover"}
        onChange={(showSubmenuIcon) => change({ showSubmenuIcon })} />
      {visibility === "hover" && !showArrow &&
        <p class="np-help" role="status">{__("Navigation.SubmenuAccessibilityWarning")}</p>}
    </section>
  );
}
