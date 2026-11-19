// 字号子页只修改设计草稿字段，预览和历史由工作区统一处理。
import { changeStyleScreen } from "./site-style-motion";
import { effectivePresetId } from "./theme-design-presets";

type Json = Record<string, unknown>;
type Measure = "size" | "min" | "max";
type Unit = "px" | "em" | "rem" | "vw" | "vh";
type Size = { size: string; mode: "fixed" | "auto" } | { size: string; mode: "bounded"; min: string; max: string };
type Preset = Size & { slug: string; name: string };
type Patch = { theme?: Record<string, Size | null>; custom?: Preset[] };

const PREFIX = "np-size-";
const LIMIT = 50;
const AMOUNT = "(?:[0-9]{1,4}(?:\\.[0-9]{1,4})?|\\.[0-9]{1,4})";
const UNITS = "rem|em|px|vw|vh";
const LENGTH = new RegExp(`^(${AMOUNT})(${UNITS})$`);
const METRIC = `${AMOUNT}(?:${UNITS})`;
const CLAMP = new RegExp(`^clamp\\(\\s*(${METRIC})\\s*,[\\s\\S]+,\\s*(${METRIC})\\s*\\)$`, "i");
const TARGETS = ["text", "link", "caption", "button", "h1", "h2", "h3", "h4", "h5", "h6"];

