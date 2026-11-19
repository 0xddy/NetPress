import { effectivePresetId } from "./theme-design-presets";

type Json = Record<string, unknown>;
export type Face = { weight: number; maxWeight: number; style: string };
type Size = { slug: string; label: string; short: string; value: string };

const properties = [
  "fontSize", "fontWeight", "fontStyle", "lineHeight", "letterSpacing", "textAlign", "textTransform", "textDecoration",
] as const;
type Property = typeof properties[number];

const sizePrefix = "var:preset|font-size|";
const targets = new Set(["text", "link", "heading", "caption", "button", "h1", "h2", "h3", "h4", "h5", "h6"]);
const initialized = new WeakSet<HTMLFormElement>();

export function initThemeTypography(form: HTMLFormElement, signal: AbortSignal): void {
  const panel = form.querySelector<HTMLElement>("[data-np-theme-fonts]");
  const controls = panel?.querySelector<HTMLElement>("[data-np-theme-typography]");
  const field = form.querySelector<HTMLInputElement>('input[name="styleTypographyPatch"]');
  if (!panel || !controls || !field || initialized.has(form)) return;
  const fonts = panel;
  const root = controls;
  const patch = field;
  initialized.add(form);

  const control = <T extends HTMLElement>(name: string) => root.querySelector<T>(`[data-typography-${name}]`)!;
  const unit = (name: string) => root.querySelector<HTMLSelectElement>(`[data-typography-unit="${name}"]`)!;
  const options = control<HTMLButtonElement>("options");
  const menu = control("menu");
  const reset = control<HTMLButtonElement>("reset");
  const color = control<HTMLButtonElement>("color");
  const sizeMode = control<HTMLButtonElement>("size-mode");
  const sizePills = control("size-presets");
  const sizeSelect = control<HTMLSelectElement>("size-select");
  const sizeCustom = control("size-custom");
  const sizeNumber = control<HTMLInputElement>("size-number");
  const sizeRange = control<HTMLInputElement>("size-range");
  const sizeUnit = unit("size-unit");
  const lineHeight = control<HTMLInputElement>("line-height");
  const spacing = control<HTMLInputElement>("letter-spacing");
  const spacingUnit = unit("spacing-unit");
  const appearance = control<HTMLSelectElement>("appearance");
  const fields = [...root.querySelectorAll<HTMLElement>("[data-typography-field]")];
  const menuItems = [...menu.querySelectorAll<HTMLElement>("[data-typography-menu-item]")];
  const buttons = [...root.querySelectorAll<HTMLButtonElement>("[data-typography-choice]")];
  const weights = typographyWeights(root);
  const tokenSizes = typographySizes(root);
  const defaultLabel = root.dataset["default"] ?? "";
  const fontPatch = form.querySelector<HTMLInputElement>('input[name="styleFontPatch"]');
  const colorPatch = form.querySelector<HTMLInputElement>('input[name="styleElementColorPatch"]');
  const presetPatch = form.querySelector<HTMLInputElement>('input[name="styleFontSizePresets"]');
  const parent = { styles: json(fonts.dataset["parentStyles"]), settings: json(fonts.dataset["parentSettings"]) };
  const theme = { styles: json(fonts.dataset["themeStyles"]), settings: json(fonts.dataset["themeSettings"]) };
  const variations = new Map([...fonts.querySelectorAll<HTMLElement>("[data-font-variation]")].map((item) => [
    item.dataset["fontVariation"], { styles: json(item.dataset["styles"]), settings: json(item.dataset["settings"]) },
  ]));

  let target = "";
  let faces: Face[] = [];
  let stored: Json = {};
  let sizes: Size[] = [];
  let sizeOptions = "";
  let customMode: boolean | undefined;
  let blankSizeUnit = "px";
  let blankSpacingUnit = "px";

  function variation() {
    return variations.get(effectivePresetId(form, "typography"));
  }

  function initialValue(property: Property, scope = target): string {
    return styleValue(variation()?.styles, scope, property) ||
      styleValue(theme.styles, scope, property) || styleValue(parent.styles, scope, property);
  }

  function storedValue(property: Property, scope = target): string {
    return styleValue(stored["styles"], scope, property);
  }

  function explicitValue(property: Property, scope = target): string {
    return scalar(read(json(patch.value), scope, property)) ?? storedValue(property, scope);
  }

  function value(property: Property, scope = target): string {
    return explicitValue(property, scope) || initialValue(property, scope);
  }

  function assign(updates: Partial<Record<Property, string>>): boolean {
    const data = json(patch.value);
    const changes = { ...record(data[target]) };
    for (const [key, next] of Object.entries(updates)) {
      const property = key as Property;
      const baseline = storedValue(property);
      if (sameValue(property, next, baseline) || (!baseline && sameValue(property, next, initialValue(property)))) {
        delete changes[property];
      } else {
        changes[property] = next;
      }
    }
    if (Object.keys(changes).length) data[target] = changes;
    else delete data[target];
    const before = patch.value;
    patch.value = Object.keys(data).length ? JSON.stringify(data) : "";
    return patch.value !== before;
  }

  function notify(): void {
    patch.dispatchEvent(new Event("input", { bubbles: true }));
    patch.dispatchEvent(new Event("change", { bubbles: true }));
  }

  function commit(updates: Partial<Record<Property, string>>): void {
    if (assign(updates)) notify();
    else render();
  }

  function sizeValue(raw: string): string {
    const slug = presetSlug(raw);
    return slug ? sizes.find((item) => item.slug === slug)?.value ?? "" : raw;
  }

  function renderSize(): void {
    const raw = value("fontSize");
    const slug = presetSlug(raw);
    const custom = customMode ?? Boolean(raw && !slug || !sizes.length);
    const modeLabel = root.dataset[custom ? "usePreset" : "customSize"] ?? "";
    sizeMode.setAttribute("aria-label", modeLabel);
    sizeMode.setAttribute("aria-pressed", String(custom));
    sizeMode.title = modeLabel;
    sizeMode.disabled = !sizes.length;
    sizeCustom.hidden = !custom;
    sizePills.hidden = custom || sizes.length > 5;
    sizeSelect.hidden = custom || sizes.length <= 5;
    const nextOptions = JSON.stringify(sizes.map(({ slug, label, short }) => [slug, label, short]));
    if (sizeOptions !== nextOptions) {
      sizeOptions = nextOptions;
      const focused = sizePills.contains(document.activeElement);
      sizeSelect.replaceChildren(new Option(defaultLabel, ""), ...sizes.map((item) => new Option(item.label, item.slug)));
      sizePills.replaceChildren(...sizes.map((item) => {
        const button = document.createElement("button");
        button.type = "button";
        button.value = item.slug;
        button.dataset["typographyPreset"] = "";
        button.setAttribute("role", "radio");
        button.setAttribute("aria-label", item.label);
        button.title = item.label;
        button.textContent = item.short;
        return button;
      }));
      if (focused) (sizePills.hidden ? sizeSelect : sizePills.querySelector("button"))?.focus();
    }
    sizeSelect.value = sizes.some((item) => item.slug === slug) ? slug : "";
    for (const [index, button] of [...sizePills.querySelectorAll("button")].entries()) {
      button.setAttribute("aria-checked", String(button.value === slug));
      button.tabIndex = button.value === slug || !sizeSelect.value && index === 0 ? 0 : -1;
    }
    if (custom) {
      const length = lengthParts(sizeValue(raw), true);
      sizeNumber.value = length?.amount ?? "";
      sizeUnit.value = length && length.unit !== "%" ? length.unit : blankSizeUnit;
      const max = sizeUnit.value === "px" || sizeUnit.value === "vw" || sizeUnit.value === "vh" ? 100 : 10;
      const amount = Number(sizeNumber.value);
      sizeRange.max = String(Math.max(max, Math.ceil(amount)));
      sizeRange.value = String(amount || (sizeUnit.value === "px" ? 16 : 1));
    }
  }

  function renderAppearance(): void {
    const weight = explicitValue("fontWeight");
    const fontStyle = explicitValue("fontStyle");
    const currentWeight = weight || value("fontWeight") || "400";
    const currentStyle = fontStyle || value("fontStyle") || "normal";
    const selected = weight || fontStyle
      ? `${currentWeight === "normal" ? "400" : currentWeight === "bold" ? "700" : currentWeight}:${currentStyle}`
      : "";
    const choices = typographyAppearances(weights, faces, ["normal", "italic", "oblique"], selected, root.dataset);
    if (selected && !choices.has(selected)) choices.set(selected, `${currentWeight} ${currentStyle}`);
    appearance.replaceChildren(new Option(defaultLabel, ""), ...[...choices].map(([key, label]) => new Option(label, key)));
    appearance.value = selected;
  }

  function hasOverrides(): boolean {
    if (properties.some((property) => supported(target, property) && Boolean(explicitValue(property)))) return true;
    const node = styleNode(stored["styles"], target);
    const font = scalar(read(json(fontPatch?.value), target)) ?? styleValue(stored["styles"], target, "fontFamily");
    if (font) return true;
    const pending = read(json(colorPatch?.value), target);
    const direct = record(node["color"]);
    const hover = record(node[":hover"]);
    const hoverColor = record(hover["color"]);
    const channels = target === "text" || target === "caption" ? ["text"] :
      target === "link" ? ["text", "hoverText"] : ["text", "background", "gradient"];
    return channels.some((channel) => {
      const existing = channel === "text" ? direct["text"] ?? node["color"] :
        channel === "hoverText" ? hoverColor["text"] ?? hover["color"] : direct[channel] ?? node[channel];
      return Boolean(scalar(read(pending, channel)) ?? scalar(existing));
    });
  }

  function render(): void {
    if (!target) return;
    for (const field of fields) field.hidden = !supported(target, field.dataset["typographyField"]!);
    for (const item of menuItems) item.hidden = !supported(target, item.dataset["typographyMenuItem"]!);
    reset.disabled = !hasOverrides();
    sizes = availableTypographySizes(tokenSizes, [parent.settings, theme.settings, variation()?.settings], stored["settings"], presetPatch?.value);
    renderSize();
    renderAppearance();
    const line = value("lineHeight");
    lineHeight.value = /^\d*(?:\.\d+)?$/.test(line) ? line : "";
    lineHeight.placeholder = target === "link" ? "1.5" : "";
    const letter = lengthParts(value("letterSpacing"));
    spacing.value = letter?.amount ?? "";
    spacingUnit.value = letter?.unit ?? blankSpacingUnit;
    for (const button of buttons) {
      button.setAttribute("aria-pressed", String(button.value === value(button.dataset["typographyChoice"] as Property)));
    }
    renderSamples();
  }

  function renderSamples(): void {
    for (const sample of fonts.querySelectorAll<HTMLElement>("[data-font-sample], [data-fonts-element-sample]")) {
      const scope = sample.dataset["fontSample"] ?? target;
      for (const property of properties) {
        let current = value(property, scope);
        if (!current && /^h[1-6]$/.test(scope)) current = value(property, "heading");
        sample.style[property] = property === "fontSize" ? sizeValue(current) : current;
      }
      if (sample.hasAttribute("data-fonts-element-sample")) {
        sample.style.justifyItems = value("textAlign") === "left" ? "start" : value("textAlign") === "right" ? "end" : "";
      }
    }
  }

  function closeMenu(refocus = false): void {
    if (menu.hidden) return;
    menu.hidden = true;
    options.setAttribute("aria-expanded", "false");
    if (refocus) options.focus();
  }

  function toggleMenu(): void {
    if (!menu.hidden) {
      closeMenu(true);
      return;
    }
    menu.hidden = false;
    options.setAttribute("aria-expanded", "true");
    (menuItems.find((item) => !item.hidden) ?? menu).focus({ preventScroll: true });
  }

  function choosePreset(slug: string): void {
    if (slug === presetSlug(value("fontSize"))) return;
    commit({ fontSize: slug ? sizePrefix + slug : "" });
  }

  function commitNumber(input: HTMLInputElement, property: Property, min: number, max: number, suffix = ""): void {
    if (input.validity.badInput) {
      render();
      return;
    }
    const amount = input.valueAsNumber;
    if (!input.value) commit({ [property]: "" });
    else if (Number.isFinite(amount)) {
      const rounded = Number(Math.min(max, Math.max(min, amount)).toFixed(4));
      commit({ [property]: String(rounded) + suffix });
    }
  }

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button") : null;
    if (!button || !target) return;
    if (button === options) toggleMenu();
    if (button === color) form.dispatchEvent(new CustomEvent("np:theme-open-element-color", { detail: { target, anchor: color } }));
    if (button === reset) {
      const updates = Object.fromEntries(properties.filter((property) => supported(target, property)).map((property) => [property, ""]));
      const changed = assign(updates);
      form.dispatchEvent(new CustomEvent("np:theme-reset-typography-target", { detail: { target } }));
      if (changed) notify();
      customMode = undefined;
      closeMenu(true);
      render();
    }
    if (button === sizeMode) {
      customMode = sizeCustom.hidden;
      renderSize();
    }
    if (button.hasAttribute("data-typography-preset")) choosePreset(button.value);
    const choice = button.dataset["typographyChoice"] as Property | undefined;
    if (choice) commit({ [choice]: value(choice) === button.value ? "" : button.value });
    const step = button.dataset["typographyLineStep"];
    if (step) {
      const next = (lineHeight.valueAsNumber || 1.5) + Number(step);
      lineHeight.value = String(next);
      commitNumber(lineHeight, "lineHeight", 0.1, 20);
    }
  });

  root.addEventListener("change", (event) => {
    const field = event.target;
    if (field === sizeSelect) choosePreset(sizeSelect.value);
    if (field === appearance) {
      const [fontWeight = "", fontStyle = ""] = appearance.value.split(":");
      commit({ fontWeight, fontStyle });
    }
    if (field === sizeUnit) blankSizeUnit = sizeUnit.value;
    if (field === spacingUnit) blankSpacingUnit = spacingUnit.value;
    if (field === sizeNumber || field === sizeRange || field === sizeUnit && sizeNumber.value) {
      commitNumber(field === sizeRange ? sizeRange : sizeNumber, "fontSize", 0.1, 1000, sizeUnit.value);
    }
    if (field === spacing || field === spacingUnit && spacing.value) commitNumber(spacing, "letterSpacing", -1000, 1000, spacingUnit.value);
    if (field === lineHeight) commitNumber(lineHeight, "lineHeight", 0.1, 20);
  });
  sizeRange.addEventListener("input", () => { sizeNumber.value = sizeRange.value; });

  root.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && !menu.hidden) {
      event.preventDefault();
      event.stopPropagation();
      closeMenu(true);
    }
    if (!menu.hidden && event.target instanceof HTMLElement && menu.contains(event.target)) {
      const items = menuItems.filter((item) => !item.hidden);
      if (!reset.disabled) items.push(reset);
      const index = items.indexOf(event.target);
      const next = event.key === "Home" ? 0 : event.key === "End" ? items.length - 1 :
        event.key === "ArrowDown" ? (index + 1) % items.length :
        event.key === "ArrowUp" ? (index + items.length - 1) % items.length : -1;
      if (next >= 0) {
        event.preventDefault();
        items[next]?.focus();
      }
    }
    if (event.key === "Enter" && event.target instanceof HTMLInputElement && event.target.type === "number") {
      event.preventDefault();
      event.target.dispatchEvent(new Event("change", { bubbles: true }));
    }
    if (!(event.target instanceof HTMLButtonElement) || !sizePills.contains(event.target)) return;
    const list = [...sizePills.querySelectorAll("button")];
    const index = list.indexOf(event.target);
    const rtl = getComputedStyle(sizePills).direction === "rtl";
    const offsets: Record<string, number> = { ArrowLeft: rtl ? 1 : -1, ArrowRight: rtl ? -1 : 1, ArrowUp: -1, ArrowDown: 1 };
    const offset = offsets[event.key];
    const next = event.key === "Home" ? 0 : event.key === "End" ? list.length - 1 :
      offset === undefined ? -1 : (index + offset + list.length) % list.length;
    if (next < 0) return;
    event.preventDefault();
    const button = list[next]!;
    choosePreset(button.value);
    button.focus();
  });

  document.addEventListener("click", (event) => {
    if (event.target instanceof Node && !menu.contains(event.target) && !options.contains(event.target)) closeMenu();
  }, { signal });
  menu.addEventListener("focusout", (event) => {
    if (event.relatedTarget instanceof Node && !menu.contains(event.relatedTarget) && !options.contains(event.relatedTarget)) closeMenu();
  });
  form.addEventListener("np:theme-typography-target", (event) => {
    const next = (event as CustomEvent<{ target: string; faces: Face[] }>).detail;
    if (!targets.has(next.target)) return;
    if (target !== next.target) {
      customMode = undefined;
      blankSizeUnit = blankSpacingUnit = "px";
      closeMenu();
    }
    target = next.target;
    faces = next.faces;
    render();
  });
  form.addEventListener("np:theme-style-sync", (event) => {
    stored = record((event as CustomEvent<{ styles: unknown }>).detail.styles);
    customMode = undefined;
    blankSizeUnit = blankSpacingUnit = "px";
    render();
  });
  form.addEventListener("input", (event) => {
    if (event.target === presetPatch || event.target === patch) render();
    if (event.target === fontPatch || event.target === colorPatch) reset.disabled = !hasOverrides();
  });
  form.addEventListener("change", (event) => {
    if (!(event.target instanceof HTMLInputElement) || event.target.name !== "variation") return;
    customMode = undefined;
    render();
  });
}

