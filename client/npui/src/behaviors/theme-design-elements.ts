import { createThemeColorPicker } from "./theme-design-color-picker";
import { STYLE_CUSTOM_COLORS } from "./theme-design-custom-colors";
import { changeStyleScreen } from "./site-style-motion";
import { effectivePresetId } from "./theme-design-presets";
import { initGradientAngle } from "./theme-gradient-angle";
import { gradientAngle, gradientWithDirection, initGradientTrack, parseGradient } from "./theme-gradient-track";

type Channel = "text" | "hoverText" | "background" | "gradient";
type Kind = "colors" | "gradients";
type Preset = { slug: string; name: string; value: string };
type Palette = Record<Kind, Preset[]>;
type Colors = Record<string, Partial<Record<Channel, string>>>;
type Layer = { settings: unknown; styles: unknown };
type Edit = { preset: Preset | undefined; trigger: HTMLButtonElement; initial: string; newPreset: boolean };

const KINDS = ["colors", "gradients"] as const;
const KEYS = { colors: "palette", gradients: "gradients" } as const;
const TYPES = { colors: "color", gradients: "gradient" } as const;
const BACKGROUND_FIELDS = { background: "color", gradient: "gradient" } as const;
const HEX = /^#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})$/i;
const SLUG = /^[a-z0-9][a-z0-9-]{0,63}$/;
const PREFIX = "np-custom-";
const MAX = 50;
const GRADIENT = "linear-gradient(135deg, #3858e9 0%, #ffffff 100%)";

