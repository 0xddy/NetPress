import { initDimensions, normalizeDimensionValue } from "./theme-design-block-dimensions";

const paddingKeys = ["padding.top", "padding.right", "padding.bottom", "padding.left"] as const;
const layoutKeys = ["contentSize", "wideSize", ...paddingKeys, "blockGap"] as const;
type LayoutKey = typeof layoutKeys[number];
type LayoutValues = Partial<Record<LayoutKey, string>>;

const dimensionKeys = new Map<string, LayoutKey>([
  ["contentSize", "contentSize"], ["wideSize", "wideSize"], ["blockGap", "blockGap"],
  ["paddingTop", "padding.top"], ["paddingRight", "padding.right"],
  ["paddingBottom", "padding.bottom"], ["paddingLeft", "padding.left"],
]);
const resetControls: Readonly<Record<string, readonly LayoutKey[]>> = {
  contentSize: ["contentSize"], wideSize: ["wideSize"], padding: paddingKeys, blockGap: ["blockGap"], all: layoutKeys,
};
const zeroLength = /^-?(?:0+(?:\.0+)?|\.0+)(?:px|em|rem|%|vw|vh)?$/;
const initialized = new WeakSet<HTMLFormElement>();

/** 将全局布局尺寸接入样式草稿，并按主题与变体重算继承值。 */
export function initThemeLayout(form: HTMLFormElement): void {
  const root = form.querySelector<HTMLElement>("[data-np-theme-layout]");
  const field = form.querySelector<HTMLInputElement>('input[name="styleLayoutPatch"]');
  if (!root || !field || initialized.has(form)) return;
  initialized.add(form);
  const patch = field;

  const sidePadding = root.dataset["fallbackPadding"] || "0px";
  const defaults: LayoutValues = {
    contentSize: root.dataset["defaultContentSize"] ?? "", wideSize: root.dataset["defaultWideSize"] ?? "",
    "padding.top": "0px", "padding.bottom": "0px", "padding.left": sidePadding, "padding.right": sidePadding,
    blockGap: "1.2rem",
  };
  const base = {
    ...defaults,
    ...layoutValues(json(root.dataset["parentSettings"]), json(root.dataset["parentStyles"])),
    ...layoutValues(json(root.dataset["themeSettings"]), json(root.dataset["themeStyles"])),
  };
  const variations = new Map([...form.querySelectorAll<HTMLElement>("[data-font-variation]")].map((node) => [
    node.dataset["fontVariation"], layoutValues(json(node.dataset["settings"]), json(node.dataset["styles"])),
  ]));
  let inherited = base;
  let stored = fromStyles(json(form.dataset["npThemeStyles"]));
  let changes: LayoutValues = {};

  const options = root.querySelector<HTMLButtonElement>("button[data-np-layout-options]");
  const menu = root.querySelector<HTMLElement>("[data-np-layout-menu][popover]");
  const resetButtons = [...menu?.querySelectorAll<HTMLButtonElement>("button[data-np-layout-reset]") ?? []];
  const resetKeys = (button: HTMLButtonElement) => resetControls[button.dataset["npLayoutReset"] ?? ""] ?? [];
  const override = (key: LayoutKey) => changes[key] ?? stored[key] ?? "";
  const read = (key: LayoutKey) => override(key) || inherited[key] || "";

  const dimensionsRoot = root.querySelector<HTMLElement>("[data-np-block-dimensions]") ?? root;
  const dimensions = initDimensions(dimensionsRoot, {
    scope: () => "layout",
    supports: (key) => dimensionKeys.has(key),
    read: (key) => read(dimensionKeys.get(key)!),
    write: (updates) => {
      const values: LayoutValues = {};
      for (const [property, value] of Object.entries(updates)) {
        const key = dimensionKeys.get(property);
        if (key) values[key] = value;
      }
      commit(values);
    },
  });

  function render(resetRowModes = false): void {
    inherited = { ...base, ...variations.get(form.querySelector<HTMLInputElement>('input[name="variation"]:checked')?.value) };
    changes = readPatch(patch.value);
    dimensions(resetRowModes);
    for (const button of resetButtons) {
      button.disabled = !resetKeys(button).some(override);
      button.setAttribute("aria-disabled", String(button.disabled));
    }
  }

  function commit(updates: LayoutValues, resetRowModes = false): void {
    let changed = false;
    for (const key of layoutKeys) {
      const value = updates[key];
      if (value === undefined) continue;
      const baseline = stored[key] ?? "";
      const next = sameValue(value, baseline) || !baseline && sameValue(value, inherited[key] ?? "") ? undefined : value;
      if (next === changes[key]) continue;
      if (next === undefined) delete changes[key];
      else changes[key] = next;
      changed = true;
    }
    if (changed) patch.value = Object.keys(changes).length ? JSON.stringify(changes) : "";
    render(resetRowModes);
    if (changed) patch.dispatchEvent(new Event("change", { bubbles: true }));
  }

  if (options && menu) {
    const enabledButtons = () => resetButtons.filter((button) => !button.disabled);
    const close = () => {
      menu.hidePopover();
      options.focus({ preventScroll: true });
    };
    const open = (last = false) => {
      if (!menu.matches(":popover-open")) {
        (menu.showPopover as (options: { source: HTMLElement }) => void)({ source: options });
      }
      (enabledButtons().at(last ? -1 : 0) ?? menu).focus({ preventScroll: true });
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== "Escape" || event.isComposing || !menu.matches(":popover-open")) return;
      event.preventDefault();
      event.stopPropagation();
      close();
    };

    menu.addEventListener("beforetoggle", (event) => {
      options.setAttribute("aria-expanded", String((event as ToggleEvent).newState === "open"));
    });
    options.addEventListener("click", (event) => {
      event.preventDefault();
      if (menu.matches(":popover-open")) close();
      else open();
    });
    options.addEventListener("keydown", (event) => {
      escape(event);
      if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
      event.preventDefault();
      open(event.key === "ArrowUp");
    });
    menu.addEventListener("keydown", (event) => {
      escape(event);
      if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
      event.preventDefault();
      const items = enabledButtons();
      if (!items.length) return;
      const index = items.findIndex((button) => button === event.target);
      const next = event.key === "Home" ? 0 : event.key === "End" ? items.length - 1 :
        event.key === "ArrowDown" ? (index + 1) % items.length : (Math.max(0, index) + items.length - 1) % items.length;
      items[next]?.focus({ preventScroll: true });
    });
    for (const button of resetButtons) {
      button.tabIndex = -1;
      button.addEventListener("click", () => {
        if (button.disabled) return;
        commit(Object.fromEntries(resetKeys(button).filter(override).map((key) => [key, ""])), true);
        close();
      });
    }
  }

  const stopControlEvent = (event: Event) => {
    if ((event.target instanceof HTMLInputElement || event.target instanceof HTMLSelectElement) && !event.target.name) {
      event.stopPropagation();
    }
  };
  root.addEventListener("input", stopControlEvent);
  root.addEventListener("change", stopControlEvent);
  form.addEventListener("change", (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === "variation") render(true);
  });
  form.addEventListener("np:theme-style-sync", (event) => {
    if (!(event instanceof CustomEvent)) return;
    stored = fromStyles(record(event.detail)["styles"]);
    render(true);
  });
  render();
}