function supported(target: string, property: string): boolean {
  if (property === "fontSize") return target !== "heading";
  if (property === "letterSpacing" || property === "textTransform") return target !== "link";
  if (property === "textDecoration") return target === "link";
  return true;
}

function styleNode(styles: unknown, target: string): Json {
  return record(target === "text" ? styles : read(styles, "elements", target));
}

function styleValue(styles: unknown, target: string, property: string): string {
  const node = styleNode(styles, target);
  return scalar(read(node, "typography", property) ?? node[property]) ?? "";
}

function sameValue(property: Property, first: string, second: string): boolean {
  const slug = property === "fontSize" ? presetSlug(first) : "";
  return first === second || Boolean(slug && slug === presetSlug(second));
}

export function presetSlug(value: string): string {
  return /^(?:var:preset\|font-size\|([\w-]+)|var\(--(?:np-font-size-|wp--preset--font-size--)([\w-]+)\))$/
    .exec(value)?.slice(1).find(Boolean) ?? "";
}

export function lengthParts(value: string, clamp = false): { amount: string; unit: string } | undefined {
  // 主题流式字号使用最大字号作为手动输入的起点。
  const source = clamp && value.startsWith("clamp(") ? value.slice(value.lastIndexOf(",") + 1, -1).trim() : value;
  const match = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(rem|em|px|vw|vh|%)?$/.exec(source);
  return match ? { amount: match[1]!, unit: match[2] ?? "px" } : undefined;
}