/** 接入站点样式颜色分面；只有真实修改才写回工作区草稿。 */
export function initThemeElements(form: HTMLFormElement): void {
  const root = form.querySelector<HTMLElement>("[data-np-elements]");
  if (!root) return;

  const get = <T extends HTMLElement = HTMLElement>(key: string) => root.querySelector<T>(`[data-elements-${key}]`)!;
  const all = <T extends HTMLElement = HTMLElement>(key: string) => [...root.querySelectorAll<T>(`[data-elements-${key}]`)];
  const elementField = form.querySelector<HTMLInputElement>('input[name="styleElementColorPatch"]')!;
  const paletteField = form.querySelector<HTMLInputElement>('input[name="stylePalettePatch"]')!;
  const backgroundField = form.querySelector<HTMLInputElement>('input[name="styleBackgroundPatch"]')!;
  const layeredPresets = Boolean(form.querySelector('input[name="stylePresetPatch"]'));
  const rows = all("row");
  const tabs = all<HTMLButtonElement>("channel");
  const kinds = all<HTMLButtonElement>("palette-kind");
  const levels = all<HTMLInputElement>("level").filter((input) => !input.disabled);
  const variationButtons = all<HTMLButtonElement>("variation-choice");
  const layers: Layer[] = ["parent", "theme"].map((key) => ({
    settings: json(root.dataset[`${key}Settings`]), styles: json(root.dataset[`${key}Styles`]),
  }));
  const variations = new Map(all("variation").map((item) => [
    item.dataset["elementsVariation"]!, { settings: json(item.dataset["settings"]), styles: json(item.dataset["styles"]) },
  ]));
  const picker = get("picker");
  const options = get("options-menu");
  const optionsButton = get<HTMLButtonElement>("options");
  const channelPanel = get("channel-panel");
  const palettePage = get("palette");
  const addButton = get<HTMLButtonElement>("add");
  const customOptions = get<HTMLButtonElement>("custom-options");
  const customMenu = get("custom-menu");
  const showDetails = get<HTMLButtonElement>("custom-details");
  const removeAll = get<HTMLButtonElement>("custom-remove-all");
  const detailsDone = get<HTMLButtonElement>("details-done");
  const themeFields = root.querySelector<HTMLElement>("[data-elements-theme-fields]");
  const themeOptions = root.querySelector<HTMLButtonElement>("[data-elements-theme-options]");
  const editor = get("editor");
  const advanced = get<HTMLDetailsElement>("advanced");
  const nameInput = get<HTMLInputElement>("name");
  const valueInput = get<HTMLInputElement>("value");
  const type = get<HTMLSelectElement>("gradient-type");
  const angle = get<HTMLInputElement>("gradient-angle");
  const editValue = get<HTMLButtonElement>("edit-value");
  const paletteColor = createThemeColorPicker(root.querySelector<HTMLElement>("#np-palette-custom-color")!, form);
  const elementColorPicker = createThemeColorPicker(root.querySelector<HTMLElement>("#np-element-custom-color")!, form);
  const palettePanel = root.querySelector<HTMLElement>("#np-style-palette-panel")!;
  const applyButton = get<HTMLButtonElement>("apply");
  const track = initGradientTrack(editor.querySelector<HTMLElement>("[data-np-gradient-track]")!, {
    preview: setGradientDraft,
    commit: setGradientDraft,
  });
  const angleDial = initGradientAngle(angle, editor.querySelector<HTMLButtonElement>("[data-gradient-angle-dial]")!, {
    preview: previewAngle,
    commit(degrees) {
      previewAngle(degrees);
      angleSource = undefined;
    },
    cancel() {
      if (angleSource === undefined) return;
      setGradientDraft(angleSource);
      track.setValue(angleSource);
      angleSource = undefined;
    },
  });

  let source: unknown;
  let base: Colors = {};
  let values: Colors = {};
  let inherited: Colors = {};
  const customBase: Palette = { colors: [], gradients: [] };
  const custom: Palette = { colors: [], gradients: [] };
  const available: Palette = { colors: [], gradients: [] };
  let paletteKind: Kind = "colors";
  let paletteDetails = false;
  let anchor: HTMLButtonElement | undefined;
  let element = "";
  let typographyTarget = "text";
  let channel: Channel = "text";
  let editing: Edit | undefined;
  let angleSource: string | undefined;
  const visibility = new Map<string, boolean>();

  const radios = () => [...form.querySelectorAll<HTMLInputElement>('input[name="variation"]')];
  const layersFor = (id: string) => [...layers, variations.get(id)];
  const tokenField = (slug: string) => {
    const field = form.elements.namedItem(`token.color.${slug}`);
    return field instanceof HTMLInputElement ? field : undefined;
  };

  function presetsFor(kind: Kind, id: string, user = false): Preset[] {
    const map = new Map<string, Preset>();
    for (const layer of layersFor(id)) {
      for (const item of presets(read(layer?.settings, "color", KEYS[kind]), kind)) map.set(item.slug, item);
    }
    if (user) {
      for (const item of presets(read(source, "settings", "color", KEYS[kind]), kind, false)) map.set(item.slug, item);
      if (kind === "colors") {
        for (const item of map.values()) {
          const value = tokenField(item.slug)?.value;
          if (value) map.set(item.slug, { ...item, value });
        }
      }
    }
    return [...map.values()];
  }

  function sync(styles: unknown): void {
    source = styles;
    const patch = json(elementField.value);
    base = {};
    values = {};
    for (const row of rows) {
      const key = row.dataset["elementsRow"]!;
      const stored = read(source, "styles");
      const baseFields: Colors[string] = base[key] = {};
      const fields: Colors[string] = values[key] = {};
      for (const field of channelsFor(key)) {
        baseFields[field] = elementColor(stored, key, field);
        fields[field] = key === "background" ? baseFields[field] : string(read(patch, key, field)) ?? baseFields[field];
      }
    }
    syncBackground();
    const palettePatch = json(paletteField.value);
    for (const kind of KINDS) {
      customBase[kind] = presets(read(source, "settings", "color", KEYS[kind]), kind, true);
      const list = read(palettePatch, kind);
      custom[kind] = Array.isArray(list) ? presets(list, kind, true, true) : customBase[kind];
    }
    closeEditor(editor.contains(document.activeElement));
    render();
  }

  function syncBackground(): boolean {
    const patch = json(backgroundField.value);
    const fields = values["background"] ??= {};
    let changed = false;
    for (const [field, key] of Object.entries(BACKGROUND_FIELDS)) {
      const channel = field as keyof typeof BACKGROUND_FIELDS;
      const value = string(read(patch, key)) ?? base["background"]?.[channel] ?? "";
      if (fields[channel] !== value) {
        fields[channel] = value;
        changed = true;
      }
    }
    return changed;
  }

  function commitElements(): void {
    const patch: Colors = {};
    for (const [key, fields] of Object.entries(values)) {
      if (key === "background") continue;
      for (const field of channelsFor(key)) {
        if (fields[field] !== base[key]?.[field]) (patch[key] ??= {})[field] = fields[field] ?? "";
      }
    }
    // 两个入口操作同一份站点背景草稿，编辑颜色时保留图片和其他背景属性。
    const backgroundPatch = { ...record(json(backgroundField.value)) };
    for (const [field, key] of Object.entries(BACKGROUND_FIELDS)) {
      const channel = field as keyof typeof BACKGROUND_FIELDS;
      const value = values["background"]?.[channel] ?? "";
      if (value === (base["background"]?.[channel] ?? "")) delete backgroundPatch[key];
      else backgroundPatch[key] = value;
    }
    write([
      [elementField, serialize(patch)],
      [backgroundField, serialize(backgroundPatch)],
    ]);
  }

  function commitPalette(): void {
    const patch: Partial<Palette> = {};
    for (const kind of KINDS) {
      if (JSON.stringify(custom[kind]) !== JSON.stringify(customBase[kind])) patch[kind] = custom[kind];
    }
    write([[paletteField, serialize(patch)]]);
    publishCustomColors();
  }

  function publishCustomColors(): void {
    form.dispatchEvent(new CustomEvent(STYLE_CUSTOM_COLORS, {
      detail: { colors: custom.colors, stored: customBase.colors },
    }));
  }

  function render(): void {
    const id = effectivePresetId(form, "color");
    inherited = {};
    for (const layer of layersFor(id)) {
      for (const row of rows) {
        const key = row.dataset["elementsRow"]!;
        const fields = inherited[key] ??= {};
        for (const field of channelsFor(key)) {
          const color = elementColor(layer?.styles, key, field);
          if (color) fields[field] = color;
        }
      }
    }
    for (const kind of KINDS) available[kind] = presetsFor(kind, id, true);
    renderRows();
    renderPalette();
    publishCustomColors();
    if (anchor?.closest("[hidden]")) {
      const refocus = picker.contains(document.activeElement);
      closePicker(false);
      if (refocus) optionsButton.focus();
    } else if (anchor) renderPicker();
  }

  const effective = (key: string, field: Channel) => values[key]?.[field] || inherited[key]?.[field] || "";
  const changed = (key: string) => channelsFor(key).some((field) => Boolean(values[key]?.[field]));
  const visible = (key: string) => visibility.get(key) ?? changed(key);

  function describe(value: string, kind: Kind): { label: string; value: string } {
    const slug = presetSlug(value, kind);
    const item = slug && [...custom[kind], ...available[kind]].find((preset) => preset.slug === slug);
    const empty = root!.dataset[kind === "colors" ? "empty" : "emptyGradient"] ?? "";
    return item ? { label: item.name, value: item.value } : { label: slug ?? (value || empty), value: slug ? "" : value };
  }

  function renderRows(): void {
    fill(get("summary"), available.colors.slice(0, 5).map((preset) => preset.value));
    renderTypographySwatch();
    for (const row of rows) {
      const key = row.dataset["elementsRow"]!;
      const fields: Channel[] = key === "caption" || key === "text" ? ["text"] :
        key === "background" ? ["background"] : key === "link" ? ["text", "hoverText"] : ["text", "background"];
      const colors = fields.map((field) => {
        const gradient = field === "background" && effective(key, "gradient");
        return gradient ? describe(gradient, "gradients").value : describe(effective(key, field), "colors").value;
      });
      fill(row.querySelector("[data-elements-row-samples]")!, colors);
      row.querySelector<HTMLButtonElement>("[data-elements-reset]")!.hidden = !changed(key);
      if (/^h[1-6]$/.test(key)) row.hidden = !visible(key);
    }
    for (const input of levels) input.checked = visible(input.dataset["elementsLevel"]!);
    get<HTMLButtonElement>("reset-all").disabled = !Object.keys(values).some(changed);
  }

  function renderTypographySwatch(): void {
    const swatch = form.querySelector<HTMLElement>("[data-typography-color-swatch]");
    if (swatch) paint(swatch, describe(effective(typographyTarget, "text"), "colors").value);
  }

  function renderPalette(): void {
    if (palettePage.hidden) return;
    const kind = paletteKind;
    const active = effectivePresetId(form, "color");
    if (layeredPresets && kind === "colors") {
      for (const { slug, value } of presetsFor(kind, active)) {
        const field = tokenField(slug);
        const input = field?.parentElement?.querySelector<HTMLInputElement>('input[type="color"]');
        if (!field || !input) continue;
        input.dataset["default"] = HEX.test(value) ? hexInput(value) : "#000000";
        input.value = field.value || input.dataset["default"];
      }
    }
    get("palette-theme").hidden = available[kind].length === 0 && (kind === "gradients" || !themeOptions);
    get("theme-swatches").replaceChildren(...available[kind].map((item) => {
      if (kind === "colors" && tokenField(item.slug)) {
        const button = swatchButton(item);
        button.dataset["elementsThemeSlug"] = item.slug;
        return button;
      }
      const node = swatch(item.value);
      node.title = item.name;
      node.setAttribute("role", "img");
      node.setAttribute("aria-label", item.name);
      return node;
    }));
    if (themeOptions) themeOptions.hidden = kind !== "colors";
    if (kind !== "colors") showThemeFields(false);
    customOptions.hidden = custom[kind].length === 0;
    detailsDone.hidden = customOptions.hidden || !paletteDetails;
    if (customOptions.hidden) closeCustomMenu();
    customOptions.setAttribute("aria-label", customOptions.dataset[kind === "colors" ? "colorOptions" : "gradientOptions"] ?? "");
    removeAll.textContent = removeAll.dataset[kind] ?? "";
    showDetails.hidden = paletteDetails;
    const swatches = get("custom-swatches");
    paletteColor.close();
    swatches.toggleAttribute("data-details", paletteDetails);
    swatches.replaceChildren(...custom[kind].map((item) => {
      const button = swatchButton(item);
      button.dataset["elementsCustomSlug"] = item.slug;
      button.id = `np-palette-swatch-${kind}-${item.slug}`;
      button.setAttribute("aria-controls", kind === "colors" ? "np-palette-custom-color" : editor.id);
      if (kind === "colors" && paletteDetails) button.setAttribute("aria-label", (root!.dataset["editColor"] ?? "{0}").replace("{0}", () => item.name));
      button.setAttribute("aria-haspopup", "dialog");
      button.setAttribute("aria-expanded", "false");
      if (!paletteDetails) return button;
      const name = document.createElement("input");
      name.className = "np-input";
      name.type = "text";
      name.maxLength = 100;
      name.value = item.name;
      name.dataset["elementsCustomName"] = item.slug;
      name.setAttribute("aria-label", root!.dataset["presetName"] ?? "");
      const remove = document.createElement("button");
      remove.type = "button";
      remove.className = "pg-element-colors__icon";
      remove.dataset["elementsCustomRemove"] = item.slug;
      labelRemove(remove, item.name);
      remove.textContent = "×";
      const row = document.createElement("div");
      row.className = "pg-element-colors__custom-row";
      row.append(button, name, remove);
      return row;
    }));
    addButton.setAttribute("aria-label", addButton.dataset[kind === "colors" ? "addColor" : "addGradient"] ?? "");
    addButton.disabled = custom[kind].length >= MAX;
    if (kind === "colors") {
      addButton.removeAttribute("aria-haspopup");
      addButton.removeAttribute("aria-expanded");
      addButton.setAttribute("aria-controls", "np-palette-custom-swatches");
    } else {
      addButton.setAttribute("aria-haspopup", "dialog");
      addButton.setAttribute("aria-controls", editor.id);
      addButton.setAttribute("aria-expanded", String(editing?.trigger === addButton));
    }
    get("variations").hidden = kind !== "colors" || variationButtons.length <= 1;
    for (const button of variationButtons) {
      const id = button.dataset["elementsVariationChoice"] ?? "";
      const colors = presetsFor("colors", id);
      const sample = ["base", "contrast", "accent-1", "accent-2"]
        .map((slug) => colors.find((item) => item.slug === slug)?.value);
      fill(button, sample.every(Boolean) ? sample as string[] : colors.slice(0, 4).map((item) => item.value));
      if (!layeredPresets) button.setAttribute("aria-pressed", String(id === active));
    }
  }

  function renderPicker(focus?: string): void {
    if (!anchor) return;
    const kind = channel === "gradient" ? "gradients" : "colors";
    const current = effective(element, channel);
    const shown = describe(current, kind);
    paint(get("selected-sample"), shown.value, true);
    get("selected-label").textContent = shown.label;
    get("selected-value").textContent = shown.label === shown.value ? "" : shown.value;
    editValue.setAttribute("aria-controls", kind === "colors" ? "np-element-custom-color" : editor.id);
    editValue.setAttribute("aria-label", `${root!.dataset[kind === "colors" ? "colorName" : "gradientName"]}: ${shown.label}`);
    get("clear").hidden = !values[element]?.[channel];
    const groups = [
      { label: get("theme-label").textContent ?? "", items: available[kind] },
      { label: get("custom-label").textContent ?? "", items: custom[kind] },
    ];
    const body = get("picker-options");
    body.replaceChildren(...groups.filter(({ items }) => items.length).map(({ label, items }) => {
      const group = document.createElement("div");
      const heading = document.createElement("h4");
      heading.className = "pg-element-colors__eyebrow";
      heading.textContent = label;
      const swatches = document.createElement("div");
      swatches.className = "pg-element-colors__swatches";
      swatches.setAttribute("role", "group");
      swatches.setAttribute("aria-label", label);
      swatches.append(...items.map((item) => {
        const button = swatchButton(item);
        button.dataset["elementsPickSlug"] = item.slug;
        button.setAttribute("aria-pressed", String(presetSlug(current, kind) === item.slug));
        return button;
      }));
      group.append(heading, swatches);
      return group;
    }));
    if (focus) all<HTMLButtonElement>("pick-slug").find((button) => button.dataset["elementsPickSlug"] === focus)?.focus({ preventScroll: true });
    positionPicker();
  }

  function choose(value: string, focus?: string): void {
    const fields = values[element] ??= {};
    const current = fields[channel] ?? "";
    const kind = channel === "gradient" ? "gradients" : "colors";
    const slug = presetSlug(value, kind);
    const initial = inherited[element]?.[channel] ?? "";
    const other = element !== "background" ? (channel === "background" ? "gradient" : channel === "gradient" ? "background" : undefined) : undefined;
    const prior = current || initial;
    const same = prior === value || (slug !== undefined && slug === presetSlug(prior, kind));
    const clearOther = Boolean(value && other && fields[other]);
    if (!clearOther && (same || !current && !value)) return;
    if (clearOther && other) fields[other] = "";
    if (!same) fields[channel] = value;
    commitElements();
    renderRows();
    renderPicker(focus ?? slug);
  }

  function resetElement(key: string): void {
    for (const field of channelsFor(key)) (values[key] ??= {})[field] = "";
  }

  function openPicker(button: HTMLButtonElement, target = button.dataset["elementsOpen"]!, singleChannel?: Channel): void {
    if (anchor === button) {
      closePicker(true);
      return;
    }
    closePicker(false);
    closeOptions();
    anchor = button;
    element = target;
    if (!root!.contains(button)) {
      get("directory").hidden = false;
      palettePage.hidden = true;
      root!.setAttribute("data-external", "");
      // 后台全局隐藏规则同样作用于弹层的祖先，外部入口必须先显示面板容器。
      root!.hidden = false;
      const panel = button.closest("[data-site-style-panel]");
      if (panel) externalNavigation.observe(panel, { subtree: true, attributes: true, attributeFilter: ["hidden"] });
    }
    button.setAttribute("aria-expanded", "true");
    button.setAttribute("aria-controls", picker.id);
    picker.setAttribute("aria-labelledby", button.id);
    const fields = singleChannel ? [singleChannel] : channelsFor(element);
    for (const tab of tabs) {
      const id = tab.dataset["elementsChannel"]!;
      tab.hidden = element === "link" && id === "text" || id === "default" && element !== "link" ||
        !fields.includes(tabChannel(tab));
    }
    const first = tabs.find((tab) => !tab.hidden)!;
    first.parentElement!.hidden = fields.length === 1;
    picker.showPopover();
    setChannel(first);
    (fields.length === 1 ? editValue : first).focus({ preventScroll: true });
  }

  function closePicker(focus: boolean): void {
    if (!anchor) return;
    closeEditor(false);
    picker.hidePopover();
    anchor.setAttribute("aria-expanded", "false");
    if (root!.hasAttribute("data-external")) {
      root!.removeAttribute("data-external");
      root!.hidden = form.dataset["siteStyleSection"] !== "colors";
    }
    externalNavigation.disconnect();
    if (focus && !anchor.closest("[hidden]")) anchor.focus({ preventScroll: true });
    anchor = undefined;
  }

  function positionPicker(): void {
    if (anchor) positionPopup(picker, anchor, false);
    if (editing && editor.hasAttribute("popover")) positionPopup(editor, editing.trigger, true);
  }

  function positionPopup(panel: HTMLElement, trigger: HTMLElement, below: boolean): void {
    const rect = trigger.getBoundingClientRect();
    const frame = root!.closest<HTMLElement>(".pg-design__controls")?.getBoundingClientRect();
    const { clientHeight: height, clientWidth: width } = document.documentElement;
    const size = panel.offsetWidth;
    const left = frame ? frame.left - size - 6 : 0;
    const side = left >= 6;
    const top = below && !side ? rect.bottom + 6 : rect.top;
    const maxTop = height - panel.offsetHeight - 6;
    const above = rect.top - panel.offsetHeight - 6;
    panel.style.left = `${side ? left : Math.min(width - size - 6, Math.max(6, below ? rect.left : rect.right - size))}px`;
    panel.style.top = `${top > maxTop && below && !side && above >= 6 ? above : Math.max(6, Math.min(top, maxTop))}px`;
  }

  function setChannel(tab: HTMLButtonElement): void {
    closeEditor(false);
    channel = tabChannel(tab);
    selectTab(tabs, tab);
    const single = tabs.every((candidate) => candidate === tab || candidate.hidden);
    channelPanel.setAttribute("role", single ? "group" : "tabpanel");
    channelPanel.setAttribute("aria-labelledby", single ? anchor!.id : tab.id);
    renderPicker();
  }

  function closeOptions(focus = false): void {
    options.hidden = true;
    optionsButton.setAttribute("aria-expanded", "false");
    if (focus) optionsButton.focus();
  }

  function closeCustomMenu(focus = false): void {
    customMenu.hidden = true;
    customOptions.setAttribute("aria-expanded", "false");
    if (focus) (customOptions.hidden ? addButton : customOptions).focus({ preventScroll: true });
  }

  function setPaletteDetails(show: boolean): void {
    closeEditor(false);
    closeCustomMenu();
    paletteDetails = show;
    renderPalette();
    if (show) focusPreset(custom[paletteKind][0]?.slug);
    else (customOptions.hidden ? addButton : customOptions).focus({ preventScroll: true });
  }

  function showThemeFields(open: boolean): void {
    if (themeFields) themeFields.hidden = !open;
    themeOptions?.setAttribute("aria-expanded", String(open));
  }

  function showPalette(open: boolean, focus = true): void {
    closePicker(false);
    closeOptions();
    closeEditor(false);
    closeCustomMenu();
    paletteDetails = false;
    get("directory").hidden = open;
    palettePage.hidden = !open;
    showThemeFields(false);
    if (open) {
      renderPalette();
      if (focus) get("palette-title").focus({ preventScroll: true });
    } else if (focus) get("open-palette").focus({ preventScroll: true });
  }

  function navigatePalette(open: boolean): void {
    changeStyleScreen(form, !open, () => {
      showPalette(open);
      form.dispatchEvent(new CustomEvent("np:theme-style-detail", { detail: { detail: open ? "palette" : "" } }));
    });
  }

  function openGradientEditor(trigger: HTMLButtonElement, preset?: Preset, newPreset = false): void {
    closeEditor(false);
    const inPicker = picker.contains(trigger);
    const initial = preset?.value ?? describe(effective(element, channel), "gradients").value;
    get(inPicker ? "picker-editor" : "palette-editor").append(editor);
    editor.hidden = false;
    trigger.setAttribute("aria-expanded", "true");
    if (!inPicker) {
      editor.setAttribute("popover", "manual");
      editor.setAttribute("role", "dialog");
      editor.setAttribute("aria-label", preset?.name ?? trigger.getAttribute("aria-label") ?? "");
    }
    advanced.open = false;
    get("name-field").hidden = inPicker;
    nameInput.value = preset?.name ?? "";
    get("remove").hidden = !preset || newPreset;
    angle.value = "135";
    valueInput.value = validGradient(initial) ? initial : GRADIENT;
    editing = { preset, trigger, initial: valueInput.value, newPreset };
    track.setValue(valueInput.value, true);
    updateEditor();
    if (!inPicker) editor.showPopover();
    positionPicker();
    const control = editor.querySelector<HTMLElement>("[data-gradient-stop]") ?? type;
    control.focus({ preventScroll: true });
  }

  function closeEditor(focus: boolean): void {
    paletteColor.close(focus);
    elementColorPicker.close(focus);
    if (!editing) return;
    const previous = editing;
    editing = undefined;
    angleSource = undefined;
    track.setValue("", true);
    angle.disabled = true;
    angleDial.setValue(angle.valueAsNumber);
    if (editor.hasAttribute("popover")) {
      editor.hidePopover();
      editor.removeAttribute("popover");
      editor.removeAttribute("role");
      editor.removeAttribute("aria-label");
    }
    editor.hidden = true;
    previous.trigger.setAttribute("aria-expanded", "false");
    positionPicker();
    if (focus) {
      if (previous.trigger.isConnected && !previous.trigger.disabled) previous.trigger.focus({ preventScroll: true });
      else if (previous.preset) focusPreset(previous.preset.slug);
    }
  }

  function focusPreset(slug?: string): void {
    (all<HTMLButtonElement>("custom-slug").find((button) => button.dataset["elementsCustomSlug"] === slug) ?? addButton)
      .focus({ preventScroll: true });
  }

  function openPaletteColor(button: HTMLButtonElement, preset: Preset): void {
    elementColorPicker.close();
    const sample = button.querySelector<HTMLElement>(".pg-element-colors__swatch")!;
    void paletteColor.toggle(button, {
      value: preset.value,
      commit(value) {
        custom.colors = custom.colors.map((item) => item.slug === preset.slug ? { ...item, value } : item);
        paint(sample, value);
        commitPalette();
      },
      preview(value) {
        paint(sample, value ?? custom.colors.find((item) => item.slug === preset.slug)?.value ?? "");
      },
    });
  }

  function openElementColor(): void {
    const sample = get("selected-sample");
    void elementColorPicker.toggle(editValue, {
      value: describe(effective(element, channel), "colors").value,
      commit: choose,
      preview(value) {
        paint(sample, value ?? describe(effective(element, channel), "colors").value, true);
      },
    });
  }

  function updateEditor(updateTools = true): void {
    if (!editing) return;
    const css = valueInput.value.trim();
    const gradient = parseGradient(css);
    const error = get("error");
    error.hidden = Boolean(gradient);
    error.textContent = gradient ? "" : root!.dataset["invalidGradient"] ?? "";
    valueInput.setAttribute("aria-invalid", String(!gradient));
    applyButton.disabled = !gradient;
    paint(get("editor-sample"), gradient ? css : "", true);
    if (!updateTools) return;
    type.value = gradient?.type ?? "linear";
    if (gradient?.type === "linear") angle.value = gradientAngle(gradient);
    type.disabled = !gradient;
    angle.disabled = gradient?.type !== "linear";
    get("angle-field").hidden = gradient?.type === "radial";
    angleDial.setValue(angle.valueAsNumber);
    track.setValue(css);
  }

  function setGradientDraft(css: string): void {
    if (!editing) return;
    valueInput.value = css;
    updateEditor(false);
  }

  function previewAngle(degrees: number): void {
    if (!editing) return;
    angleSource ??= valueInput.value;
    const gradient = parseGradient(angleSource.trim());
    if (gradient?.type !== "linear") return;
    const css = gradientWithDirection(gradient, "linear", degrees);
    if (css === undefined) return;
    setGradientDraft(css);
    track.setValue(css);
  }

  function applyEditor(): void {
    if (!editing || applyButton.disabled) return;
    const value = valueInput.value.trim();
    const { preset, newPreset, initial } = editing;
    if (preset) {
      const name = nameInput.value.trim() || preset.name;
      const next = { ...preset, name, value };
      custom.gradients = newPreset ? [...custom.gradients, next] : custom.gradients.map((item) => item.slug === preset.slug ? next : item);
      commitPalette();
      closeEditor(false);
      renderPalette();
      focusPreset(preset.slug);
    } else {
      // 只打开并确认已选渐变，不把预设引用或继承值替换为 CSS 副本。
      if (value !== initial || !effective(element, channel)) choose(value);
      closeEditor(true);
    }
  }

  function add(trigger: HTMLButtonElement): void {
    const kind = paletteKind;
    const label = root!.dataset[kind === "colors" ? "colorName" : "gradientName"] ?? "";
    let number = 1;
    while (custom[kind].some((item) => item.name === `${label} ${number}`)) number++;
    const slug = PREFIX + crypto.getRandomValues(new Uint32Array(2)).join("-");
    const preset = { slug, name: `${label} ${number}`, value: kind === "gradients" ? GRADIENT : "#000000" };
    if (kind === "gradients") {
      openGradientEditor(trigger, preset, true);
      return;
    }
    custom[kind] = [...custom[kind], preset];
    commitPalette();
    setPaletteDetails(true);
    focusPreset(preset.slug);
  }

  function removePreset(): void {
    const preset = editing?.preset;
    if (!editing || !preset) return;
    removeCustom("gradients", preset.slug);
  }

  function removeCustom(kind: Kind, slug: string): void {
    const index = custom[kind].findIndex((item) => item.slug === slug);
    if (index < 0) return;
    custom[kind] = custom[kind].filter((item) => item.slug !== slug);
    if (!custom[kind].length) paletteDetails = false;
    commitPalette();
    closeEditor(false);
    renderPalette();
    focusPreset((custom[kind][index] ?? custom[kind][index - 1])?.slug);
  }

  function labelRemove(button: HTMLButtonElement, name: string): void {
    button.setAttribute("aria-label", `${root!.dataset["removePreset"] ?? ""} ${name}`);
  }

  function renameCustom(input: HTMLInputElement): void {
    const slug = input.dataset["elementsCustomName"];
    const preset = custom[paletteKind].find((item) => item.slug === slug);
    if (!preset) return;
    const name = input.value.trim() || preset.name;
    input.value = name;
    if (name === preset.name) return;
    custom[paletteKind] = custom[paletteKind].map((item) => item === preset ? { ...item, name } : item);
    const row = input.parentElement;
    const edit = row?.querySelector<HTMLButtonElement>("[data-elements-custom-slug]");
    const remove = row?.querySelector<HTMLButtonElement>("[data-elements-custom-remove]");
    edit?.setAttribute("aria-label", name);
    if (edit) edit.title = name;
    if (remove) labelRemove(remove, name);
    commitPalette();
  }

  function chooseKind(tab: HTMLButtonElement): void {
    closeEditor(false);
    closeCustomMenu();
    paletteDetails = false;
    paletteKind = tab.dataset["elementsPaletteKind"] as Kind;
    selectTab(kinds, tab);
    palettePanel.setAttribute("aria-labelledby", tab.id);
    renderPalette();
  }

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button") : null;
    if (!button || button.disabled) return;
    const data = button.dataset;
    if (data["elementsChannel"] || data["elementsPaletteKind"]) {
      // 外层也处理 tab；这里的 tab 不属于主表单导航。
      event.stopPropagation();
      if (data["elementsChannel"]) setChannel(button);
      else chooseKind(button);
    } else if (data["elementsOpen"]) openPicker(button);
    else if (button === optionsButton) {
      closePicker(false);
      if (options.hidden) {
        options.hidden = false;
        optionsButton.setAttribute("aria-expanded", "true");
        levels[0]?.focus();
      } else closeOptions();
    } else if (button.hasAttribute("data-elements-reset-all")) {
      for (const key of Object.keys(values)) resetElement(key);
      commitElements();
      renderRows();
      closeOptions(true);
    } else if (data["elementsReset"]) {
      resetElement(data["elementsReset"]);
      commitElements();
      renderRows();
      const row = button.closest<HTMLElement>("[data-elements-row]");
      (row?.hidden ? optionsButton : row?.querySelector<HTMLButtonElement>("[data-elements-open]"))?.focus();
    } else if (button.hasAttribute("data-elements-clear")) {
      choose("");
      editValue.focus();
    } else if (data["elementsPickSlug"]) {
      closeEditor(false);
      const slug = data["elementsPickSlug"];
      const kind = channel === "gradient" ? "gradients" : "colors";
      // 单行背景色板再次选中本地预设时，回到继承值。
      const reset = anchor?.hasAttribute("data-np-bg-open") &&
        presetSlug(values[element]?.[channel] ?? "", kind) === slug;
      choose(reset ? "" : `var:preset|${TYPES[kind]}|${slug}`, slug);
    } else if (button === editValue) {
      if (channel !== "gradient") openElementColor();
      else if (editing) closeEditor(true);
      else openGradientEditor(button);
    } else if (button.hasAttribute("data-elements-open-palette")) navigatePalette(true);
    else if (button.hasAttribute("data-elements-back")) navigatePalette(false);
    else if (button === themeOptions) {
      const open = themeFields?.hidden === true;
      showThemeFields(open);
      if (open) themeFields?.querySelector<HTMLElement>('input[type="color"]')?.focus();
    } else if (data["elementsThemeSlug"]) {
      showThemeFields(true);
      tokenField(data["elementsThemeSlug"])?.parentElement?.querySelector<HTMLInputElement>('input[type="color"]')?.focus();
    } else if (!layeredPresets && data["elementsVariationChoice"] !== undefined) {
      const radio = radios().find((input) => input.value === data["elementsVariationChoice"]);
      if (radio && !radio.checked) radio.click();
    } else if (button === addButton) add(button);
    else if (button === customOptions) {
      closeEditor(false);
      if (customMenu.hidden) {
        customMenu.hidden = false;
        customOptions.setAttribute("aria-expanded", "true");
        (showDetails.hidden ? removeAll : showDetails).focus({ preventScroll: true });
      } else closeCustomMenu(true);
    } else if (button === showDetails) setPaletteDetails(true);
    else if (button === detailsDone) setPaletteDetails(false);
    else if (button === removeAll) {
      custom[paletteKind] = [];
      commitPalette();
      setPaletteDetails(false);
    } else if (data["elementsCustomRemove"]) removeCustom(paletteKind, data["elementsCustomRemove"]);
    else if (data["elementsCustomSlug"]) {
      const preset = custom[paletteKind].find((item) => item.slug === data["elementsCustomSlug"]);
      if (!preset) return;
      if (paletteKind === "colors") openPaletteColor(button, preset);
      else if (editing?.trigger === button) closeEditor(true);
      else openGradientEditor(button, preset);
    } else if (button === applyButton) applyEditor();
    else if (button.hasAttribute("data-elements-cancel")) closeEditor(true);
    else if (button.hasAttribute("data-elements-remove")) removePreset();
    else if (button.hasAttribute("data-np-theme-token-reset")) queueMicrotask(render);
  });

  root.addEventListener("change", (event) => {
    const target = event.target;
    if (target instanceof HTMLInputElement && target.hasAttribute("data-elements-custom-name")) {
      event.stopPropagation();
      renameCustom(target);
    }
    else if (target instanceof HTMLInputElement && levels.includes(target)) {
      visibility.set(target.dataset["elementsLevel"]!, target.checked);
      renderRows();
    }
  });

  root.addEventListener("input", (event) => {
    const target = event.target;
    if (!(target instanceof Element) || !target.closest("[data-np-theme-ui-only]")) return;
    event.stopPropagation();
    if (!editing) return;
    if (target === type || target === angle) {
      const gradient = parseGradient(valueInput.value.trim());
      if (!gradient) return;
      get("angle-field").hidden = type.value === "radial";
      angle.disabled = type.value === "radial";
      if (target === type && !angle.disabled && (!angle.validity.valid || !angle.value)) angle.value = "135";
      if (type.value === "linear" && (!angle.validity.valid || !Number.isFinite(angle.valueAsNumber))) {
        applyButton.disabled = true;
        return;
      }
      const css = gradientWithDirection(gradient, type.value === "radial" ? "radial" : "linear", angle.valueAsNumber);
      if (css === undefined) {
        updateEditor();
        return;
      }
      valueInput.value = css;
      track.setValue(css);
      angleDial.setValue(angle.valueAsNumber);
    } else if (target !== valueInput) return;
    updateEditor(target === valueInput);
  });
  angle.addEventListener("change", () => {
    if (!angle.disabled && (!angle.validity.valid || !angle.value)) updateEditor();
  });

  root.addEventListener("keydown", (event) => {
    const target = event.target;
    if (!(target instanceof HTMLElement)) return;
    if (event.key === "Escape") {
      if (editing && editor.contains(target)) closeEditor(true);
      else if (anchor) closePicker(true);
      else if (!customMenu.hidden) closeCustomMenu(true);
      else if (paletteDetails) setPaletteDetails(false);
      else if (!options.hidden) closeOptions(true);
      else if (themeFields && !themeFields.hidden) {
        showThemeFields(false);
        themeOptions?.focus();
      } else if (!palettePage.hidden) navigatePalette(false);
      else return;
      event.preventDefault();
      event.stopPropagation();
    } else if (target instanceof HTMLInputElement && target.hasAttribute("data-elements-custom-name") && event.key === "Enter" && !event.isComposing) {
      event.preventDefault();
      renameCustom(target);
    } else if (target instanceof HTMLInputElement && editor.contains(target) && event.key === "Enter" && !event.isComposing) {
      event.preventDefault();
      applyEditor();
    } else if (target instanceof HTMLButtonElement) {
      const group = target.hasAttribute("data-elements-channel") ? tabs.filter((tab) => !tab.hidden)
        : target.hasAttribute("data-elements-palette-kind") ? kinds : undefined;
      const next = group && nextTab(group, target, event.key);
      if (!next) return;
      event.preventDefault();
      event.stopPropagation();
      if (group === kinds) chooseKind(next);
      else setChannel(next);
      next.focus();
    }
  });

  form.addEventListener("click", (event) => {
    const path = event.composedPath();
    if (!options.hidden && !path.includes(options) && !path.includes(optionsButton)) closeOptions();
    if (!customMenu.hidden && !path.includes(customMenu) && !path.includes(customOptions)) closeCustomMenu();
    if (editing && editor.hasAttribute("popover") && !path.includes(editor) && !path.includes(editing.trigger)) closeEditor(false);
    if (anchor && !path.includes(picker) && !path.includes(anchor)) closePicker(false);
  });
  form.addEventListener("change", (event) => {
    if (event.target === backgroundField && syncBackground()) render();
    if (event.target instanceof HTMLInputElement && (event.target.name === "variation" || event.target.matches("[data-np-theme-color]"))) {
      // 工作区在同一事件里更新现有主题令牌的真实值。
      queueMicrotask(render);
    }
  });
  root.closest<HTMLElement>(".pg-design__controls")?.addEventListener("scroll", positionPicker, { passive: true });
  const size = new ResizeObserver(positionPicker);
  size.observe(root);
  size.observe(picker);
  size.observe(editor);
  const externalNavigation = new MutationObserver(() => {
    if (anchor?.closest("[hidden]")) closePicker(false);
  });
  const navigation = new MutationObserver(() => {
    if (root.hasAttribute("data-external")) {
      if (root.hidden || form.classList.contains("is-style-preview") || anchor?.closest("[hidden]")) closePicker(false);
    } else if (root.hidden) showPalette(false, false);
    else if (form.classList.contains("is-style-preview") && !root.getClientRects().length) closePicker(false);
  });
  navigation.observe(form, { attributes: true, attributeFilter: ["class"] });
  navigation.observe(root, { attributes: true, attributeFilter: ["hidden"] });

  form.addEventListener("np:theme-style-sync", (event) => {
    if (event instanceof CustomEvent) sync(read(event.detail, "styles"));
  });
  form.addEventListener("np:theme-style-detail-restore", (event) => {
    if (root.hasAttribute("data-external")) return;
    const route = (event as CustomEvent<{ section: string; routeDetail: string; focus: boolean }>).detail;
    const open = route.section === "colors" && route.routeDetail === "palette";
    if (open === palettePage.hidden || (open && route.focus)) showPalette(open, route.focus);
  });
  form.addEventListener("np:theme-open-element-color", (event) => {
    if (!(event instanceof CustomEvent)) return;
    const target = typographyElement(string(read(event.detail, "target")));
    const button = read(event.detail, "anchor");
    if (!target || !rows.some((row) => row.dataset["elementsRow"] === target) ||
      !(button instanceof HTMLButtonElement) || !form.contains(button) || button.closest("[hidden]")) return;
    const requested = read(event.detail, "channel");
    const channel = target === "background" && (requested === "background" || requested === "gradient") ? requested : undefined;
    openPicker(button, target, channel);
  });
  form.addEventListener("np:theme-reset-element-color", (event) => {
    const target = event instanceof CustomEvent ? typographyElement(string(read(event.detail, "target"))) : undefined;
    if (!target || !rows.some((row) => row.dataset["elementsRow"] === target)) return;
    resetElement(target);
    commitElements();
    render();
  });
  form.addEventListener("np:theme-typography-target", (event) => {
    const target = event instanceof CustomEvent ? string(read(event.detail, "target")) : undefined;
    if (!target) return;
    typographyTarget = typographyElement(target)!;
    renderTypographySwatch();
  });
  sync(json(form.dataset["npThemeStyles"]));
}