export function initThemeFontSizes(form: HTMLFormElement): void {
  const fonts = form.querySelector<HTMLElement>("[data-np-theme-fonts]");
  const root = fonts?.querySelector<HTMLElement>("[data-np-font-sizes]");
  const field = form.querySelector<HTMLInputElement>('input[name="styleFontSizePresets"]');
  const typography = form.querySelector<HTMLInputElement>('input[name="styleTypographyPatch"]');
  if (!fonts || !root || !field || !typography) return;

  const find = <T extends HTMLElement = HTMLElement>(name: string) => root.querySelector<T>(`[data-font-size-${name}]`)!;
  const index = find("index");
  const detail = find("detail");
  const title = find("title");
  const sample = find("sample");
  const themeList = find("theme");
  const customList = find("custom");
  const addButton = find<HTMLButtonElement>("add");
  const rowTemplate = find<HTMLTemplateElement>("row-template");
  const options = find<HTMLDetailsElement>("options");
  const summary = options.querySelector("summary")!;
  const fluid = find<HTMLInputElement>("fluid");
  const bounded = find<HTMLInputElement>("bounded");
  const error = find("error");
  const dialog = find<HTMLDialogElement>("dialog");
  const nameInput = find<HTMLInputElement>("name");
  const saveName = find<HTMLButtonElement>("save-name");
  const number = (key: Measure) => find<HTMLInputElement>(`number="${key}"`);
  const unit = (key: Measure) => find<HTMLSelectElement>(`unit="${key}"`);
  const slider = (key: Measure) => find<HTMLInputElement>(`slider="${key}"`);
  const themeTokens = [...root.querySelectorAll<HTMLElement>("[data-font-size-token]")];
  const layers = [json(fonts.dataset["parentSettings"]), json(fonts.dataset["themeSettings"])];
  const variations = new Map([...fonts.querySelectorAll<HTMLElement>("[data-font-variation]")]
    .map((node) => [node.dataset["fontVariation"], json(node.dataset["settings"])]));
  const message = (key: string, value: string | number) => root.dataset[key]?.replace("{0}", () => String(value)) ?? "";

  let styles: Json = {};
  let saved = new Map<string, Json>();
  let savedCustom: Preset[] = [];
  let defaults = new Map<string, Preset>();
  let theme = new Map<string, Preset>();
  let custom: Preset[] = [];
  let selected = "";

  function readPatch(): Patch {
    const raw = json(field!.value);
    const patch: Patch = {};
    if (raw["theme"]) {
      patch.theme = Object.create(null) as Record<string, Size | null>;
      for (const [slug, value] of Object.entries(record(raw["theme"]))) {
        const parsed = parseSize(value);
        if (defaults.has(slug) && (value === null || parsed)) patch.theme[slug] = parsed ?? null;
      }
    }
    if (Array.isArray(raw["custom"])) {
      patch.custom = raw["custom"].flatMap((value) => customPreset(record(value), parseSize));
    }
    return patch;
  }

  function rebuild(): void {
    const active = effectivePresetId(form, "typography");
    const inherited = new Map<string, Json>();
    for (const layer of [...layers, variations.get(active)]) {
      for (const [slug, item] of declarations(layer)) inherited.set(slug, item);
    }
    defaults = new Map(themeTokens.map((token) => {
      const slug = token.dataset["fontSizeToken"]!;
      const name = token.dataset["label"] || slug;
      const size = nativeSize(inherited.get(slug)) ?? nativeSize({ value: token.dataset["value"] }) ?? { size: "16px", mode: "fixed" };
      return [slug, { ...size, slug, name }];
    }));
    saved = declarations(styles["settings"]);
    const patch = readPatch();
    theme = new Map([...defaults].map(([slug, base]) => {
      const entry = patch.theme?.[slug];
      const size = entry === null ? base : entry ?? nativeSize(saved.get(slug)) ?? base;
      return [slug, { ...size, slug, name: base.name }];
    }));
    savedCustom = [...saved.values()].flatMap((item) => customPreset(item, nativeSize))
      .filter((item) => !defaults.has(item.slug));
    custom = patch.custom ?? savedCustom;
  }

  function renderRows(list: HTMLElement, items: Iterable<Preset>): void {
    const rows = Array.from(items, (item) => {
      const row = rowTemplate.content.firstElementChild!.cloneNode(true) as HTMLLIElement;
      const button = row.querySelector("button")!;
      button.dataset["fontSizeOpen"] = item.slug;
      button.querySelector("span")!.textContent = item.name;
      return row;
    });
    list.replaceChildren(...rows);
    list.hidden = rows.length === 0;
  }

  function renderIndex(): void {
    const focusedSlug = document.activeElement instanceof HTMLElement ? document.activeElement.dataset["fontSizeOpen"] : undefined;
    renderRows(themeList, theme.values());
    renderRows(customList, custom);
    find("theme-group").hidden = !theme.size;
    addButton.disabled = custom.length >= LIMIT;
    find("limit").hidden = !addButton.disabled;
    if (focusedSlug && !index.hidden) focusRow(focusedSlug);
  }

  function focusRow(slug?: string): void {
    const row = [...index.querySelectorAll<HTMLButtonElement>("[data-font-size-open]")].find((button) => button.dataset["fontSizeOpen"] === slug);
    (row ?? (addButton.disabled ? find("index-title") : addButton)).focus({ preventScroll: true });
  }

  function current(): Preset | undefined {
    return theme.get(selected) ?? custom.find((item) => item.slug === selected);
  }

  function showError(key?: "invalidSize" | "invalidBounds", fields: Measure[] = []): void {
    error.textContent = key ? root!.dataset[key] ?? "" : "";
    error.hidden = !key;
    for (const measure of ["size", "min", "max"] as const) {
      if (fields.includes(measure)) number(measure).setAttribute("aria-invalid", "true");
      else number(measure).removeAttribute("aria-invalid");
    }
  }

  function showMeasure(key: Measure, value: string, disabled = false): void {
    const metric = metricParts(value)!;
    const bar = slider(key);
    number(key).value = metric.amount;
    unit(key).value = metric.unit;
    number(key).disabled = unit(key).disabled = bar.disabled = disabled;
    const isRelative = metric.unit === "rem" || metric.unit === "em";
    bar.min = isRelative ? "0.1" : "1";
    bar.max = String(Math.max(isRelative ? 10 : 100, Math.ceil(Number(metric.amount))));
    bar.step = isRelative ? "0.1" : "1";
    bar.value = metric.amount;
    bar.setAttribute("aria-valuetext", `${bar.value}${metric.unit}`);
  }

  function renderDetail(preset: Preset): void {
    const isTheme = theme.has(preset.slug);
    const changed = readPatch().theme?.[preset.slug];
    const resettable = isTheme && changed !== null && (changed !== undefined || saved.has(preset.slug));
    title.textContent = preset.name;
    find("description").textContent = message("manage", preset.name);
    options.hidden = isTheme && !resettable;
    find("reset").hidden = !resettable;
    find("rename").hidden = isTheme;
    find("delete").hidden = isTheme;
    fluid.checked = preset.mode !== "fixed";
    bounded.checked = preset.mode === "bounded";
    find("bounds-toggle").hidden = !fluid.checked || pixels(preset.size) === undefined;
    find("bounds").hidden = !bounded.checked;
    showMeasure("size", preset.size, bounded.checked);
    if (preset.mode === "bounded") {
      showMeasure("min", preset.min);
      showMeasure("max", preset.max);
    }
    showError();
    paint(preset);
  }

  function paint(size: Size): void {
    const value = size.mode === "bounded" ? `${(pixels(size.min)! + pixels(size.max)!) / 2}px` : size.size;
    sample.style.setProperty("--np-size-sample", value);
  }

  function announce(route: string): void {
    form.dispatchEvent(new CustomEvent("np:theme-style-detail", { detail: { detail: route } }));
  }

  function open(slug: string, updateHistory: boolean): void {
    const last = selected;
    selected = slug;
    const preset = current();
    options.open = false;
    if (dialog.open) dialog.close();
    index.hidden = Boolean(preset);
    detail.hidden = !preset;
    if (preset) {
      renderDetail(preset);
      title.focus();
    } else {
      selected = "";
      if (!root!.closest("[hidden]")) {
        if (last) focusRow(last);
        else find("index-title").focus();
      }
    }
    if (updateHistory) announce(preset ? `sizes/${slug}` : "sizes");
  }

  function render(): void {
    rebuild();
    renderIndex();
    const preset = current();
    if (preset) renderDetail(preset);
    else if (selected) open("", false);
  }

  function write(patch: Patch, typographyPatch?: Json): void {
    if (patch.theme && !Object.keys(patch.theme).length) delete patch.theme;
    if (patch.custom?.length === savedCustom.length && patch.custom.every((item, index) => {
      const original = savedCustom[index]!;
      return item.slug === original.slug && item.name === original.name && equalSize(item, original);
    })) delete patch.custom;
    const next = Object.keys(patch).length ? JSON.stringify(patch) : "";
    const nextTypography = typographyPatch ? (Object.keys(typographyPatch).length ? JSON.stringify(typographyPatch) : "") : typography!.value;
    const changed = [[field!, next], [typography!, nextTypography]] as const;
    const changes = changed.filter(([input, value]) => input.value !== value);
    // 先同时赋值，保证删除与元素引用变更进入同一条历史记录。
    for (const [input, value] of changes) input.value = value;
    render();
    for (const [input] of changes) {
      input.dispatchEvent(new Event("input", { bubbles: true }));
      input.dispatchEvent(new Event("change", { bubbles: true }));
    }
  }

  function storeSize(preset: Preset, value: Size): void {
    const patch = readPatch();
    if (theme.has(preset.slug)) {
      patch.theme ??= Object.create(null) as Record<string, Size | null>;
      const original = nativeSize(saved.get(preset.slug)) ?? defaults.get(preset.slug)!;
      if (equalSize(original, value)) delete patch.theme[preset.slug];
      else patch.theme[preset.slug] = value;
    } else {
      patch.custom = custom.map((item) => item.slug === preset.slug ? { ...value, slug: item.slug, name: item.name } : item);
    }
    write(patch);
  }

  function enteredSize(preset: Preset): Size | undefined {
    const entered = (key: Measure) => validMetric(number(key).value + unit(key).value);
    if (preset.mode !== "bounded") {
      const size = entered("size");
      if (size) return { size, mode: preset.mode };
      showError("invalidSize", ["size"]);
      return undefined;
    }
    const min = entered("min");
    const max = entered("max");
    if (!min || !max) showError("invalidSize", !min && !max ? ["min", "max"] : [min ? "max" : "min"]);
    else if (pixels(min)! > pixels(max)!) showError("invalidBounds", ["min", "max"]);
    else return { size: preset.size, mode: "bounded", min, max };
    return undefined;
  }

  function add(): void {
    if (custom.length >= LIMIT) return;
    let sequence = 1;
    while (custom.some((item) => item.name === message("new", sequence)) && sequence <= LIMIT) sequence++;
    const id = crypto.getRandomValues(new Uint32Array(2));
    const slug = PREFIX + [...id].map((part) => part.toString(16).padStart(8, "0")).join("");
    write({ ...readPatch(), custom: [...custom, { slug, name: message("new", sequence), size: "16px", mode: "auto" }] });
    if (addButton.disabled) focusRow(slug);
  }

  function remove(preset: Preset): void {
    const next = custom.filter((item) => item.slug !== preset.slug);
    const index = custom.indexOf(preset);
    const references = json(typography!.value);
    for (const target of TARGETS) {
      const values = record(references[target]);
      const node = target === "text" ? record(styles["styles"]) : record(record(record(styles["styles"])["elements"])[target]);
      const savedSize = record(node["typography"])["fontSize"] ?? node["fontSize"];
      const pending = values["fontSize"];
      if (pending !== undefined && !usesPreset(pending, preset.slug)) continue;
      if (usesPreset(savedSize, preset.slug)) references[target] = { ...values, fontSize: "" };
      else if (usesPreset(pending, preset.slug)) {
        delete values["fontSize"];
        if (!Object.keys(values).length) delete references[target];
      }
    }
    selected = "";
    write({ ...readPatch(), custom: next }, references);
    open("", true);
    focusRow((next[index] ?? next[index - 1])?.slug);
  }

  function confirmAction(preset: Preset, rename: boolean): void {
    options.open = false;
    summary.focus();
    find("rename-title").hidden = find("name-field").hidden = saveName.hidden = !rename;
    find("delete-title").hidden = find("delete-prompt").hidden = find("confirm-delete").hidden = rename;
    find("delete-prompt").textContent = message("deletePrompt", preset.name);
    nameInput.value = preset.name;
    saveName.disabled = false;
    dialog.showModal();
    if (rename) {
      nameInput.focus();
      nameInput.select();
    } else find("cancel").focus();
  }

  function rename(preset: Preset): void {
    const name = nameInput.value.trim();
    if (!name || name.length > 100) return;
    dialog.close();
    if (name !== preset.name) write({ ...readPatch(), custom: custom.map((item) => item.slug === preset.slug ? { ...item, name } : item) });
    summary.focus();
  }

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest("button") : null;
    if (!button) return;
    const data = button.dataset;
    const slug = data["fontSizeOpen"];
    if (slug) changeStyleScreen(form, false, () => open(slug, true));
    else if ("fontSizeBack" in data) changeStyleScreen(form, true, () => open("", true));
    else if ("fontSizeAdd" in data) add();
    const preset = current();
    if (!preset) return;
    if ("fontSizeReset" in data) {
      options.open = false;
      const patch = readPatch();
      if (saved.has(preset.slug)) (patch.theme ??= Object.create(null) as Record<string, Size | null>)[preset.slug] = null;
      else if (patch.theme) delete patch.theme[preset.slug];
      write(patch);
      title.focus();
    }
    if ("fontSizeRename" in data || "fontSizeDelete" in data) confirmAction(preset, "fontSizeRename" in data);
    if ("fontSizeCancel" in data) dialog.close();
    if ("fontSizeSaveName" in data) rename(preset);
    if ("fontSizeConfirmDelete" in data) {
      dialog.close();
      remove(preset);
    }
  });

  root.addEventListener("input", (event) => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement)) return;
    if (input === nameInput) saveName.disabled = !input.value.trim();
    const measure = input.dataset["fontSizeSlider"] as Measure | undefined;
    const preset = current();
    if (!measure || !preset) return;
    number(measure).value = input.value;
    input.setAttribute("aria-valuetext", input.value + unit(measure).value);
    const value = enteredSize(preset);
    if (value) {
      showError();
      paint(value);
    }
  });

  root.addEventListener("change", (event) => {
    const input = event.target;
    const preset = current();
    if (!preset || !(input instanceof HTMLElement)) return;
    if (input === fluid) storeSize(preset, { size: preset.size, mode: fluid.checked ? "auto" : "fixed" });
    else if (input === bounded) {
      storeSize(preset, bounded.checked ? { size: preset.size, mode: "bounded", min: preset.size, max: preset.size }
        : { size: preset.size, mode: "auto" });
    } else if (input.matches("[data-font-size-number], [data-font-size-unit], [data-font-size-slider]")) {
      const value = enteredSize(preset);
      if (value) storeSize(preset, value);
    }
  });

  root.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && options.open) {
      event.stopPropagation();
      options.open = false;
      summary.focus();
    }
    if (event.key !== "Enter" || !(event.target instanceof HTMLInputElement)) return;
    const preset = current();
    if (!preset) return;
    if (event.target === nameInput) {
      event.preventDefault();
      rename(preset);
    } else if (event.target.matches("[data-font-size-number]")) {
      event.preventDefault();
      const value = enteredSize(preset);
      if (value) storeSize(preset, value);
    }
  });
  dialog.addEventListener("close", () => { if (current()) summary.focus(); });
  form.addEventListener("click", (event) => {
    if (options.open && !event.composedPath().includes(options)) options.open = false;
  });
  form.addEventListener("change", (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === "variation") render();
  });
  form.addEventListener("np:theme-style-sync", (event) => {
    if (event instanceof CustomEvent) {
      styles = record(record(event.detail)["styles"]);
      render();
    }
  });
  form.addEventListener("np:theme-style-detail-restore", (event) => {
    if (!(event instanceof CustomEvent)) return;
    const route = record(event.detail)["detail"];
    if (typeof route !== "string") return;
    if (route.startsWith("sizes/")) open(route.slice(6), false);
    else if (route === "sizes" || !route || selected) open("", false);
  });
  styles = json(form.dataset["npThemeStyles"]);
  render();
}