/** 读取组件服务端传来的字号预设元数据。 */
export function typographySizes(root: HTMLElement): Size[] {
  return [...root.querySelectorAll<HTMLElement>("[data-typography-size-source]")].map((item) => {
    const slug = item.dataset["typographySizeSource"]!;
    const label = item.dataset["label"] || slug;
    return { slug, label, short: item.dataset["short"] || label, value: item.dataset["size"] ?? "" };
  });
}

/** 按主题层、已保存样式和当前草稿合并字号。 */
export function availableTypographySizes(tokenSizes: Size[], layers: unknown[], stored: unknown, patch?: string): Size[] {
  const available = new Map(tokenSizes.map((item) => [item.slug, item]));
  const pending = json(patch);
  const themePatch = record(pending["theme"]);
  const custom = pending["custom"];
  const storedSizes = read(stored, "typography", "fontSizes");
  const source = [...layers.map((layer) => read(layer, "typography", "fontSizes")), storedSizes, custom];
  for (const entries of source) {
    if (!Array.isArray(entries)) continue;
    for (const entry of entries) {
      const slug = scalar(read(entry, "slug"));
      const size = scalar(read(entry, "size")) || scalar(read(entry, "value"));
      if (!slug || !size) continue;
      if (entries === storedSizes && (themePatch[slug] === null || Array.isArray(custom) && slug.startsWith("np-size-"))) continue;
      const old = available.get(slug);
      const label = old?.label || scalar(read(entry, "name")) || slug;
      available.set(slug, { slug, value: size, label, short: old?.short || label });
    }
  }
  for (const [slug, entry] of Object.entries(themePatch)) {
    const previous = available.get(slug);
    const size = scalar(read(entry, "size"));
    if (previous && size) available.set(slug, { ...previous, value: size });
  }
  return [...available.values()];
}

