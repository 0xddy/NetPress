import { __ } from "@netpress/editor-sdk";
import { DASHICON_PATHS } from "../../../editor-sdk/src/ui/icons.g";
import { loadPalette } from "../inspector/palette";
import type { ThemePreset } from "../inspector/controls/types";
import "./color-control.css";

let nextId = 0;

function button(className: string, label: string): HTMLButtonElement {
  const item = document.createElement("button");
  item.type = "button";
  item.className = className;
  item.title = label;
  item.setAttribute("aria-label", label);
  return item;
}

/** 主按钮重复最近选中的颜色；弹层的色样来自当前主题。 */
export class ColorControl {
  readonly element = document.createElement("div");
  private readonly apply = button("npc-btn npc-color-apply", __("Colorcontrol.TextColor"));
  private readonly toggle = button("npc-btn npc-color-toggle", __("Colorcontrol.Palette"));
  private readonly menu = document.createElement("div");
  private readonly style = document.createElement("style");
  private readonly events = new AbortController();
  private selected: string | null = null;

  constructor(private readonly onColor: (color: string | null) => void) {
    const listeners = { signal: this.events.signal };
    this.element.className = "npc-color";
    this.menu.id = `npc-color-${++nextId}`;
    this.menu.className = "npc-color-menu";
    this.menu.hidden = true;
    this.menu.setAttribute("role", "menu");
    this.menu.setAttribute("aria-label", __("Colorcontrol.Palette"));
    this.toggle.setAttribute("aria-haspopup", "menu");
    this.toggle.setAttribute("aria-expanded", "false");
    this.toggle.setAttribute("aria-controls", this.menu.id);
    this.apply.innerHTML = `<svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true"><path d="${DASHICON_PATHS["editor-textcolor"] ?? ""}"></path></svg>`;
    this.apply.disabled = true;
    this.toggle.disabled = true;
    this.element.append(this.apply, this.toggle, this.menu);
    this.apply.addEventListener("click", () => this.onColor(this.selected), listeners);
    this.toggle.addEventListener("click", () => this.setOpen(this.menu.hidden), listeners);
    this.element.addEventListener("keydown", (event) => this.onKeyDown(event), listeners);
    document.addEventListener(
      "click",
      (event) => {
        if (
          !this.menu.hidden &&
          event.target instanceof Node &&
          !this.element.contains(event.target)
        ) {
          this.setOpen(false);
        }
      },
      listeners,
    );
    void loadPalette("/api/v1").then(({ colors }) => {
      if (!this.events.signal.aborted) this.fill(colors);
    });
  }

  destroy(): void {
    this.events.abort();
    this.style.remove();
    this.element.remove();
  }

  private fill(colors: readonly ThemePreset[]): void {
    const palette = colors.filter(
      ({ slug, value }) => /^[a-z0-9-]+$/.test(slug) && CSS.supports("color", value),
    );
    // 按宿主 CSP 传 nonce。色值通过 CSSOM 设置，调色板文本不会被当作 CSS 规则解析。
    this.style.nonce =
      document.querySelector<HTMLElement>("script[nonce], style[nonce]")?.nonce ?? "";
    document.head.append(this.style);
    const sheet = this.style.sheet;
    for (const { slug, value, name } of palette) {
      if (sheet) {
        const index = sheet.insertRule(
          `.npc-content .has-${CSS.escape(slug)}-color {}`,
          sheet.cssRules.length,
        );
        (sheet.cssRules[index] as CSSStyleRule).style.color = value;
      }
      this.addOption(slug, name, value);
    }
    this.addOption(null, __("RefControl.Clear"), "");
    this.select((palette.find((color) => color.slug === "text") ?? palette[0])?.slug ?? null, "");
    this.apply.disabled = false;
    this.toggle.disabled = false;
  }

  private addOption(slug: string | null, name: string, value: string): void {
    const option = button("npc-color-option", name);
    option.tabIndex = -1;
    option.dataset.color = slug ?? "";
    option.setAttribute("role", "menuitemradio");
    if (slug === null) option.textContent = name;
    else option.style.backgroundColor = value;
    option.addEventListener(
      "click",
      () => {
        this.select(slug, value);
        this.setOpen(false);
        this.toggle.focus();
        this.onColor(slug);
      },
      { signal: this.events.signal },
    );
    this.menu.append(option);
  }

  private select(slug: string | null, value: string): void {
    this.selected = slug;
    this.apply.style.setProperty("--npc-text-color", value || "currentColor");
    for (const option of this.menu.querySelectorAll("button")) {
      option.setAttribute("aria-checked", String(option.dataset.color === (slug ?? "")));
    }
  }

  private setOpen(open: boolean): void {
    this.menu.hidden = !open;
    this.toggle.setAttribute("aria-expanded", String(open));
    if (open) this.menu.querySelector<HTMLElement>('[aria-checked="true"]')?.focus();
  }

  private onKeyDown(event: KeyboardEvent): void {
    if (this.menu.hidden) {
      if (event.target === this.toggle && event.key === "ArrowDown") {
        event.preventDefault();
        this.setOpen(true);
      }
      return;
    }
    if (event.key === "Escape" || event.key === "Tab") {
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
      }
      this.setOpen(false);
      this.toggle.focus();
      return;
    }
    const items = [...this.menu.querySelectorAll("button")];
    const index = items.findIndex((option) => option === event.target);
    const forward = event.key === "ArrowRight" || event.key === "ArrowDown";
    if (forward || event.key === "ArrowLeft" || event.key === "ArrowUp") {
      event.preventDefault();
      items[(index + (forward ? 1 : -1) + items.length) % items.length]?.focus();
    }
  }
}