function record(value: unknown): Json {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Json : {};
}

function json(value: string | undefined): Json {
  try { return record(JSON.parse(value ?? "")); } catch { return {}; }
}

function metricParts(value: string): { amount: string; unit: Unit } | undefined {
  const match = LENGTH.exec(value);
  if (!match || Number(match[1]) < 0.1 || Number(match[1]) > 1000) return undefined;
  return { amount: match[1]!, unit: match[2] as Unit };
}

function validMetric(value: unknown): string | undefined {
  if (typeof value !== "string") return undefined;
  const raw = value.trim().toLowerCase();
  return metricParts(raw) ? raw : undefined;
}

function pixels(value: string): number | undefined {
  const metric = metricParts(value);
  if (!metric || metric.unit === "vw" || metric.unit === "vh") return undefined;
  return Number(metric.amount) * (metric.unit === "px" ? 1 : 16);
}

function bounds(size: string, low: unknown, high: unknown): Size | undefined {
  const min = validMetric(low);
  const max = validMetric(high);
  if (!min || !max || pixels(size) === undefined) return undefined;
  const lower = pixels(min);
  const upper = pixels(max);
  return lower !== undefined && upper !== undefined && lower <= upper ? { size, mode: "bounded", min, max } : undefined;
}

function parseSize(value: unknown): Size | undefined {
  const item = record(value);
  const size = validMetric(item["size"]);
  const mode = item["mode"];
  if (!size) return undefined;
  if (mode === "fixed" || mode === "auto") return { size, mode };
  if (mode === "bounded") return bounds(size, item["min"], item["max"]);
  return undefined;
}