type Weight = { number: number; label: string };

/** 读取本地化字重名称。 */
export function typographyWeights(root: HTMLElement): Weight[] {
  return [...root.querySelectorAll<HTMLElement>("[data-typography-weight]")].map((item) => ({
    number: Number(item.dataset["typographyWeight"]), label: item.dataset["label"] ?? "",
  }));
}

/** 根据当前字体的已启用字形生成字重和样式选项。 */
export function typographyAppearances(weights: Weight[], faces: Face[], styles: string[], selected: string, labels: DOMStringMap): Map<string, string> {
  const choices = new Map<string, string>();
  const normal = faces.filter((face) => face.style === "normal");
  for (const style of styles) {
    const matching = faces.filter((face) => face.style === style);
    // 缺少斜体资源时，浏览器可由普通字形合成斜体。
    const members = style === "italic" && !matching.length ? normal : matching;
    for (const { number, label } of weights) {
      const key = `${number}:${style}`;
      if (key !== selected && faces.length && !members.some((face) => face.weight <= number && number <= face.maxWeight)) continue;
      if (style === "oblique" && !members.length && key !== selected) continue;
      choices.set(key, style === "normal" ? label : (labels[style] ?? "{0}").replace("{0}", label));
    }
  }
  return choices;
}

export function json(value: string | undefined): Json {
  try { return record(JSON.parse(value ?? "")); } catch { return {}; }
}

export function read(value: unknown, ...path: string[]): unknown {
  for (const key of path) value = record(value)[key];
  return value;
}

function record(value: unknown): Json {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Json : {};
}

export function scalar(value: unknown): string | undefined {
  return typeof value === "string" || typeof value === "number" && Number.isFinite(value) ? String(value) : undefined;
}