function serialize(patch: Record<string, unknown>): string {
  return Object.keys(patch).length ? JSON.stringify(patch) : "";
}

function write(changes: [HTMLInputElement, string][]): void {
  const changed = changes.filter(([field, value]) => field.value !== value);
  for (const [field, value] of changed) field.value = value;
  for (const [field] of changed) {
    field.dispatchEvent(new Event("input", { bubbles: true }));
    field.dispatchEvent(new Event("change", { bubbles: true }));
  }
}

function json(value: string | undefined): unknown {
  try { return JSON.parse(value ?? ""); } catch { return undefined; }
}

function read(value: unknown, ...path: string[]): unknown {
  for (const key of path) value = record(value)?.[key];
  return value;
}

function record(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : undefined;
}

function string(value: unknown): string | undefined {
  return typeof value === "string" ? value : undefined;
}

function channelsFor(key: string): readonly Channel[] {
  if (key === "link") return ["text", "hoverText"];
  if (key === "caption" || key === "text") return ["text"];
  return key === "background" ? ["background", "gradient"] : ["text", "background", "gradient"];
}

function typographyElement(target: string | undefined): string | undefined {
  return target === "site" ? "text" : target;
}

function tabChannel(tab: HTMLButtonElement): Channel {
  const id = tab.dataset["elementsChannel"];
  return id === "default" ? "text" : id as Channel;
}