function nativeSize(item?: Json): Size | undefined {
  if (!item) return undefined;
  const css = item["value"] ?? item["size"];
  const legacy = typeof css === "string" ? CLAMP.exec(css.trim()) : null;
  const fluid = record(item["fluid"]);
  const size = validMetric(item["size"]) ?? validMetric(item["value"]) ?? validMetric(fluid["max"]) ?? validMetric(legacy?.[2]);
  if (!size) return undefined;
  if (item["fluid"] === false) return { size, mode: "fixed" };
  if (item["fluid"] === true) return { size, mode: "auto" };
  return bounds(size, fluid["min"] ?? legacy?.[1], fluid["max"] ?? legacy?.[2]) ?? { size, mode: "fixed" };
}

function declarations(settings: unknown): Map<string, Json> {
  const items = record(record(settings)["typography"])["fontSizes"];
  const result = new Map<string, Json>();
  if (!Array.isArray(items)) return result;
  for (const value of items) {
    const item = record(value);
    const slug = item["slug"];
    if (typeof slug === "string") result.set(slug, item);
  }
  return result;
}

function customPreset(item: Json, parse: (item: Json) => Size | undefined): Preset[] {
  const slug = item["slug"];
  const name = item["name"];
  if (typeof slug !== "string" || !slug.startsWith(PREFIX) || !/^[a-zA-Z0-9_-]{8,64}$/.test(slug) ||
      typeof name !== "string" || !name.trim() || name.trim().length > 100) return [];
  const size = parse(item);
  return size ? [{ ...size, slug, name: name.trim() }] : [];
}

function equalSize(left: Size, right: Size): boolean {
  return left.size === right.size && left.mode === right.mode &&
    (left.mode !== "bounded" || right.mode === "bounded" && left.min === right.min && left.max === right.max);
}

function usesPreset(value: unknown, slug: string): boolean {
  return value === `var:preset|font-size|${slug}` || value === `var(--np-font-size-${slug})` || value === `var(--wp--preset--font-size--${slug})`;
}
