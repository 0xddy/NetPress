// 区块目录与属性编辑共用主题工作区的草稿、预览及撤销栈。
type RecordValue = Record<string, unknown>;
type ShadowPreset = { slug: string; name: string; value: string };

const sides = ["Top", "Right", "Bottom", "Left"];
const hex = /^#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})$/i;
const colorPreset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/;
const length = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const spacingPreset = /^var\(--np-spacing-[a-z0-9][a-z0-9-]*\)$/;
const lineStyles = ["none", "solid", "dashed", "dotted"];

/** 绑定区块目录与控件，草稿的实际合并仍由服务端校验。 */
export function initThemeBlocks(form: HTMLFormElement): void {
  const root = form.querySelector<HTMLElement>("[data-np-style-blocks]");
  const field = root?.querySelector<HTMLInputElement>('input[name="styleBlockPatch"]');
  const directory = root?.querySelector<HTMLElement>("[data-np-block-directory]");
  const search = root?.querySelector<HTMLInputElement>("[data-np-block-search]");
  const clear = root?.querySelector<HTMLButtonElement>("[data-np-block-clear]");
  const empty = root?.querySelector<HTMLElement>("[data-np-block-empty]");
  const editor = root?.querySelector<HTMLElement>("[data-np-block-editor]");
  const title = editor?.querySelector<HTMLElement>("[data-np-block-title]");
  const variantField = editor?.querySelector<HTMLElement>("[data-np-block-variant-field]");
  const stateField = editor?.querySelector<HTMLElement>("[data-np-block-state-field]");
  const variant = variantField?.querySelector<HTMLSelectElement>("[data-np-block-variant]");
  const state = stateField?.querySelector<HTMLSelectElement>("[data-np-block-state]");
  if (!root || !field || !directory || !search || !empty || !editor || !title) return;

  const buttons = [...directory.querySelectorAll<HTMLButtonElement>("[data-np-block-type]")];
  const controls = [...editor.querySelectorAll<HTMLElement>("[data-np-block-property]")];
  const groups = [...editor.querySelectorAll<HTMLDetailsElement>("[data-np-block-group]")];
  const shadowControl = controls.find((control) => control.dataset["npBlockProperty"] === "shadow");
  const shadowSelect = shadowControl?.querySelector<HTMLSelectElement>("[data-np-block-preset]");
  const shadowOptions = [...shadowSelect?.options ?? []].slice(1);
  const originalShadowSlugs = new Set(userShadows(parse(form.dataset["npThemeStyles"])).map((preset) => preset.slug));
  let source: RecordValue = {};
  let selected: HTMLButtonElement | undefined;
  let properties: string[] = [];
  const variantPrefix = () => variant?.value ? `variant.${variant.value}.` : "";
  const prefix = () => variantPrefix() + (state?.value ? `state.${state.value}.` : "");
  const supports = (key: string) => properties.includes(prefix() + key);
  const changes = () => record(parse(field.value)[selected?.dataset["npBlockType"] ?? ""]);
  const base = () => {
    const block = record(source[selected?.dataset["npBlockType"] ?? ""]);
    const scope = variant?.value ? record(record(block["variations"])[variant.value]) : block;
    return state?.value ? record(record(scope["states"])[state.value]) : scope;
  };
  const current = (key: string) => effective(base(), changes(), key, prefix());
  const publishScope = (active = true) => {
    form.dispatchEvent(new CustomEvent("np:theme-block-scope", { detail: {
      type: active ? selected?.dataset["npBlockType"] : undefined,
      variant: variant?.value ?? "", state: state?.value ?? "",
    } }));
  };
  const configureStates = () => {
    if (!state || !stateField) return;
    let any = false;
    for (const option of state.options) {
      if (!option.value) continue;
      option.disabled = !properties.some((key) => key.startsWith(`${variantPrefix()}state.${option.value}.`));
      any ||= !option.disabled;
    }
    if (state.selectedOptions[0]?.disabled || !any) state.value = "";
    stateField.hidden = !any;
  };
  const refresh = () => {
    const scope = base();
    const patch = changes();
    const selectedPrefix = prefix();
    for (const control of controls) {
      const key = control.dataset["npBlockProperty"] ?? "";
      control.hidden = !supports(key);
      if (!control.hidden) render(control, effective(scope, patch, key, selectedPrefix));
    }
    for (const group of groups) {
      group.hidden = !group.querySelector("[data-np-block-property]:not([hidden])");
    }
  };

  const openVisibleGroup = () => {
    if (groups.some((group) => !group.hidden && group.open)) return;
    const first = groups.find((group) => !group.hidden);
    if (first) first.open = true;
  };

  const open = (button: HTMLButtonElement) => {
    const changed = selected !== button;
    selected = button;
    properties = button.dataset["properties"]?.split(" ") ?? [];
    if (changed && variant && variantField) {
      const choices = Object.entries(parse(button.dataset["npBlockVariants"]));
      const defaultOption = variant.options[0];
      if (defaultOption) variant.replaceChildren(defaultOption, ...choices.flatMap(([id, name]) =>
        typeof name === "string" ? [new Option(name, id)] : []));
      variant.value = "";
      variantField.hidden = choices.length === 0;
    }
    if (changed && state) state.value = "";
    configureStates();
    title.textContent = button.dataset["label"] ?? "";
    directory.hidden = true;
    editor.hidden = false;
    refresh();
    if (changed) {
      const first = groups.find((group) => !group.hidden);
      for (const group of groups) group.open = group === first;
    }
    publishScope();
    title.focus();
  };

  const commit = (control: HTMLElement, value: string) => {
    const type = selected?.dataset["npBlockType"];
    const key = control.dataset["npBlockProperty"];
    if (!type || !key || !supports(key)) return;

    const patch = parse(field.value);
    const changes = record(patch[type]);
    const block = base();
    const path = prefix() + key;
    const previous = override(block, key);
    const shorthand = prefix() ? undefined : shorthandFor(key);
    const remaining = value === "" && shorthand && stored(block[shorthand.name]) && shorthand.keys.every(supports)
      ? shorthand.keys.map((item) => [item, item === key ? "" : effective(block, changes, item)] as const)
      : [];
    // 后端收到完整分组才清除旧简写。重置其中一边时保留其余边的原值。
    if (remaining.length && remaining.every(([item, storedValue]) => !storedValue || valid(item, storedValue))) {
      for (const [item, storedValue] of remaining) changes[item] = storedValue;
    } else if (previous === value && (!shorthand || !shorthand.keys.every((item) => Object.hasOwn(changes, item)))) {
      delete changes[path];
    } else {
      changes[path] = value;
    }
    if (Object.keys(changes).length) patch[type] = changes;
    else delete patch[type];
    const next = Object.keys(patch).length ? JSON.stringify(patch) : "";
    render(control, effective(block, changes, key, prefix()));
    if (next === field.value) return;
    field.value = next;
    if (shorthand) {
      for (const sibling of controls) {
        const property = sibling.dataset["npBlockProperty"] ?? "";
        if (!sibling.hidden && sibling !== control && shorthand.keys.includes(property)) render(sibling, effective(block, changes, property));
      }
    }
    field.dispatchEvent(new Event("change", { bubbles: true }));
  };

  const refreshShadows = (custom: ShadowPreset[]) => {
    if (!shadowSelect || !shadowControl) return;
    const options = new Map(shadowOptions
      .filter((option) => !originalShadowSlugs.has(option.value.slice("var(--np-shadow-".length, -1)))
      .map((option) => [option.value, option]));
    for (const preset of custom) {
      const value = `var(--np-shadow-${preset.slug})`;
      const option = new Option(preset.name, value);
      option.dataset["sample"] = preset.value;
      options.set(value, option);
    }
    const placeholder = shadowSelect.options[0];
    if (placeholder) shadowSelect.replaceChildren(placeholder, ...options.values());
    if (!shadowControl.hidden) {
      updatePreset(shadowControl, current("shadow"));
    }
  };

  const filter = () => {
    const query = search.value.trim().toLocaleLowerCase();
    for (const button of buttons) {
      const text = `${button.dataset["label"]} ${button.dataset["npBlockType"]} ${button.dataset["keywords"]}`;
      button.hidden = !text.toLocaleLowerCase().includes(query);
    }
    empty.hidden = buttons.some((button) => !button.hidden);
    if (clear) clear.hidden = search.value === "";
  };

  const resetSearch = () => {
    search.value = "";
    filter();
    search.focus();
  };

  const showDirectory = (returnFocus = false) => {
    editor.hidden = true;
    directory.hidden = false;
    publishScope(false);
    if (returnFocus) (selected && !selected.hidden ? selected : search).focus();
  };

  root.addEventListener("input", (event) => {
    // 无名的搜索和编辑控件只在写入草稿字段后才标记工作区为脏。
    event.stopPropagation();
    if (event.target === search) filter();
  });

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button") : null;
    if (!button) return;
    if (button.hasAttribute("data-np-block-type")) {
      open(button);
    } else if (button.hasAttribute("data-np-block-back")) {
      showDirectory(true);
    } else if (button === clear) {
      resetSearch();
    } else if (button.hasAttribute("data-np-block-reset")) {
      const control = button.closest<HTMLElement>("[data-np-block-property]");
      if (control) commit(control, "");
    }
  });

  root.addEventListener("change", (event) => {
    const input = event.target;
    if (input === field || !(input instanceof HTMLInputElement || input instanceof HTMLSelectElement)) return;
    if (input === variant || input === state) {
      configureStates();
      refresh();
      openVisibleGroup();
      publishScope();
      return;
    }
    const control = input.closest<HTMLElement>("[data-np-block-property]");
    if (!control) return;
    const key = control.dataset["npBlockProperty"] ?? "";
    if (input instanceof HTMLSelectElement) {
      if (input.value || !control.querySelector("[data-np-block-input]")) commit(control, input.value);
      return;
    }
    const text = input.value.trim();
    if (key === "backgroundImage" && text) {
      const value = current(key);
      if (text === imageUrl(value)) {
        render(control, value);
        return;
      }
    }
    const value = key === "backgroundImage" && text ? JSON.stringify({ url: text }) : text;
    if (text && !valid(key, text)) {
      showError(control, true);
      return;
    }
    commit(control, value);
  });

  root.addEventListener("keydown", (event) => {
    if (event.target === search && event.key === "Escape" && search.value && !event.isComposing) {
      event.preventDefault();
      resetSearch();
      return;
    }
    if (event.key !== "Enter" || event.isComposing || !(event.target instanceof HTMLInputElement) ||
      (event.target !== search && !event.target.hasAttribute("data-np-block-input"))) return;
    event.preventDefault();
    if (event.target === search) {
      const result = buttons.find((button) => !button.hidden);
      if (result) open(result);
    } else {
      event.target.dispatchEvent(new Event("change", { bubbles: true }));
    }
  });

  form.addEventListener("np:theme-open-block", (event) => {
    const type = (event as CustomEvent<{ type: string }>).detail?.type;
    const button = buttons.find((entry) => entry.dataset["npBlockType"] === type);
    if (button) open(button);
  });
  form.addEventListener("np:theme-block-directory", () => showDirectory());
  form.addEventListener("np:theme-style-sync", (event) => {
    const styles = record((event as CustomEvent<{ styles: unknown }>).detail?.styles);
    source = record(record(styles["styles"])["blocks"]);
    const shadowPatch = form.elements.namedItem("styleShadowPresets");
    const shadows = shadowPatch instanceof HTMLInputElement && shadowPatch.value
      ? readShadows(json(shadowPatch.value)) : userShadows(styles);
    refreshShadows(shadows);
    refresh();
  });
  form.addEventListener("np:theme-shadow-options", (event) => {
    refreshShadows(readShadows((event as CustomEvent<{ presets: unknown }>).detail?.presets));
  });
}