function elementColor(styles: unknown, element: string, channel: Channel): string {
  if (element === "background" && channel === "gradient") {
    return string(read(styles, "background", "gradient")) ?? readColor(styles, channel);
  }
  return readColor(element === "text" || element === "background" ? styles : read(styles, "elements", element), channel);
}

function readColor(node: unknown, channel: Channel): string {
  if (channel === "hoverText") return readColor(read(node, ":hover"), "text");
  return string(read(node, "color", channel)) ?? string(read(node, channel === "text" ? "color" : channel)) ?? "";
}

function presetSlug(value: string, kind: Kind): string | undefined {
  const native = `var:preset|${TYPES[kind]}|`;
  const css = `var(--np-${TYPES[kind]}-`;
  const wp = `var(--wp--preset--${TYPES[kind]}--`;
  const prefix = [css, wp].find((item) => value.startsWith(item));
  const slug = value.startsWith(native) ? value.slice(native.length)
    : prefix && value.endsWith(")") ? value.slice(prefix.length, -1) : undefined;
  return slug && SLUG.test(slug) ? slug : undefined;
}

function presets(raw: unknown, kind: Kind, custom?: boolean, patch = false): Preset[] {
  if (!Array.isArray(raw)) return [];
  return raw.flatMap((item) => {
    const slug = string(read(item, "slug"));
    const value = string(read(item, "value")) ?? string(read(item, TYPES[kind]));
    const isCustom = patch || read(item, "npCustom") === true;
    if (!slug || !SLUG.test(slug) || !value || custom !== undefined && (custom !== isCustom || custom && !slug.startsWith(PREFIX))) return [];
    return [{ slug, name: string(read(item, "name")) || slug, value }];
  });
}

