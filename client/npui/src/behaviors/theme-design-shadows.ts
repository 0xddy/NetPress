type Preset = { slug: string; name: string; value: string };
type Layer = { x: number; y: number; blur: number; spread: number; color: string; opacity: number; inset: boolean };
type Selection = { slug: string; builtin: boolean };

const MAX_PRESETS = 30;
const MAX_VALUE = 2048;
const SAMPLE = ".pg-design__shadow-sample";
const PROPERTIES = ["color", "opacity", "x", "y", "blur", "spread", "inset"] as const;
const NEW_LAYER: Layer = { x: 0, y: 4, blur: 8, spread: 0, color: "#000000", opacity: 20, inset: false };

/** 将主题阴影面板接入工作区的预览和撤销历史。 */
export function initThemeShadows(form: HTMLFormElement): void {
  const root = form.querySelector<HTMLElement>("[data-np-style-shadows]");
  if (!root) return;

  const hidden = root.querySelector<HTMLInputElement>('input[name="styleShadowPresets"]')!;
  const grid = root.querySelector<HTMLElement>("[data-np-shadow-custom]")!;
  const add = root.querySelector<HTMLButtonElement>("[data-np-shadow-add]")!;
  const editor = root.querySelector<HTMLElement>("[data-np-shadow-editor]")!;
  const fields = root.querySelector<HTMLElement>("[data-np-shadow-fields]")!;
  const preview = root.querySelector<HTMLElement>("[data-np-shadow-preview]")!;
  const rename = root.querySelector<HTMLInputElement>("[data-np-shadow-rename]")!;
  const layerList = root.querySelector<HTMLElement>("[data-np-shadow-layers]")!;
  const addLayer = root.querySelector<HTMLButtonElement>("[data-np-shadow-add-layer]")!;
  const raw = root.querySelector<HTMLElement>("[data-np-shadow-raw]")!;
  const rawValue = root.querySelector<HTMLElement>("[data-np-shadow-raw-value]")!;
  const cardTemplate = root.querySelector<HTMLTemplateElement>("[data-np-shadow-card-template]")!;
  const layerTemplate = root.querySelector<HTMLTemplateElement>("[data-np-shadow-layer-template]")!;
  const defaultCards = Array.from(root.querySelectorAll<HTMLButtonElement>("[data-np-shadow-default]"));
  const defaults = defaultCards.map((button) => ({
    slug: button.dataset["npShadowDefault"]!,
    name: button.querySelector("[data-np-shadow-name]")!.textContent ?? "",
    value: button.dataset["shadowValue"]!,
  }));
  let presets: Preset[] = [];
  let base = "[]";
  let useDefaults = true;
  let selected: Selection | undefined;
  let layers: Layer[] | undefined;

  const current = () => (selected?.builtin ? defaults : presets).find((preset) => preset.slug === selected?.slug);
  const activeCard = () => grid.querySelector<HTMLButtonElement>('[aria-pressed="true"]');

  function notifyOptions(): void {
    const options = new Map<string, Preset>();
    for (const preset of useDefaults ? [...defaults, ...presets] : presets) options.set(preset.slug, preset);
    form.dispatchEvent(new CustomEvent("np:theme-shadow-options", { detail: { presets: [...options.values()] } }));
  }

  function commit(): void {
    const json = JSON.stringify(presets);
    const value = json === base ? "" : json;
    if (hidden.value === value) return;
    hidden.value = value;
    hidden.dispatchEvent(new Event("change", { bubbles: true }));
    notifyOptions();
  }

  function renderCards(): void {
    grid.replaceChildren(...presets.map((preset) => {
      const button = cardTemplate.content.firstElementChild!.cloneNode(true) as HTMLButtonElement;
      button.dataset["npShadowPreset"] = preset.slug;
      button.querySelector("[data-np-shadow-name]")!.textContent = preset.name;
      setShadow(button.querySelector<HTMLElement>(SAMPLE), preset.value);
      return button;
    }));
    grid.hidden = presets.length === 0;
    add.disabled = presets.length >= MAX_PRESETS;
  }

  function renderSelection(): void {
    for (const button of [...defaultCards, ...grid.querySelectorAll<HTMLButtonElement>("[data-np-shadow-preset]")]) {
      const builtin = button.hasAttribute("data-np-shadow-default");
      const slug = button.dataset[builtin ? "npShadowDefault" : "npShadowPreset"];
      button.setAttribute("aria-pressed", String(selected?.builtin === builtin && selected.slug === slug));
    }
    const preset = current();
    editor.hidden = !preset;
    fields.hidden = !preset || selected?.builtin === true;
    setShadow(preview, preset?.value ?? "");
    layers = !fields.hidden && preset ? parseLayers(preset.value) : undefined;
    rename.value = preset?.name ?? "";
    rawValue.textContent = preset?.value ?? "";
    renderLayers();
  }

  function renderLayers(): void {
    const currentLayers = layers ?? [];
    layerList.replaceChildren(...currentLayers.map((layer, index) => {
      const fieldset = layerTemplate.content.firstElementChild!.cloneNode(true) as HTMLFieldSetElement;
      fieldset.dataset["npShadowLayer"] = String(index);
      fieldset.querySelector("[data-np-shadow-layer-number]")!.textContent = String(index + 1);
      for (const property of PROPERTIES) {
        const input = fieldset.querySelector<HTMLInputElement>(`[data-np-shadow-property="${property}"]`)!;
        setInput(input, layer[property]);
      }
      fieldset.querySelector<HTMLButtonElement>("[data-np-shadow-remove-layer]")!.disabled = currentLayers.length === 1;
      return fieldset;
    }));
    raw.hidden = layers !== undefined;
    addLayer.hidden = layers === undefined;
    updateLayerLimit();
  }

  function updateLayerLimit(): void {
    addLayer.disabled = !layers || formatLayers([...layers, NEW_LAYER]).length > MAX_VALUE;
  }

  function updateLayers(preset: Preset, next: Layer[], redraw: boolean): void {
    const value = formatLayers(next);
    layers = next;
    setShadow(preview, value);
    setShadow(activeCard()?.querySelector<HTMLElement>(SAMPLE), value);
    if (redraw) renderLayers();
    else updateLayerLimit();
    if (value === preset.value) return;
    preset.value = value;
    commit();
  }

  function focusLayer(index: number): void {
    layerList.querySelector<HTMLInputElement>(`[data-np-shadow-layer="${index}"] input`)?.focus();
  }

  function editLayer(event: Event, save: boolean): void {
    const input = event.target;
    const preset = current();
    if (!(input instanceof HTMLInputElement) || !preset || !layers) return;
    const property = PROPERTIES.find((key) => key === input.dataset["npShadowProperty"]);
    const index = Number(input.closest<HTMLElement>("[data-np-shadow-layer]")?.dataset["npShadowLayer"]);
    const layer = layers[index];
    if (!property || !layer) return;

    const nextLayer = { ...layer };
    if (property === "color") nextLayer.color = input.value;
    else if (property === "inset") nextLayer.inset = input.checked;
    else if (input.validity.valid && Number.isFinite(input.valueAsNumber)) nextLayer[property] = input.valueAsNumber;
    const next = layers.map((item, position) => position === index ? nextLayer : item);
    const value = formatLayers(next);
    const valid = value.length <= MAX_VALUE;
    if (save) {
      if (!valid || !input.validity.valid || nextLayer[property] === layer[property]) {
        setInput(input, layer[property]);
        setShadow(preview, preset.value);
        setShadow(activeCard()?.querySelector<HTMLElement>(SAMPLE), preset.value);
      } else {
        updateLayers(preset, next, false);
      }
    } else if (valid) {
      setShadow(preview, value);
      setShadow(activeCard()?.querySelector<HTMLElement>(SAMPLE), value);
    }
  }

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest("button") : null;
    if (!button || button.disabled) return;
    const builtin = button.dataset["npShadowDefault"];
    const slug = builtin ?? button.dataset["npShadowPreset"];
    if (slug) {
      selected = { slug, builtin: builtin !== undefined };
      renderSelection();
      return;
    }
    if (button === add) {
      const suffix = Array.from(crypto.getRandomValues(new Uint32Array(2)), (part) => part.toString(16).padStart(8, "0")).join("");
      const preset = { slug: `custom-shadow-${suffix}`, name: root.dataset["newName"]!, value: formatLayers([NEW_LAYER]) };
      presets.push(preset);
      selected = { slug: preset.slug, builtin: false };
      renderCards();
      renderSelection();
      rename.focus();
      rename.select();
      commit();
      return;
    }

    const preset = current();
    if (!preset || selected?.builtin) return;
    if (button.hasAttribute("data-np-shadow-delete")) {
      const index = presets.indexOf(preset);
      presets.splice(index, 1);
      const neighbor = presets[index] ?? presets[index - 1];
      selected = neighbor && { slug: neighbor.slug, builtin: false };
      renderCards();
      renderSelection();
      (activeCard() ?? add).focus();
      commit();
    } else if (button.hasAttribute("data-np-shadow-replace")) {
      updateLayers(preset, [{ ...NEW_LAYER }], true);
      focusLayer(0);
    } else if (button === addLayer && layers) {
      const index = layers.length;
      updateLayers(preset, [...layers, { ...NEW_LAYER }], true);
      focusLayer(index);
    } else if (button.hasAttribute("data-np-shadow-remove-layer") && layers && layers.length > 1) {
      const index = Number(button.closest<HTMLElement>("[data-np-shadow-layer]")?.dataset["npShadowLayer"]);
      updateLayers(preset, layers.filter((_, position) => position !== index), true);
      focusLayer(Math.min(index, layers.length - 1));
    }
  });

  rename.addEventListener("change", () => {
    const preset = current();
    if (!preset || selected?.builtin) return;
    const name = rename.value.trim().slice(0, 100) || preset.name;
    rename.value = name;
    if (name === preset.name) return;
    preset.name = name;
    const label = activeCard()?.querySelector("[data-np-shadow-name]");
    if (label) label.textContent = name;
    commit();
  });
  layerList.addEventListener("input", (event) => editLayer(event, false));
  layerList.addEventListener("change", (event) => editLayer(event, true));
  root.addEventListener("input", (event) => {
    if (event.target !== hidden) event.stopPropagation();
  });
  root.addEventListener("keydown", (event) => {
    const input = event.target;
    if (event.key !== "Enter" || event.isComposing || !(input instanceof HTMLInputElement) ||
      (input !== rename && input.type !== "number")) return;
    event.preventDefault();
    input.blur();
    input.focus();
  });

  function sync(styles: unknown): void {
    const shadow = record(record(record(styles)?.["settings"])?.["shadow"]);
    useDefaults = shadow?.["defaultPresets"] !== false;
    const stored = readPresets(shadow?.["presets"]);
    base = JSON.stringify(stored);
    const override = readJson(hidden.value);
    presets = Array.isArray(override) ? readPresets(override) : stored;
    if (!current()) selected = undefined;
    renderCards();
    renderSelection();
    notifyOptions();
  }

  form.addEventListener("np:theme-style-sync", (event) => {
    if (event instanceof CustomEvent) sync(record(event.detail)?.["styles"]);
  });
  sync(readJson(form.dataset["npThemeStyles"] ?? ""));
}

