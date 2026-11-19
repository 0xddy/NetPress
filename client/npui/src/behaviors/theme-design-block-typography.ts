import type { BlockControlSurface } from "./theme-design-block-control";
import { effectivePresetId } from "./theme-design-presets";
import {
  availableTypographySizes, json, lengthParts, presetSlug, read, scalar, typographyAppearances, typographySizes, typographyWeights,
  type Face,
} from "./theme-design-typography";

type Family = { label: string; stack: string; faces: Face[] };
type OptionValue = { value: string; label: string; disabled?: boolean };

const slugPattern = /^[a-z0-9][a-z0-9-]*$/;
const familyPreset = /^var\(--np-font-family-([a-z0-9][a-z0-9-]*)\)$/;
const decimal = /^-?(?:\d+(?:\.\d+)?|\.\d+)$/;
const bundledFaces: Record<string, Face> = {
  manrope: { weight: 200, maxWeight: 800, style: "normal" },
  "fira-code": { weight: 300, maxWeight: 700, style: "normal" },
};

/** 绑定区块排版控件，返回同步当前区块、状态与草稿的回调。 */
export function initBlockTypography(form: HTMLFormElement, surface: BlockControlSurface): (() => void) | undefined {
  const controls = form.querySelector<HTMLElement>("[data-np-block-typography]");
  if (!controls) return;
  const root = controls;

  const find = <T extends HTMLElement = HTMLElement>(name: string) => root.querySelector<T>(`[data-block-typography-${name}]`)!;
  const family = find<HTMLSelectElement>("family");
  const appearance = find<HTMLSelectElement>("appearance");
  const sizeMode = find<HTMLButtonElement>("size-mode");
  const sizePresets = find("size-presets");
  const sizeSelect = find<HTMLSelectElement>("size-select");
  const sizeCustom = find("size-custom");
  const sizeNumber = find<HTMLInputElement>("size-number");
  const sizeRange = find<HTMLInputElement>("size-range");
  const sizeUnit = find<HTMLSelectElement>('unit="size-unit"');
  const lineHeight = find<HTMLInputElement>("line-height");
  const letterSpacing = find<HTMLInputElement>("letter-spacing");
  const spacingUnit = find<HTMLSelectElement>('unit="spacing-unit"');
  const fields = [...root.querySelectorAll<HTMLElement>("[data-block-typography-field]")];
  const metrics = find("metrics");
  const label = (name: string) => root.dataset[name] ?? "";
  const weights = typographyWeights(root);
  const fonts = form.querySelector<HTMLElement>("[data-np-theme-fonts]");
  const familySources = root.querySelectorAll<HTMLElement>("[data-block-typography-family-source]");
  const themeFamilies = fonts?.querySelectorAll<HTMLElement>("[data-theme-font]") ?? [];
  const knownFamilies = new Map<string, Family>();
  for (const node of [...themeFamilies, ...familySources]) {
    const slug = node.dataset["blockTypographyFamilySource"] ?? node.dataset["themeFont"]!;
    const fallback = node.dataset["bundled"] && bundledFaces[node.dataset["bundled"]];
    knownFamilies.set(slug, {
      label: node.dataset["label"] || slug,
      stack: node.dataset["stack"] ?? "",
      faces: fallback ? [fallback] : knownFamilies.get(slug)?.faces ?? [],
    });
  }

  const base = [json(fonts?.dataset["parentSettings"]), json(fonts?.dataset["themeSettings"])];
  const variations = new Map([...fonts?.querySelectorAll<HTMLElement>("[data-font-variation]") ?? []].map((node) => [
    node.dataset["fontVariation"], json(node.dataset["settings"]),
  ]));
  const initialStyles = json(form.dataset["npThemeStyles"]);
  const originalPreset = read(initialStyles, "presetVariations", "typography");
  const originalId = typeof originalPreset === "string" ? originalPreset : form.dataset["npThemeStoredVariation"];
  const originalSettings = [variations.get(originalId), initialStyles["settings"]];
  const originalCustomFamilies = layerOnlySlugs("fontFamilies", base, originalSettings);
  const originalCustomSizes = layerOnlySlugs("fontSizes", base, originalSettings);
  const seedFamilies = [...knownFamilies].filter(([slug]) => !originalCustomFamilies.has(slug));
  const seedSizes = typographySizes(root).filter(({ slug }) => !originalCustomSizes.has(slug));
  const presetPatch = form.querySelector<HTMLInputElement>('input[name="styleFontSizePresets"]');
  let storedSettings = initialStyles["settings"];
  let scope = "";
  let lastSize = "";
  let customMode: boolean | undefined;
  let blankSizeUnit = "rem";
  let blankSpacingUnit = "px";
  let presetLabels = "";

  function layers() {
    return [...base, variations.get(effectivePresetId(form, "typography"))];
  }

  function renderFamily(activeLayers: unknown[]): Family | undefined {
    const available = new Map(seedFamilies);
    let disabled: unknown[] = [];
    for (const settings of activeLayers) {
      const inactive = read(settings, "typography", "disabledFontFamilies");
      if (Array.isArray(inactive)) disabled = inactive;
      for (const entry of entries(settings, "fontFamilies")) {
        const slug = familyOrSizeSlug(entry);
        if (!slug) continue;
        const fallback = knownFamilies.get(slug);
        const stack = scalar(read(entry, "fontFamily") ?? read(entry, "value")) ?? fallback?.stack;
        if (!stack) continue;
        const name = scalar(read(entry, "name")) ?? fallback?.label ?? slug;
        const declared = read(entry, "npInstalledFaces") ?? read(entry, "fontFace");
        available.set(slug, { label: name, stack, faces: Array.isArray(declared) ? declared.flatMap(readFace) : fallback?.faces ?? [] });
      }
    }
    for (const slug of disabled) if (typeof slug === "string") available.delete(slug);
    const raw = surface.read("fontFamily");
    const slug = familyPreset.exec(raw)?.[1];
    const value = slug ?? [...available].find(([, item]) => item.stack === raw)?.[0] ?? raw;
    const options: OptionValue[] = [...available].map(([key, item]) => ({ value: key, label: item.label }));
    if (value && !available.has(value)) {
      const oldLabel = knownFamilies.get(value)?.label ?? value;
      options.push({ value, label: label("unavailable").replace("{0}", () => oldLabel), disabled: true });
    }
    selectOptions(family, label("default"), options, value);
    return available.get(value);
  }

  function renderAppearance(chosen: Family | undefined) {
    const hasWeight = surface.supports("fontWeight");
    const hasStyle = surface.supports("fontStyle");
    const rawWeight = hasWeight ? surface.read("fontWeight") : "";
    const rawStyle = hasStyle ? surface.read("fontStyle") : "";
    const weight = rawWeight === "bold" ? "700" : rawWeight === "normal" ? "400" : rawWeight || "400";
    const style = rawStyle || "normal";
    const selected = rawWeight || rawStyle ? `${hasWeight ? weight : ""}:${style}` : "";
    const faces = chosen?.faces ?? [];
    const declaredWeights = new Map(weights.map((item) => [item.number, item]));
    for (const face of faces) {
      for (const number of [face.weight, face.maxWeight]) {
        if (!declaredWeights.has(number)) declaredWeights.set(number, { number, label: String(number) });
      }
    }
    const choices = hasWeight ? typographyAppearances([...declaredWeights.values()].sort((a, b) => a.number - b.number),
      faces, hasStyle ? ["normal", "italic"] : ["normal"], selected, root.dataset) : new Map([
      [":normal", label("normal")], [":italic", label("styleItalic")],
    ]);
    if (selected && !choices.has(selected)) choices.set(selected, [rawWeight, rawStyle].filter(Boolean).join(" "));
    selectOptions(appearance, label("default"), [...choices].map(([value, text]) => ({ value, label: text })), selected);
  }

  function renderSize(activeLayers: unknown[], raw: string) {
    const slug = presetSlug(raw);
    const sizes = availableTypographySizes(seedSizes, activeLayers, storedSettings, presetPatch?.value)
      .filter((item) => slugPattern.test(item.slug));
    const current = sizes.find((item) => item.slug === slug);
    if (slug && !current) sizes.push({ slug, label: slug, short: slug, value: "" });
    const custom = customMode ?? Boolean(raw && !slug || !sizes.length);
    const modeLabel = label(custom ? "usePreset" : "customSize");
    sizeMode.setAttribute("aria-label", modeLabel);
    sizeMode.setAttribute("aria-pressed", String(custom));
    sizeMode.title = modeLabel;
    sizeMode.disabled = !sizes.length;
    sizePresets.hidden = custom || sizes.length > 5;
    sizeSelect.hidden = custom || sizes.length <= 5;
    sizeCustom.hidden = !custom;

    selectOptions(sizeSelect, label("default"), sizes.map((item) => ({ value: item.slug, label: item.label })), slug);
    const nextLabels = JSON.stringify(sizes.map((item) => [item.slug, item.label, item.short]));
    if (presetLabels !== nextLabels) {
      presetLabels = nextLabels;
      const focused = sizePresets.contains(document.activeElement);
      sizePresets.replaceChildren(...sizes.map((item) => {
        const button = document.createElement("button");
        button.type = "button";
        button.dataset["blockTypographySizePreset"] = item.slug;
        button.setAttribute("role", "radio");
        button.setAttribute("aria-label", item.label);
        button.title = item.label;
        button.textContent = item.short;
        return button;
      }));
      if (focused) (sizePresets.hidden ? sizeSelect : sizePresets.querySelector("button"))?.focus();
    }
    for (const [index, button] of [...sizePresets.querySelectorAll("button")].entries()) {
      const active = button.dataset["blockTypographySizePreset"] === slug;
      button.setAttribute("aria-checked", String(active));
      button.tabIndex = active || !slug && index === 0 ? 0 : -1;
    }
    if (!custom) return;
    const size = lengthParts(slug ? current?.value ?? "" : raw, true);
    sizeNumber.value = size?.amount ?? "";
    sizeNumber.placeholder = !size && !slug ? raw : "";
    sizeUnit.value = size && size.unit !== "%" ? size.unit : blankSizeUnit;
    const relative = sizeUnit.value === "em" || sizeUnit.value === "rem";
    sizeRange.max = relative ? "10" : "100";
    sizeRange.step = relative ? "0.1" : "1";
    sizeRange.value = size?.amount ?? (relative ? "1" : "16");
    describeSizeRange();
  }

  function render() {
    const nextScope = surface.scope();
    const rawSize = surface.read("fontSize");
    if (scope !== nextScope) {
      blankSizeUnit = "rem";
      blankSpacingUnit = "px";
      customMode = undefined;
      scope = nextScope;
    }
    if (lastSize !== rawSize) customMode = undefined;
    lastSize = rawSize;
    for (const field of fields) {
      const property = field.dataset["blockTypographyField"]!;
      field.hidden = property === "appearance" ? !surface.supports("fontWeight") && !surface.supports("fontStyle") : !surface.supports(property);
    }
    root.hidden = fields.every((field) => field.hidden);
    metrics.hidden = !surface.supports("lineHeight") && !surface.supports("letterSpacing");
    if (root.hidden) return;

    const activeLayers = layers();
    renderAppearance(renderFamily([...activeLayers, storedSettings]));
    renderSize(activeLayers, rawSize);
    const line = surface.read("lineHeight");
    lineHeight.value = decimal.test(line) ? line : "";
    lineHeight.placeholder = lineHeight.value ? "1.5" : line || "1.5";
    const spacing = surface.read("letterSpacing");
    const length = lengthParts(spacing);
    letterSpacing.value = length?.amount ?? "";
    letterSpacing.placeholder = length ? "" : spacing;
    spacingUnit.value = length?.unit ?? blankSpacingUnit;
  }

  function choosePreset(slug: string) {
    if (slug && !slugPattern.test(slug) || slug === presetSlug(surface.read("fontSize"))) return;
    surface.write({ fontSize: slug ? `var(--np-font-size-${slug})` : "" });
  }

  function writeNumber(input: HTMLInputElement, property: string, unit = "") {
    if (input.validity.badInput || input.validity.rangeUnderflow || input.value && !decimal.test(input.value)) {
      render();
      return;
    }
    surface.write({ [property]: input.value ? input.value + unit : "" });
  }

  function describeSizeRange() {
    sizeRange.setAttribute("aria-valuetext", sizeRange.value + sizeUnit.value);
  }

  function stepLineHeight(step: number) {
    const start = Number.isFinite(lineHeight.valueAsNumber) ? lineHeight.valueAsNumber : 1.5;
    const line = Math.max(0, start + step);
    surface.write({ lineHeight: line.toLocaleString("en-US", { useGrouping: false, maximumFractionDigits: 12 }) });
  }

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button") : null;
    if (!button) return;
    if (button === sizeMode) {
      customMode = sizeCustom.hidden;
      renderSize(layers(), surface.read("fontSize"));
    }
    const preset = button.dataset["blockTypographySizePreset"];
    if (preset) choosePreset(preset === presetSlug(surface.read("fontSize")) ? "" : preset);
    const step = button.dataset["blockTypographyLineStep"];
    if (step) stepLineHeight(Number(step));
  });

  sizeRange.addEventListener("input", () => {
    sizeNumber.value = sizeRange.value;
    describeSizeRange();
  });

  root.addEventListener("change", (event) => {
    const target = event.target;
    if (target === family) surface.write({ fontFamily: family.value ? `var(--np-font-family-${family.value})` : "" });
    if (target === appearance) {
      const [fontWeight = "", fontStyle = ""] = appearance.value.split(":");
      surface.write({ fontWeight, fontStyle });
    }
    if (target === sizeSelect) choosePreset(sizeSelect.value);
    if (target === sizeUnit) blankSizeUnit = sizeUnit.value;
    if (target === spacingUnit) blankSpacingUnit = spacingUnit.value;
    if (target === sizeNumber || target === sizeRange || target === sizeUnit && sizeNumber.value) {
      writeNumber(target === sizeRange ? sizeRange : sizeNumber, "fontSize", sizeUnit.value);
    } else if (target === sizeUnit) renderSize(layers(), surface.read("fontSize"));
    if (target === lineHeight) writeNumber(lineHeight, "lineHeight");
    if (target === letterSpacing || target === spacingUnit && letterSpacing.value) writeNumber(letterSpacing, "letterSpacing", spacingUnit.value);
  });

  root.addEventListener("keydown", (event) => {
    const target = event.target;
    if (event.isComposing) return;
    if (target === lineHeight && (event.key === "ArrowUp" || event.key === "ArrowDown")) {
      event.preventDefault();
      stepLineHeight(event.key === "ArrowUp" ? 0.01 : -0.01);
      return;
    }
    if (event.key === "Enter" && target instanceof HTMLInputElement && target.type === "number") {
      event.preventDefault();
      target.dispatchEvent(new Event("change", { bubbles: true }));
      return;
    }
    if (!(target instanceof HTMLButtonElement) || !sizePresets.contains(target)) return;
    const buttons = [...sizePresets.querySelectorAll("button")];
    const index = buttons.indexOf(target);
    const rtl = getComputedStyle(sizePresets).direction === "rtl";
    const offsets: Record<string, number> = { ArrowLeft: rtl ? 1 : -1, ArrowRight: rtl ? -1 : 1, ArrowUp: -1, ArrowDown: 1 };
    const offset = offsets[event.key];
    const next = event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 :
      offset === undefined ? -1 : (index + offset + buttons.length) % buttons.length;
    const button = buttons[next];
    if (!button) return;
    event.preventDefault();
    choosePreset(button.dataset["blockTypographySizePreset"]!);
    button.focus();
  });

  form.addEventListener("np:theme-style-sync", (event) => {
    storedSettings = read((event as CustomEvent<unknown>).detail, "styles", "settings");
    render();
  });
  form.addEventListener("input", (event) => { if (event.target === presetPatch) render(); });
  form.addEventListener("change", (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === "variation") render();
  });
  return render;
}

