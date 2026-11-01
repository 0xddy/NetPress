import { __ } from "@netpress/editor-sdk";
import { FORMATS } from "./commands";

let nextMenuId = 0;
export const formatShortcutModifiers =
  typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform)
    ? "Ctrl+Alt"
    : "Shift+Alt";

/** 经典编辑器的段落格式菜单，选中的格式由编辑器选区决定。 */
export class FormatMenu {
  readonly element = document.createElement("div");
  private readonly trigger = document.createElement("button");
  private readonly menu = document.createElement("div");
  private readonly options: HTMLButtonElement[] = [];
  private readonly events = new AbortController();

  constructor(onSelect: (value: string) => void) {
    const listeners = { signal: this.events.signal };
    this.element.className = "npc-listbox";
    this.trigger.type = "button";
    this.trigger.className = "npc-format";
    this.trigger.setAttribute("aria-label", __("Formatmenu.ParagraphFormat"));
    this.trigger.setAttribute("aria-haspopup", "menu");
    this.trigger.setAttribute("aria-expanded", "false");
    this.menu.id = `npc-format-menu-${++nextMenuId}`;
    this.menu.className = "npc-format-menu";
    this.menu.hidden = true;
    this.menu.setAttribute("role", "menu");
    this.menu.setAttribute("aria-label", __("Formatmenu.ParagraphFormat"));
    this.trigger.setAttribute("aria-controls", this.menu.id);
    this.element.append(this.trigger, this.menu);

    for (const format of FORMATS) {
      const option = document.createElement("button");
      option.type = "button";
      option.tabIndex = -1;
      option.className = "npc-format-option";
      option.dataset.format = format.value;
      option.setAttribute("role", "menuitemradio");
      const label = document.createElement("span");
      label.className = "npc-format-label";
      label.textContent = format.label;
      const shortcut = document.createElement("span");
      shortcut.className = "npc-format-shortcut";
      const digit = format.value === "p" ? "7" : format.value.match(/^h([1-6])$/)?.[1];
      if (digit) {
        shortcut.textContent = `(${formatShortcutModifiers}+${digit})`;
      }
      option.append(label, shortcut);
      option.addEventListener(
        "click",
        () => {
          this.close(true);
          onSelect(format.value);
        },
        listeners,
      );
      this.options.push(option);
      this.menu.append(option);
    }
    this.update("p");
    this.trigger.addEventListener(
      "click",
      () => {
        if (this.menu.hidden) {
          this.open();
        } else {
          this.close(true);
        }
      },
      listeners,
    );
    this.element.addEventListener("keydown", (event) => this.onKeyDown(event), listeners);
    document.addEventListener(
      "click",
      (event) => {
        if (
          !this.menu.hidden &&
          event.target instanceof Node &&
          !this.element.contains(event.target)
        ) {
          this.close(false);
        }
      },
      listeners,
    );
  }

  update(value: string): void {
    for (const option of this.options) {
      const selected = option.dataset.format === value;
      option.setAttribute("aria-checked", String(selected));
      if (selected) {
        this.trigger.textContent = option.querySelector(".npc-format-label")!.textContent;
      }
    }
  }

  destroy(): void {
    this.events.abort();
    this.element.remove();
  }

  private open(): void {
    this.menu.hidden = false;
    this.trigger.setAttribute("aria-expanded", "true");
    const selected = this.options.find((option) => option.getAttribute("aria-checked") === "true");
    (selected ?? this.options[0])?.focus();
  }

  private close(returnFocus: boolean): void {
    this.menu.hidden = true;
    this.trigger.setAttribute("aria-expanded", "false");
    if (returnFocus) {
      this.trigger.focus();
    }
  }

  private onKeyDown(event: KeyboardEvent): void {
    if (this.menu.hidden) {
      if (event.key === "ArrowDown" || event.key === "ArrowUp") {
        event.preventDefault();
        this.open();
      }
      return;
    }
    if (event.key === "Tab" || event.key === "Escape") {
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
      }
      // Tab 从触发按钮继续走原生顺序，兼容反向切换。
      this.close(true);
      return;
    }

    const index = this.options.findIndex((option) => option === event.target);
    const count = this.options.length;
    let next: number;
    switch (event.key) {
      case "ArrowDown":
        next = (index + 1) % count;
        break;
      case "ArrowUp":
        next = (index - 1 + count) % count;
        break;
      case "Home":
        next = 0;
        break;
      case "End":
        next = count - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    this.options[next]?.focus();
  }
}
