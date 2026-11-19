type StyleDocument = Record<string, unknown>;
type PresetGroup = "color" | "typography";
type PresetKind = "full" | PresetGroup;

const GROUPS = ["color", "typography"] as const;
const PREFIX = { color: "colors-", typography: "typography-" } as const;
const GROUP_FIELDS = {
  color: ["styleElementColorPatch", "stylePalettePatch"],
  typography: ["styleFontPatch", "styleTypographyPatch", "styleFontSizePresets"],
} as const;
const FULL_FIELDS = [
  ...GROUP_FIELDS.color, ...GROUP_FIELDS.typography, "styleBackgroundPatch", "styleShadowPresets", "styleLayoutPatch",
];
const TYPOGRAPHY_PROPERTIES = new Set([
  "typography", "fontFamily", "fontSize", "fontWeight", "fontStyle", "lineHeight", "letterSpacing",
  "textTransform", "textDecoration", "textAlign", "textIndent", "textIndentAll", "textColumns", "writingMode",
]);
const PRESET_FIELD = 'input[type="hidden"][name="stylePresetPatch"]';
const PRESET_BUTTON = "button[data-np-style-preset-kind][data-np-style-preset]";
const PALETTE_BUTTON = "button[data-elements-variation-choice]";
const CHOICE_BUTTON = `${PRESET_BUTTON}, ${PALETTE_BUTTON}`;
const VARIATION = 'input[name="variation"][type="radio"]';

/** 在现代工作区皮肤、色板与排版面板中共用一份风格选择草稿。 */
export function initThemePresets(form: HTMLFormElement): void {
  const field = form.querySelector<HTMLInputElement>(PRESET_FIELD);
  if (!field) return;

  form.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>(CHOICE_BUTTON) : null;
    if (!button || button.disabled) return;
    const choice = buttonChoice(button);
    if (!choice) return;

    const { kind, id } = choice;
    if (kind === "full") {
      const radio = [...form.querySelectorAll<HTMLInputElement>(VARIATION)].find((input) => input.value === id);
      if (!radio || radio.disabled) return;
      radio.checked = true;
      field.value = JSON.stringify({ full: "1" });
    } else {
      field.value = JSON.stringify({ ...parse(field.value), [kind]: id });
    }

    event.preventDefault();
    clearStyleFields(form, kind);
    field.dispatchEvent(new Event("change", { bubbles: true }));
  });

  form.addEventListener("np:theme-style-sync", (event) => {
    const detail = record((event as CustomEvent<unknown>).detail);
    syncChoices(form, record(detail["styles"]));
  });
  syncChoices(form, presetDraftStyles(form, draftBase(form)));
}

/** 将风格选择应用到当前修订的显式样式，供同一草稿中的控件读取。 */
export function presetDraftStyles(form: HTMLFormElement, stored: StyleDocument): StyleDocument {
  const patch = parse(form.querySelector<HTMLInputElement>(PRESET_FIELD)?.value);
  if (!Object.keys(patch).length) return stored;

  const full = patch["full"] === "1";
  const draft = full ? {} : { ...stored };
  if (full) setSection(draft, "styles", onlyCustomCss(record(stored["styles"])));

  const choices = { ...record(draft["presetVariations"]) };
  for (const group of GROUPS) {
    const id = groupSelection(patch, group);
    if (id === undefined) continue;
    if (!full) {
      const settings = { ...record(draft["settings"]) };
      delete settings[group];
      setSection(draft, "settings", settings);
      setSection(draft, "styles", withoutGroup(record(draft["styles"]), group));
    }
    choices[group] = id;
  }
  setSection(draft, "presetVariations", choices);
  return draft;
}

/** 返回当前配色或排版的变体文件 ID。空字符串表示使用主题默认。 */
export function effectivePresetId(form: HTMLFormElement, kind: PresetGroup): string {
  const variation = checkedVariation(form);
  const field = form.querySelector<HTMLInputElement>(PRESET_FIELD);
  if (!field) return variation;

  const patch = parse(field.value);
  const pending = groupSelection(patch, kind);
  if (pending !== undefined) return pending;
  if (patch["full"] === "1") return variation;
  return groupSelection(record(draftBase(form)["presetVariations"]), kind) ?? variation;
}