function layoutValues(settings: unknown, styles: unknown): LayoutValues {
  const layout = record(record(settings)["layout"]);
  const spacing = record(record(styles)["spacing"]);
  const padding = spacing["padding"];
  const values: LayoutValues = {};
  for (const key of layoutKeys) {
    const value = key === "contentSize" || key === "wideSize" ? layout[key] : key === "blockGap" ? spacing[key] :
      typeof padding === "string" ? padding : record(padding)[key.slice("padding.".length)];
    if (typeof value === "string" && value.trim()) values[key] = normalizeDimensionValue(value, key);
  }
  return values;
}

function fromStyles(source: unknown): LayoutValues {
  const data = record(source);
  return layoutValues(data["settings"], data["styles"]);
}

function readPatch(value: string): LayoutValues {
  const data = json(value);
  const changes: LayoutValues = {};
  for (const key of layoutKeys) {
    const value = data[key];
    if (typeof value === "string") changes[key] = normalizeDimensionValue(value, key);
  }
  return changes;
}

function sameValue(left: string, right: string): boolean {
  return left === right || zeroLength.test(left) && zeroLength.test(right);
}

function json(value: string | undefined): Record<string, unknown> {
  if (!value) return {};
  try { return record(JSON.parse(value)); }
  catch { return {}; }
}

function record(value: unknown): Record<string, unknown> {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : {};
}
