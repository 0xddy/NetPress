import { changeStyleScreen } from "./site-style-motion";

type Preset = { slug: string; name: string; value: string };
type Layer = { x: number; y: number; blur: number; spread: number; color: string; opacity: number; inset: boolean };
type Group = "default" | "theme" | "custom";
type Selection = { group: Group; slug: string };

const GROUPS = ["default", "theme", "custom"] as const;
const MAX_PRESETS = 30;
const MAX_VALUE = 2048;
const PROPERTIES = ["color", "opacity", "x", "y", "blur", "spread", "inset"] as const;
const NEW_LAYER: Layer = { x: 6, y: 6, blur: 9, spread: 0, color: "#000000", opacity: 20, inset: false };
const NEW_VALUE = "6px 6px 9px rgba(0, 0, 0, 0.2)";

/** 将阴影预设内页接入样式工作区的 URL、预览和撤销历史。 */
export function initThemeShadows(form: HTMLFormElement): void {
  const panel = form.querySelector<HTMLElement>("[data-np-style-shadows]");
  if (!panel) return;
  const root = panel;

  const findOptional = <T extends HTMLElement = HTMLElement>(name: string) => root.querySelector<T>(`[data-np-shadow-${name}]`);
  const find = <T extends HTMLElement = HTMLElement>(name: string) => findOptional<T>(name)!;
  const hidden = root.querySelector<HTMLInputElement>('input[name="styleShadowPresets"]')!;
  const detail = form.querySelector<HTMLInputElement>('input[name="styleDetail"]');
  const overview = find("overview");
  const editor = find("editor");
  const title = find("title");
  const preview = find("preview");
  const raw = find("raw");
  const rawValue = find("raw-value");
  const reset = find<HTMLButtonElement>("reset");
  const limit = find("limit");
  const add = find<HTMLButtonElement>("add");
  const addLayer = find<HTMLButtonElement>("add-layer");
  const detailMenu = find<HTMLButtonElement>("detail-menu");
  const customMenu = root.querySelector<HTMLButtonElement>("#np-shadow-custom-menu")!;
  const renameAction = find("rename-action");
  const deleteAction = find("delete");
  const layerList = find("layers");
  const layerPanel = find("layer-panel");
  const rowTemplate = find<HTMLTemplateElement>("row-template");
  const layerTemplate = find<HTMLTemplateElement>("layer-template");
  const dialog = find<HTMLDialogElement>("dialog");
  const dialogTitle = find("dialog-title");
  const nameField = find("name-field");
  const nameInput = find<HTMLInputElement>("rename");
  const saveName = find<HTMLButtonElement>("save-name");
  const confirm = find("confirm");
  const cancel = find("cancel");
  const defaultNodes = [...root.querySelectorAll<HTMLElement>("[data-np-shadow-default]")];
  const defaults = defaultNodes.map((item) => ({
    slug: item.dataset["npShadowDefault"]!,
    name: item.dataset["name"]!,
    value: item.dataset["value"]!,
  }));
  const settings = [readJson(root.dataset["parentShadow"]), readJson(root.dataset["themeShadow"])];
  const variations = new Map([...root.querySelectorAll<HTMLElement>("[data-np-shadow-variation]")]
    .map((item) => [item.dataset["npShadowVariation"], readJson(item.dataset["settings"])]));
  const message = (key: string, value: string | number) => root.dataset[key]!.replace("{0}", () => String(value));

  let styles: unknown;
  let presets: Preset[] = [];
  let base = "[]";
  let useDefaults = true;
  let theme: Preset[] = [];
  let selected: Selection | undefined;
  let layers: Layer[] | undefined;
  let layerOpener: HTMLButtonElement | undefined;
  let dialogAction: "rename" | "delete" | "clear" | undefined;
  let dialogOpener: HTMLButtonElement | undefined;

  function origin(selection: Selection): Preset | undefined {
    if (selection.group === "custom") return undefined;
    return (selection.group === "theme" ? theme : defaults).find((item) => item.slug === selection.slug);
  }

  function hasOrigin(preset: Preset): boolean {
    return [...defaults, ...theme].some((item) => item.slug === preset.slug);
  }

  function entries(group: Group): Preset[] {
    if (group === "custom") return presets.filter((preset) => !hasOrigin(preset));
    if (group === "theme") return theme;
    return useDefaults ? defaults.filter((preset) => !theme.some((item) => item.slug === preset.slug)) : [];
  }

  function current(): Preset | undefined {
    const entry = selected && entries(selected.group).find((item) => item.slug === selected?.slug);
    return entry && (presets.find((item) => item.slug === entry.slug) ?? entry);
  }

  function notifyOptions(): void {
    const options = new Map([...entries("default"), ...theme].map((preset) => [preset.slug, preset]));
    for (const preset of presets) {
      const original = options.get(preset.slug);
      options.set(preset.slug, original ? { ...preset, name: original.name } : preset);
    }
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

  function renderList(): void {
    for (const group of GROUPS) {
      const section = find(`group="${group}"`);
      const list = section.querySelector("ul")!;
      const items = entries(group);
      list.replaceChildren(...items.map((preset) => {
        const row = rowTemplate.content.firstElementChild!.cloneNode(true) as HTMLLIElement;
        row.querySelector("button")!.dataset["npShadowOpen"] = `edit/${group}/${preset.slug}`;
        row.querySelector("[data-np-shadow-name]")!.textContent = preset.name;
        return row;
      }));
      section.hidden = group !== "custom" && items.length === 0;
      list.hidden = items.length === 0;
    }
    customMenu.hidden = entries("custom").length === 0;
    add.disabled = presets.length >= MAX_PRESETS;
  }

  function isAtLimit(preset: Preset): boolean {
    return presets.length >= MAX_PRESETS && !presets.some((item) => item.slug === preset.slug);
  }

  function paintLayer(row: HTMLElement, layer: Layer): void {
    row.querySelector("[data-np-shadow-layer-name]")!.textContent = root.dataset[layer.inset ? "innerLabel" : "dropLabel"]!;
    row.toggleAttribute("data-shadow-inset", layer.inset);
  }

  function renderDetail(preset: Preset): void {
    const custom = selected!.group === "custom";
    const inherited = origin(selected!);
    title.textContent = inherited?.name ?? preset.name;
    reset.hidden = custom;
    reset.disabled = !presets.some((item) => item.slug === preset.slug) || inherited?.value === preset.value;
    renameAction.hidden = !custom;
    deleteAction.hidden = !custom;
    setShadow(preview, preset.value);
    layers = parseLayers(preset.value);
    renderLayers(preset);
  }

  function renderLayers(preset: Preset): void {
    layerList.replaceChildren(...(layers ?? []).map((layer, index) => {
      const row = layerTemplate.content.firstElementChild!.cloneNode(true) as HTMLLIElement;
      row.dataset["npShadowLayer"] = String(index);
      row.querySelector("button")!.id = `np-shadow-layer-${index}`;
      row.querySelector<HTMLButtonElement>("[data-np-shadow-remove-layer]")!.hidden = layers!.length <= 1;
      paintLayer(row, layer);
      return row;
    }));
    layerList.hidden = !layers;
    raw.hidden = Boolean(layers);
    rawValue.textContent = preset.value;
    find<HTMLButtonElement>("replace").disabled = isAtLimit(preset);
    addLayer.hidden = !layers;
    updateLayerLimit(preset);
  }

  function updateLayerLimit(preset: Preset): void {
    const full = isAtLimit(preset);
    limit.hidden = !full;
    addLayer.disabled = full || !layers || formatLayers([...layers, NEW_LAYER]).length > MAX_VALUE;
  }

  function updateLayers(preset: Preset, next: Layer[], redraw: boolean): void {
    const value = formatLayers(next);
    const index = presets.findIndex((item) => item.slug === preset.slug);
    if (isAtLimit(preset) || value.length > MAX_VALUE || value === preset.value) return;
    const updated = { ...preset, name: origin(selected!)?.name ?? preset.name, value };
    if (index < 0) presets.push(updated);
    else presets[index] = updated;
    layers = next;
    setShadow(preview, value);
    reset.disabled = origin(selected!)?.value === value;
    if (redraw) renderLayers(updated);
    else updateLayerLimit(updated);
    commit();
  }

  function closePanels(): void {
    for (const panel of root.querySelectorAll<HTMLElement>(":popover-open")) panel.hidePopover();
    if (dialog.open) dialog.close();
  }

  function announce(route: string, replace: boolean): void {
    form.dispatchEvent(new CustomEvent("np:theme-style-detail", { detail: { detail: route, replace } }));
  }

  function open(route: string, updateHistory: boolean, focus: boolean, replace = false): void {
    closePanels();
    const last = selected;
    const match = /^edit\/(default|theme|custom)\/([a-z0-9][a-z0-9-]{0,63})$/.exec(route);
    selected = match ? { group: match[1] as Group, slug: match[2]! } : undefined;
    const preset = current();
    editor.hidden = !preset;
    overview.hidden = Boolean(preset);
    if (preset) {
      renderDetail(preset);
      if (focus) title.focus({ preventScroll: true });
    } else {
      selected = undefined;
      if (last) renderList();
      if (focus && !root.closest("[hidden]")) {
        const previous = last && findOptional<HTMLButtonElement>(`open="edit/${last.group}/${last.slug}"`);
        (previous ?? add).focus({ preventScroll: true });
      }
    }
    if (updateHistory || route && !preset) announce(preset ? route : "", replace || !updateHistory);
  }

  function navigate(route: string, replace = false): void {
    changeStyleScreen(form, !route, () => open(route, true, true, replace));
  }

  function addPreset(): void {
    let index = 1;
    const occupied = new Set([...defaults, ...theme, ...presets].map((item) => item.slug));
    while (occupied.has(`shadow-${index}`)) index++;
    presets.push({ slug: `shadow-${index}`, name: message("newName", index), value: NEW_VALUE });
    renderList();
    if (add.disabled) customMenu.focus();
    commit();
  }

  function showLayer(button: HTMLButtonElement): void {
    const row = button.closest<HTMLElement>("[data-np-shadow-layer]")!;
    const layer = layers?.[Number(row.dataset["npShadowLayer"])];
    if (!layer) return;
    if (layerOpener === button && layerPanel.matches(":popover-open")) {
      layerPanel.hidePopover();
      return;
    }
    const preset = current()!;
    closePanels();
    layerOpener = button;
    layerPanel.dataset["npAnchor"] = button.id;
    for (const input of layerPanel.querySelectorAll<HTMLInputElement>("input")) {
      const property = input.dataset["npShadowProperty"] as typeof PROPERTIES[number];
      setInput(input, layer[property]);
      input.disabled = isAtLimit(preset);
    }
    button.setAttribute("aria-expanded", "true");
    showPopover(layerPanel, button);
  }

  function editLayer(event: Event, save: boolean): void {
    const input = event.target;
    const preset = current();
    const index = Number(layerOpener?.closest<HTMLElement>("[data-np-shadow-layer]")?.dataset["npShadowLayer"]);
    if (!(input instanceof HTMLInputElement) || !preset || !layers || !layers[index]) return;
    const property = PROPERTIES.find((key) => key === input.dataset["npShadowProperty"]);
    const layer = layers[index]!;
    if (!property) return;

    const nextLayer = { ...layer };
    if (property === "color") nextLayer.color = input.value;
    else if (property === "inset") nextLayer.inset = input.value === "inset";
    else if (input.validity.valid && Number.isFinite(input.valueAsNumber)) nextLayer[property] = input.valueAsNumber;
    const next = layers.map((item, position) => position === index ? nextLayer : item);
    const value = formatLayers(next);
    const valid = value.length <= MAX_VALUE;
    if (save) {
      if (!valid || !input.validity.valid || nextLayer[property] === layer[property]) {
        setInput(input, layer[property]);
        setShadow(preview, preset.value);
        return;
      }
      updateLayers(preset, next, false);
      paintLayer(layerOpener!.closest<HTMLElement>("[data-np-shadow-layer]")!, nextLayer);
    } else if (valid) {
      setShadow(preview, value);
    }
  }

  function openDialog(action: NonNullable<typeof dialogAction>): void {
    const isRename = action === "rename";
    const preset = current();
    dialogAction = action;
    dialogOpener = action === "clear" ? customMenu : detailMenu;
    dialogTitle.textContent = isRename ? renameAction.textContent : action === "delete" ?
      message("deletePrompt", preset!.name) : root.dataset["clearPrompt"]!;
    nameField.hidden = !isRename;
    saveName.hidden = !isRename;
    confirm.hidden = isRename;
    nameInput.value = isRename ? preset!.name : "";
    dialog.showModal();
    if (isRename) {
      nameInput.focus();
      nameInput.select();
    } else cancel.focus();
  }

  function confirmDialog(): void {
    const preset = current();
    const action = dialogAction;
    dialog.close();
    if (action === "rename" && preset) {
      const name = nameInput.value.trim();
      if (!name || name === preset.name) return;
      preset.name = name;
      title.textContent = name;
      renderList();
    } else if (action === "delete" && selected?.group === "custom" && preset) {
      presets = presets.filter((item) => item.slug !== preset.slug);
      renderList();
      navigate("", true);
    } else if (action === "clear") {
      presets = presets.filter(hasOrigin);
      renderList();
      add.focus();
    }
    commit();
  }

  function toggleMenu(button: HTMLButtonElement): void {
    const panel = document.getElementById(button.getAttribute("aria-controls")!)!;
    if (panel.matches(":popover-open")) panel.hidePopover();
    else {
      showPopover(panel, button);
      (menuItems(panel)[0] ?? panel.querySelector<HTMLElement>('[role="menuitem"]:not([hidden])'))?.focus();
    }
  }

  function menuItems(panel: HTMLElement): HTMLButtonElement[] {
    return [...panel.querySelectorAll<HTMLButtonElement>('[role="menuitem"]:not([hidden]):not(:disabled)')];
  }

  for (const panel of root.querySelectorAll<HTMLElement>('[role="menu"][popover]')) {
    panel.addEventListener("beforetoggle", (event) => {
      const trigger = document.getElementById(panel.dataset["npAnchor"]!);
      trigger?.setAttribute("aria-expanded", String((event as ToggleEvent).newState === "open"));
    });
    panel.addEventListener("keydown", (event) => {
      const buttons = menuItems(panel);
      if (!buttons.length || !["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
      event.preventDefault();
      const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
      const next = event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 :
        (index + (event.key === "ArrowDown" ? 1 : -1) + buttons.length) % buttons.length;
      buttons[next]?.focus();
    });
  }

  layerPanel.addEventListener("beforetoggle", (event) => {
    if ((event as ToggleEvent).newState !== "closed") return;
    layerOpener?.setAttribute("aria-expanded", "false");
  });
  layerPanel.addEventListener("input", (event) => editLayer(event, false));
  layerPanel.addEventListener("change", (event) => editLayer(event, true));
  dialog.addEventListener("close", () => {
    if (dialogOpener?.getClientRects().length && root.contains(document.activeElement)) dialogOpener.focus();
  });
  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest("button") : null;
    if (!button || button.disabled) return;
    const route = button.dataset["npShadowOpen"];
    const preset = current();
    const menu = button.closest<HTMLElement>('[role="menu"]');
    if (menu?.matches(":popover-open")) menu.hidePopover();
    if (route) navigate(route);
    else if (button === add) addPreset();
    else if (button.hasAttribute("data-np-shadow-back")) navigate("");
    else if (button.hasAttribute("data-np-shadow-menu")) toggleMenu(button);
    else if (button.hasAttribute("data-np-shadow-clear")) openDialog("clear");
    else if (button === cancel) dialog.close();
    else if (button === saveName || button === confirm) confirmDialog();
    else if (button === renameAction) openDialog("rename");
    else if (button === deleteAction) openDialog("delete");
    else if (preset && button === reset) {
      presets = presets.filter((item) => item.slug !== preset.slug);
      renderList();
      renderDetail(current()!);
      detailMenu.focus();
      commit();
    } else if (button.hasAttribute("data-np-shadow-layer-toggle")) showLayer(button);
    else if (preset && button.hasAttribute("data-np-shadow-replace")) {
      updateLayers(preset, [{ ...NEW_LAYER }], true);
      layerList.querySelector("button")?.focus();
    } else if (preset && layers && button === addLayer) {
      closePanels();
      updateLayers(preset, [...layers, { ...NEW_LAYER }], true);
    } else if (preset && layers && layers.length > 1 && button.hasAttribute("data-np-shadow-remove-layer")) {
      const index = Number(button.closest<HTMLElement>("[data-np-shadow-layer]")?.dataset["npShadowLayer"]);
      closePanels();
      updateLayers(preset, layers.filter((_, position) => position !== index), true);
      addLayer.focus();
    }
  });

  for (const type of ["input", "change"]) root.addEventListener(type, (event) => {
    if (event.target !== hidden) event.stopPropagation();
  });
  root.addEventListener("keydown", (event) => {
    const input = event.target;
    if (event.isComposing || !(input instanceof HTMLElement)) return;
    if (event.key === "Enter" && input === nameInput) {
      event.preventDefault();
      confirmDialog();
    } else if (event.key === "Enter" && input instanceof HTMLInputElement && input.type === "number") {
      event.preventDefault();
      input.blur();
      input.focus();
    } else if (event.key === "Escape" && selected && !dialog.open && !root.querySelector(":popover-open")) {
      event.preventDefault();
      navigate("");
    } else if (event.key === "ArrowDown" &&
      input instanceof HTMLButtonElement && input.hasAttribute("data-np-shadow-menu") &&
      input.getAttribute("aria-expanded") === "false") {
      event.preventDefault();
      toggleMenu(input);
    }
  });

  function sync(): void {
    const shadow = record(record(record(styles)?.["settings"])?.["shadow"]);
    const stored = readPresets(shadow?.["presets"]);
    base = JSON.stringify(stored);
    const override = readJson(hidden.value);
    presets = Array.isArray(override) ? readPresets(override) : stored;

    const activeVariation = form.querySelector<HTMLInputElement>('input[name="variation"]:checked')?.value ??
      form.dataset["npThemeStoredVariation"];
    const origins = new Map<string, Preset>();
    useDefaults = true;
    for (const raw of [...settings, variations.get(activeVariation)]) {
      const item = record(raw);
      if (typeof item?.["defaultPresets"] === "boolean") useDefaults = item["defaultPresets"];
      const declared = item?.["presets"];
      if (Array.isArray(declared) && !declared.length) origins.clear();
      for (const preset of readPresets(declared)) origins.set(preset.slug, preset);
    }
    if (typeof shadow?.["defaultPresets"] === "boolean") useDefaults = shadow["defaultPresets"];
    theme = [...origins.values()];
    renderList();
    const route = detail?.value ?? (selected ? `edit/${selected.group}/${selected.slug}` : "");
    open(route, false, false);
    notifyOptions();
  }

  form.addEventListener("np:theme-style-sync", (event) => {
    if (event instanceof CustomEvent) {
      styles = record(event.detail)?.["styles"];
      sync();
    }
  });
  form.addEventListener("change", (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === "variation") sync();
  });
  form.addEventListener("np:theme-style-detail-restore", (event) => {
    if (!(event instanceof CustomEvent)) return;
    if (event.detail.section === "shadows") open(event.detail.routeDetail, false, event.detail.focus || Boolean(selected));
    else if (selected) open("", false, false);
  });
  styles = readJson(form.dataset["npThemeStyles"]);
  sync();
}

function showPopover(panel: HTMLElement, source: HTMLElement): void {
  // DOM 类型定义目前只包含无参数重载。
  (panel.showPopover as (options: { source: HTMLElement }) => void)({ source });
}

function readJson(value: string | undefined): unknown {
  try { return JSON.parse(value ?? ""); } catch { return undefined; }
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
      if (typeof slug === "string" && /^[a-z0-9][a-z0-9-]{0,63}$/.test(slug) && typeof css === "string" && css) {
        presets.set(slug, { slug, name: typeof name === "string" && name.trim() ? name : slug, value: css });
      }
    }
  }
  return [...presets.values()];
}

function setInput(input: HTMLInputElement, value: Layer[keyof Layer]): void {
  if (typeof value === "boolean") input.checked = (input.value === "inset") === value;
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