function paint(node: HTMLElement, value: string, checkers = false): void {
  const color = !/[\\]|\b(?:var|url)\s*\(/i.test(value) && CSS.supports("color", value);
  const gradient = !color && validGradient(value);
  node.style.removeProperty("--element-sample");
  node.style.removeProperty("--element-overlay");
  node.dataset["sampleEmpty"] = String(!color && !gradient);
  node.dataset["sampleCheckers"] = String(checkers || value === "transparent");
  if (color || gradient) {
    node.style.setProperty("--element-sample", value);
    node.style.setProperty("--element-overlay", color ? `linear-gradient(${value}, ${value})` : value);
  }
}

function swatch(value: string): HTMLSpanElement {
  const node = document.createElement("span");
  node.className = "pg-element-colors__swatch";
  paint(node, value);
  return node;
}

function swatchButton(item: Preset): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "pg-element-colors__swatch-button";
  button.title = item.name;
  button.setAttribute("aria-label", item.name);
  button.append(swatch(item.value));
  return button;
}

function fill(container: HTMLElement, samples: string[]): void {
  container.replaceChildren(...samples.map(swatch));
}

function selectTab(tabs: HTMLButtonElement[], selected: HTMLButtonElement): void {
  for (const tab of tabs) {
    tab.setAttribute("aria-selected", String(tab === selected));
    tab.tabIndex = tab === selected ? 0 : -1;
  }
}

function nextTab(tabs: HTMLButtonElement[], current: HTMLButtonElement, key: string): HTMLButtonElement | undefined {
  const index = tabs.indexOf(current);
  if (key === "Home") return tabs[0];
  if (key === "End") return tabs.at(-1);
  if (key === "ArrowRight") return tabs[(index + 1) % tabs.length];
  if (key === "ArrowLeft") return tabs[(index - 1 + tabs.length) % tabs.length];
  return undefined;
}

function hexInput(value: string): string {
  const digits = value.slice(1);
  return `#${digits.length <= 4 ? [...digits.slice(0, 3)].map((digit) => digit.repeat(2)).join("") : digits.slice(0, 6)}`;
}

function validGradient(value: string): boolean {
  return Boolean(parseGradient(value));
}