function render(control: HTMLElement, value: string): void {
  const key = control.dataset["npBlockProperty"];
  const text = control.querySelector<HTMLInputElement>("[data-np-block-input]");
  const reset = control.querySelector<HTMLButtonElement>("[data-np-block-reset]");
  const inherited = control.querySelector<HTMLElement>("[data-np-block-inherited]");
  if (text) text.value = key === "backgroundImage" ? imageUrl(value) : value;
  if (reset) reset.disabled = !value;
  if (inherited) inherited.hidden = Boolean(value);
  showError(control, false);
  updatePreset(control, value);
}

function updatePreset(control: HTMLElement, value: string): void {
  const key = control.dataset["npBlockProperty"];
  const select = control.querySelector<HTMLSelectElement>("[data-np-block-preset]");
  const color = control.querySelector<HTMLInputElement>("[data-np-block-color]");
  const sample = control.querySelector<HTMLElement>("[data-np-block-sample]");
  const preset = [...select?.options ?? []].find((option) => option.value === value);
  if (select) select.value = preset?.value ?? "";
  const visual = preset?.dataset["sample"] ?? value;
  if (color) {
    const short = /^#([\da-f])([\da-f])([\da-f])[\da-f]?$/i.exec(visual);
    color.value = short ? `#${short[1]}${short[1]}${short[2]}${short[2]}${short[3]}${short[3]}`
      : /^#[\da-f]{6}(?:[\da-f]{2})?$/i.test(visual) ? visual.slice(0, 7) : "#000000";
  }
  if (sample) {
    const property = key === "shadow" ? "box-shadow" : "background-image";
    sample.style.removeProperty(property);
    if (visual && (key === "shadow" ? validShadow(visual) : validGradient(visual))) sample.style.setProperty(property, visual);
    sample.hidden = !sample.style.getPropertyValue(property);
  }
}

