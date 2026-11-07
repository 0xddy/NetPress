import { __, iconSvg, sprintf } from "@netpress/editor-sdk";
import { newId } from "../../serialize/ids";
import { el } from "./chrome";

export function regionSubmenuLabel(label: string): string {
  return label ? sprintf(__("Navigation.ToggleSubmenu"), label) : __("Navigation.Submenu");
}

/** 只修改区域画布中的按钮和显示状态，菜单数据仍由原来的视图持有。 */
export function regionSubmenuToggle(
  label: string,
  list?: HTMLElement,
  button = el("button"),
): HTMLButtonElement {
  button.type = "button";
  button.classList.add("npe-region-submenu-toggle");
  button.contentEditable = "false";
  button.hidden = false;
  button.setAttribute("aria-label", label);
  button.setAttribute("aria-expanded", "false");
  if (list) {
    list.id ||= `npe-region-submenu-${newId()}`;
    button.setAttribute("aria-controls", list.id);
  }
  button.replaceChildren(iconSvg("chevron-down", 12));
  button.addEventListener("mousedown", (event) => event.preventDefault());
  button.addEventListener("click", (event) => {
    event.preventDefault();
    const open = button.getAttribute("aria-expanded") === "true";
    button.setAttribute("aria-expanded", String(!open));
    button.focus({ preventScroll: true });
  });
  return button;
}