function readJson(value: string): unknown {
  try { return JSON.parse(value); } catch { return undefined; }
}

function record(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : undefined;
}

function readPresets(value: unknown): Preset[] {
  const presets = new Map<string, Preset>();
  if (Array.isArray(value)) {
    for (const raw of value) {
      const item = record(raw);
      const slug = item?.["slug"];
      const name = item?.["name"];
      const css = item?.["value"] ?? item?.["shadow"];
      if (typeof slug === "string" && /^[a-z0-9][a-z0-9-]*$/.test(slug) && typeof css === "string" && css) {
        presets.set(slug, { slug, name: typeof name === "string" && name.trim() ? name : slug, value: css });
      }
    }
  }
  return [...presets.values()];
}

function setInput(input: HTMLInputElement, value: Layer[keyof Layer]): void {
  if (typeof value === "boolean") input.checked = value;
  else input.value = String(value);
}

function setShadow(element: HTMLElement | null | undefined, value: string): void {
  if (element) {
    element.style.removeProperty("box-shadow");
    element.style.boxShadow = value;
  }
}

function formatLayers(layers: Layer[]): string {
  return layers.map(({ x, y, blur, spread, color, opacity, inset }) => {
    const red = Number.parseInt(color.slice(1, 3), 16);
    const green = Number.parseInt(color.slice(3, 5), 16);
    const blue = Number.parseInt(color.slice(5, 7), 16);
    const alpha = (opacity / 100).toFixed(8).replace(/0+$/, "").replace(/\.$/, "");
    return `${inset ? "inset " : ""}${x}px ${y}px ${blur}px ${spread}px rgba(${red}, ${green}, ${blue}, ${alpha})`;
  }).join(", ");
}