function showError(control: HTMLElement, invalid: boolean): void {
  const error = control.querySelector<HTMLElement>("[data-np-block-error]");
  const input = control.querySelector<HTMLInputElement>("[data-np-block-input]");
  if (error) error.hidden = !invalid;
  if (invalid) input?.setAttribute("aria-invalid", "true");
  else input?.removeAttribute("aria-invalid");
}

function effective(block: RecordValue, patch: RecordValue, key: string, prefix = ""): string {
  const value = patch[prefix + key];
  return typeof value === "string" ? value : override(block, key);
}

function override(block: RecordValue, key: string): string {
  if (key === "linkColor" || key === "headingColor") {
    const target = record(record(block["elements"])[key === "linkColor" ? "link" : "heading"]);
    return stored(record(target["color"])["text"])
      .replace(/^var:preset\|color\|([a-z0-9-]+)$/, "var(--np-color-$1)")
      .replace(/^var\(--wp--preset--color--([a-z0-9-]+)\)$/, "var(--np-color-$1)");
  }
  const value = block[key];
  if (key === "backgroundImage") return value && typeof value === "object" ? JSON.stringify(value) : stored(value);
  if (key === "shadow") return stored(value).replace(/^var:preset\|shadow\|([a-z0-9-]+)$/, "var(--np-shadow-$1)")
    .replace(/^var\(--wp--preset--shadow--([a-z0-9-]+)\)$/, "var(--np-shadow-$1)");
  const direct = stored(value);
  if (direct) return direct;

  const group = shorthandFor(key);
  const parts = group ? stored(block[group.name]).trim().split(/ +/).filter(Boolean) : [];
  if (!group || !parts.length) return "";
  if (group.name === "margin" || group.name === "padding") {
    if (parts.length > 4 || !parts.every((part) => valid(key, part))) return "";
    const [top, right = top, bottom = top, left = right] = parts;
    return [top, right, bottom, left][group.keys.indexOf(key)] ?? "";
  }
  const width = parts.find((part) => length.test(part));
  const style = parts.find((part) => lineStyles.includes(part));
  if (key.endsWith("Width")) return width ?? "";
  if (key.endsWith("Style")) return style ?? "";
  return parts.filter((part) => part !== width && part !== style).join(" ");
}