function clearStyleFields(form: HTMLFormElement, kind: PresetKind): void {
  const names = kind === "full" ? FULL_FIELDS : GROUP_FIELDS[kind];
  for (const name of names) {
    const field = input(form, name);
    if (field) field.value = "";
  }

  for (const token of form.querySelectorAll<HTMLInputElement>('input[name^="token."]')) {
    const section = token.name.split(".")[1];
    if (kind === "full" || kind === "color" && section === "color" ||
      kind === "typography" && (section === "fontFamily" || section === "fontSize")) token.value = "";
  }

  const blocks = input(form, "styleBlockPatch");
  if (blocks?.value) {
    const remaining: StyleDocument = {};
    for (const [block, draft] of Object.entries(parse(blocks.value))) {
      const fields = Object.fromEntries(Object.entries(record(draft)).filter(([address, value]) => {
        const property = address.slice(address.lastIndexOf(".") + 1);
        return kind === "full" ? property === "css" : !belongsToGroup(property, value, kind);
      }));
      setSection(remaining, block, fields);
    }
    blocks.value = serialize(remaining);
  }

  const background = input(form, "styleBackgroundPatch");
  if (kind === "color" && background?.value) {
    const patch = parse(background.value);
    delete patch["color"];
    delete patch["gradient"];
    background.value = serialize(patch);
  }
}

function syncChoices(form: HTMLFormElement, styles: StyleDocument): void {
  const variation = checkedVariation(form);
  const choices = record(styles["presetVariations"]);
  const color = groupSelection(choices, "color");
  const typography = groupSelection(choices, "typography");
  const ids = {
    full: color === undefined && typography === undefined ? variation : undefined,
    color: color ?? (variation.startsWith("global-") ? `colors-${variation.slice("global-".length)}` : variation),
    typography: typography ?? variation,
  };
  for (const button of form.querySelectorAll<HTMLButtonElement>(CHOICE_BUTTON)) {
    const choice = buttonChoice(button);
    if (choice) button.setAttribute("aria-pressed", String(ids[choice.kind] === choice.id));
  }
}

function buttonChoice(button: HTMLButtonElement): { kind: PresetKind; id: string } | undefined {
  const kind = button.dataset["npStylePresetKind"] ?? "color";
  const id = button.dataset["npStylePreset"] ?? button.dataset["elementsVariationChoice"];
  if (id === undefined) return;
  if (kind === "full" || (kind === "color" || kind === "typography") && (id === "" || id.startsWith(PREFIX[kind]))) {
    return { kind, id };
  }
}

function draftBase(form: HTMLFormElement): StyleDocument {
  if (input(form, "styleReset")?.value === "1") return {};
  const revision = input(form, "styleRevision")?.value;
  const restored = revision ? [...form.querySelectorAll<HTMLButtonElement>("button[data-np-theme-revision]")]
    .find((option) => option.dataset["npThemeRevision"] === revision) : undefined;
  return parse(restored?.dataset["styles"] ?? form.dataset["npThemeStyles"]);
}

function checkedVariation(form: HTMLFormElement): string {
  return form.querySelector<HTMLInputElement>('input[name="variation"]:checked')?.value ?? "";
}

function groupSelection(source: StyleDocument, group: PresetGroup): string | undefined {
  const id = source[group];
  return typeof id === "string" && (id === "" || id.startsWith(PREFIX[group])) ? id : undefined;
}

function belongsToGroup(name: string, value: unknown, group: PresetGroup): boolean {
  if (group === "typography") return TYPOGRAPHY_PROPERTIES.has(name);
  return name === "color" || name === "gradient" || name === "background" && isPrimitive(value) ||
    name.endsWith("Color") || name.endsWith("Gradient");
}

function withoutGroup(source: StyleDocument, group: PresetGroup): StyleDocument {
  const result: StyleDocument = { ...source };
  for (const [name, value] of Object.entries(source)) {
    if (belongsToGroup(name, value, group)) delete result[name];
    else if (isRecord(value)) setSection(result, name, withoutGroup(value, group));
  }
  return result;
}

function onlyCustomCss(source: StyleDocument): StyleDocument {
  const css = isPrimitive(source["css"]) ? { css: source["css"] } : {};
  setSection(css, "blocks", blockCss(record(source["blocks"])));
  return css;
}

function blockCss(source: StyleDocument): StyleDocument {
  const result: StyleDocument = {};
  for (const [name, value] of Object.entries(source)) {
    if (name === "css" && isPrimitive(value)) result[name] = value;
    else if (isRecord(value)) setSection(result, name, blockCss(value));
  }
  return result;
}

function setSection(target: StyleDocument, name: string, value: StyleDocument): void {
  if (Object.keys(value).length) {
    Object.defineProperty(target, name, { value, enumerable: true, configurable: true, writable: true });
  } else delete target[name];
}

function input(form: HTMLFormElement, name: string): HTMLInputElement | undefined {
  const field = form.elements.namedItem(name);
  return field instanceof HTMLInputElement ? field : undefined;
}

function isPrimitive(value: unknown): boolean {
  return typeof value === "string" || typeof value === "number" || typeof value === "boolean";
}

function isRecord(value: unknown): value is StyleDocument {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function record(value: unknown): StyleDocument {
  return isRecord(value) ? value : {};
}

function parse(value: string | undefined): StyleDocument {
  try {
    return value ? record(JSON.parse(value)) : {};
  } catch {
    return {};
  }
}

function serialize(value: StyleDocument): string {
  return Object.keys(value).length ? JSON.stringify(value) : "";
}