// 只有能映射到控件的值才分层，其他 CSS 原样保存。
function parseLayers(value: string): Layer[] | undefined {
  const groups: string[][] = [[]];
  let end = 0;
  for (const match of value.matchAll(/\s+|,|[^\s(),]+(?:\([^()]*\))?/gy)) {
    const token = match[0];
    end = match.index + token.length;
    if (token === ",") groups.push([]);
    else if (token.trim()) groups.at(-1)!.push(token);
  }
  if (end !== value.length) return undefined;

  const layers: Layer[] = [];
  for (const tokens of groups) {
    const lengths: number[] = [];
    let inset = false;
    let color: Pick<Layer, "color" | "opacity"> | undefined;
    for (const token of tokens) {
      const length = /^([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?)(px)?$/i.exec(token);
      if (length && (length[2] || Number(length[1]) === 0) && Number.isFinite(Number(length[1]))) {
        lengths.push(Number(length[1]));
      } else if (token.toLowerCase() === "inset" && !inset) {
        inset = true;
      } else if (color || !(color = parseColor(token))) {
        return undefined;
      }
    }
    const [x, y, blur = 0, spread = 0] = lengths;
    if (x === undefined || y === undefined || lengths.length > 4 || blur < 0 || !color) return undefined;
    layers.push({ x, y, blur, spread, inset, ...color });
  }
  return layers;
}

function parseColor(value: string): Pick<Layer, "color" | "opacity"> | undefined {
  const hex = /^#([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$/i.exec(value)?.[1]?.toLowerCase();
  if (hex) {
    const expanded = hex.length < 5 ? [...hex].map((digit) => digit.repeat(2)).join("") : hex;
    const alpha = expanded.length === 8 ? Number.parseInt(expanded.slice(6), 16) / 255 : 1;
    return { color: `#${expanded.slice(0, 6)}`, opacity: Number((alpha * 100).toFixed(6)) };
  }

  const rgb = /^rgba?\(\s*(\d{1,3})(?:\s*,\s*|\s+)(\d{1,3})(?:\s*,\s*|\s+)(\d{1,3})(?:\s*[,/]\s*(\d+(?:\.\d+)?|\.\d+)(%)?)?\s*\)$/i.exec(value);
  if (!rgb) return undefined;
  const channels = rgb.slice(1, 4).map(Number);
  const opacity = Number(rgb[4] ?? "1") * (rgb[5] ? 1 : 100);
  if (channels.some((channel) => channel > 255) || opacity > 100) return undefined;
  const color = `#${channels.map((channel) => channel.toString(16).padStart(2, "0")).join("")}`;
  return { color, opacity: Number(opacity.toFixed(6)) };
}