function shorthandFor(key: string): { name: string; keys: string[] } | undefined {
  const spacing = /^(margin|padding)(Top|Right|Bottom|Left)$/.exec(key)?.[1];
  if (spacing) return { name: spacing, keys: sides.map((side) => spacing + side) };
  const border = /^(border(?:Top|Right|Bottom|Left)?)(Width|Style|Color)$/.exec(key)?.[1];
  if (border) return { name: border, keys: ["Width", "Style", "Color"].map((part) => border + part) };
  return undefined;
}

function valid(key: string, value: string): boolean {
  if (key === "color" || key.endsWith("Color")) {
    return hex.test(value) || colorPreset.test(value) && (!key.startsWith("border") || value.length <= 256);
  }
  if (key.startsWith("border")) return key.endsWith("Style") ? lineStyles.includes(value) : value.length <= 64 && length.test(value);
  if (key.startsWith("margin") && value.startsWith("-")) return value !== "-0" && length.test(value.slice(1));
  if (key.startsWith("margin") || key.startsWith("padding") || key.endsWith("Gap")) return length.test(value) || spacingPreset.test(value);
  switch (key) {
    case "fontFamily": return /^var\(--np-font-family-[a-z0-9][a-z0-9-]*\)$/.test(value);
    case "fontSize": return length.test(value) && !value.endsWith("%") || /^var\(--np-font-size-[a-z0-9][a-z0-9-]*\)$/.test(value);
    case "fontWeight": return /^(?:normal|bold|[1-9]\d{0,2}|1000)$/.test(value);
    case "lineHeight": return /^(?:\d+(?:\.\d+)?|\.\d+)$/.test(value);
    case "letterSpacing": return value === "normal" || length.test(value) || value.startsWith("-") && value !== "-0" && length.test(value.slice(1));
    case "minHeight": return length.test(value);
    case "width": return value.length <= 64 && length.test(value) || value.length <= 128 && /^var:preset\|dimension\|[a-z0-9][a-z0-9-]*$/.test(value);
    case "backgroundImage": return safeImageUrl(value);
    case "backgroundSize": return value.length <= 64 && (length.test(value) || ["cover", "contain", "auto"].includes(value));
    case "backgroundPosition": return value.length <= 64 && validPosition(value);
    case "shadow": return validShadow(value);
    case "gradient": return validGradient(value);
    default: return false;
  }
}