function entries(settings: unknown, kind: string): unknown[] {
  const entries = read(settings, "typography", kind);
  return Array.isArray(entries) ? entries : [];
}

function familyOrSizeSlug(entry: unknown): string {
  const slug = scalar(read(entry, "slug")) ?? "";
  return slugPattern.test(slug) ? slug : "";
}

function layerOnlySlugs(kind: string, base: unknown[], overrides: unknown[]): Set<string> {
  const baseSlugs = new Set(base.flatMap((layer) => entries(layer, kind).map(familyOrSizeSlug)));
  return new Set(overrides.flatMap((layer) => entries(layer, kind).map(familyOrSizeSlug)).filter((slug) => !baseSlugs.has(slug)));
}

function readFace(entry: unknown): Face[] {
  const style = scalar(read(entry, "style") ?? read(entry, "fontStyle")) ?? "normal";
  const weightText = scalar(read(entry, "weight") ?? read(entry, "fontWeight")) ?? "400";
  const [min = "", max = min] = (weightText === "normal" ? "400" : weightText === "bold" ? "700" : weightText.trim()).split(/\s+/);
  const weight = Number(min);
  const maxWeight = Number(scalar(read(entry, "maxWeight")) ?? max);
  return Number.isInteger(weight) && Number.isInteger(maxWeight) && weight >= 1 && weight <= maxWeight && maxWeight <= 1000
    ? [{ weight, maxWeight, style }] : [];
}

function selectOptions(select: HTMLSelectElement, initial: string, values: OptionValue[], value: string): void {
  const options = [{ value: "", label: initial }, ...values];
  const current = [...select.options];
  if (options.length !== current.length || options.some((entry, index) => {
    const option = current[index];
    return option?.value !== entry.value || option.text !== entry.label || option.disabled !== Boolean(entry.disabled);
  })) {
    select.replaceChildren(...options.map((entry) => {
      const option = new Option(entry.label, entry.value);
      option.disabled = Boolean(entry.disabled);
      return option;
    }));
  }
  select.value = value;
}