function validPosition(value: string): boolean {
  if (/^(left|center|right) (top|center|bottom)$/.test(value)) return true;
  const parts = value.split(" ");
  return parts.length === 2 && parts.every((part) => part === "0" || /^(?:\d+(?:\.\d+)?|\.\d+)%$/.test(part) && Number(part.slice(0, -1)) <= 100);
}

function validGradient(value: string): boolean {
  if (/^var\(--wp--preset--gradient--[a-z0-9][a-z0-9-]*\)$/.test(value)) return true;
  if (value.length > 4096) return false;
  const stops = /^(?:linear-gradient\((?:-?\d{1,3}(?:\.\d+)?deg, *)?|radial-gradient\((?:circle, *)?)([^\r\n]+)\)$/.exec(value)?.[1]
    ?.split(/, *(?![^()]*\))/);
  if (!stops || stops.length < 2 || stops.length > 32) return false;
  let previous = 0;
  for (const stop of stops) {
    const match = /^(#[\da-fA-F]+|rgba?\( *\d{1,3} *, *\d{1,3} *, *\d{1,3}(?: *, *(?:0?\.\d+|[01](?:\.0+)?))? *\))(?: +(\d{1,3}(?:\.\d+)?)%)?$/.exec(stop);
    if (!match?.[1] || (match[1].startsWith("#") && !hex.test(match[1]))) return false;
    const position = Number(match[2] ?? previous);
    if (position < previous || position > 100) return false;
    previous = position;
  }
  return true;
}

function validShadow(value: string): boolean {
  if (value.length > 2048 || !/^[a-z\d#%.,()+*/! _\t-]+$/i.test(value) || value.includes("/*")) return false;
  const functions = /^(?:rgb|rgba|hsl|hsla|oklch|oklab|color|color-mix|linear-gradient|radial-gradient|repeating-linear-gradient|repeating-radial-gradient|calc|min|max|clamp|var)$/i;
  return [...value.matchAll(/([a-z_-][a-z\d_-]*)\(/gi)].every((match) => functions.test(match[1] ?? "")) &&
    (globalThis.CSS?.supports("box-shadow", value) ?? true);
}

function safeImageUrl(value: string): boolean {
  if (value.length > 4096 || /[\p{Cc}\\"<>]/u.test(value) || JSON.stringify({ url: value }).length > 8192) return false;
  if (value.startsWith("/")) return !value.startsWith("//");
  if (!/^https?:\/\//i.test(value)) return false;
  try {
    const url = new URL(value);
    return Boolean(url.hostname) && !url.username && !url.password;
  } catch {
    return false;
  }
}

function imageUrl(value: string): string {
  return stored(parse(value)["url"]);
}

function userShadows(styles: RecordValue): ShadowPreset[] {
  return readShadows(record(record(styles["settings"])["shadow"])["presets"]);
}

function readShadows(value: unknown): ShadowPreset[] {
  if (!Array.isArray(value)) return [];
  const presets: ShadowPreset[] = [];
  for (const item of value) {
    const { slug, name, value: sample } = record(item);
    if (typeof slug === "string" && /^[a-z0-9][a-z0-9-]{0,63}$/.test(slug) && typeof name === "string" && name.trim() &&
      typeof sample === "string" && validShadow(sample)) presets.push({ slug, name, value: sample });
  }
  return presets;
}

function parse(value?: string): RecordValue {
  return record(json(value));
}

function json(value?: string): unknown {
  try { return value ? JSON.parse(value) : undefined; } catch { return undefined; }
}

function record(value: unknown): RecordValue {
  return value && typeof value === "object" && !Array.isArray(value) ? value as RecordValue : {};
}

function stored(value: unknown): string {
  return typeof value === "string" || typeof value === "number" ? String(value) : "";
}
