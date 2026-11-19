// 区块目录与属性编辑共用主题工作区的草稿、预览及撤销栈。
import { pickMedia } from "./media-picker";
import { changeStyleScreen } from "./site-style-motion";
import { initBlockBorders } from "./theme-design-block-borders";
import type { BlockControlSurface } from "./theme-design-block-control";
import { initBlockDimensions } from "./theme-design-block-dimensions";
import { initBlockTypography } from "./theme-design-block-typography";
import { createThemeColorPicker, paintThemeColorSwatch } from "./theme-design-color-picker";
import { reportCss, validCss } from "./theme-design-css";
import { bindStyleCustomColors } from "./theme-design-custom-colors";

type RecordValue = Record<string, unknown>;
type ShadowPreset = { slug: string; name: string; value: string };

const sides = ["Top", "Right", "Bottom", "Left"];
const corners = ["TopLeft", "TopRight", "BottomRight", "BottomLeft"];
const hex = /^#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})$/i;
const colorPreset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/;
const length = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const spacingPreset = /^var\(--np-spacing-[a-z0-9][a-z0-9-]*\)$/;
const lineStyles = ["none", "solid", "dashed", "dotted"];
const imageOptions = ["backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment"];
const enhancedTypography = new Set(["fontFamily", "fontSize", "fontStyle", "fontWeight", "lineHeight", "letterSpacing"]);
const enhancedDimensions = new Set(["width", "minHeight", "minWidth", "blockGap", "rowGap", "columnGap"]);
const elementField = /^(link|heading|button|h[1-6])(BackgroundColor|Color|Gradient)$/;
const blockCssMax = 8192;
// eslint-disable-next-line no-control-regex -- 空白判定包含 U+0009 至 U+000D。
const whitespace = /^[\u0009-\u000d\u0085\p{Z}]*$/u;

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
  const variantChoices = variantField?.querySelector<HTMLElement>("[data-np-block-variant-choices]");
  const defaultVariant = variantChoices?.querySelector<HTMLButtonElement>("[data-np-block-variant-choice]");
  const stateField = editor?.querySelector<HTMLElement>("[data-np-block-state-field]");
  const variant = variantField?.querySelector<HTMLSelectElement>("[data-np-block-variant]");
  const state = stateField?.querySelector<HTMLSelectElement>("[data-np-block-state]");
  const stateMenu = stateField?.querySelector<HTMLButtonElement>("[data-np-block-state-menu]");
  const statePopup = stateField?.querySelector<HTMLElement>("[data-np-block-state-popover]");
  const stateValue = stateField?.querySelector<HTMLElement>("[data-np-block-state-value]");
  const pseudoGroup = statePopup?.querySelector<HTMLElement>("[data-np-block-pseudo-group]");
  const viewportGroup = statePopup?.querySelector<HTMLElement>("[data-np-block-viewport-group]");
  if (!root || !field || !directory || !search || !empty || !editor || !title) return;

  const buttons = [...directory.querySelectorAll<HTMLButtonElement>("[data-np-block-type]")];
  const count = directory.querySelector<HTMLElement>("[data-np-block-result-count]");
  const counts = [root.dataset["countOne"], root.dataset["countMany"]];
  const siteEditor = root.hasAttribute("data-np-block-site-editor");
  const cssEditor = editor.querySelector<HTMLTextAreaElement>("textarea[data-np-css-editor][data-np-block-input]");
  const cssControl = cssEditor?.closest<HTMLElement>('[data-np-block-property="css"]');
  const controls = [...editor.querySelectorAll<HTMLElement>("[data-np-block-property]")];
  const groups = [...editor.querySelectorAll<HTMLDetailsElement>("[data-np-block-group]")];
  const elementGroups = [...editor.querySelectorAll<HTMLDetailsElement>("[data-np-block-element]")];
  const imageControl = controls.find((control) => control.dataset["npBlockProperty"] === "backgroundImage");
  const imagePicker = imageControl?.querySelector<HTMLButtonElement>("[data-np-block-image-pick]");
  const focal = editor.querySelector<HTMLElement>("[data-np-block-focal]");
  const widthPresets = editor.querySelector<HTMLElement>('[data-np-block-property="width"] [data-np-block-presets]');
  const shadowControl = controls.find((control) => control.dataset["npBlockProperty"] === "shadow");
  const shadowSelect = shadowControl?.querySelector<HTMLSelectElement>("[data-np-block-preset]");
  const shadowOptions = [...shadowSelect?.options ?? []].slice(1);
  const originalShadowSlugs = new Set(userShadows(parse(form.dataset["npThemeStyles"])).map((preset) => preset.slug));
  let source: RecordValue = {};
  let settings: RecordValue = {};
  let selected: HTMLButtonElement | undefined;
  let properties: string[] = [];
  let activeVariant = "";
  let viewport = "";
  let cssDraftPending = false;
  const viewportButtons = [...viewportGroup?.querySelectorAll<HTMLButtonElement>("[data-np-block-viewport]") ?? []];
  const pseudoButtons = [...state?.options ?? []].map(option => {
    const button = document.createElement("button");
    button.type = "button";
    button.dataset["npBlockPseudo"] = option.value;
    button.setAttribute("role", "menuitemradio");
    button.textContent = option.text;
    pseudoGroup?.append(button);
    return button;
  });
  const variantPrefix = () => activeVariant ? `variant.${activeVariant}.` : "";
  const viewportPrefix = () => variantPrefix() + (viewport ? `viewport.${viewport}.` : "");
  const prefix = () => viewportPrefix() + (state?.value ? `state.${state.value}.` : "");
  const supports = (key: string) => properties.includes(prefix() + key);
  const changes = () => record(parse(field.value)[selected?.dataset["npBlockType"] ?? ""]);
  const base = () => {
    const block = record(source[selected?.dataset["npBlockType"] ?? ""]);
    const branch = activeVariant ? record(record(block["variations"])[activeVariant]) : block;
    const scope = viewport ? record(branch[`@${viewport}`]) : branch;
    return state?.value ? record(record(scope["states"])[state.value] ?? scope[`:${state.value}`]) : scope;
  };
  const previous = (key: string) => {
    if (key !== "lightboxEnabled") return override(base(), key);
    const block = record(record(settings["blocks"])[selected?.dataset["npBlockType"] ?? ""]);
    const scope = activeVariant ? record(record(block["variations"])[activeVariant]) : block;
    return stored(record(scope["lightbox"])["enabled"]);
  };
  const current = (key: string) => effective(base(), changes(), key, prefix(), previous(key));
  const writePatch = (patch: RecordValue, type: string, updates: RecordValue) => {
    if (Object.keys(updates).length) patch[type] = updates;
    else delete patch[type];
    const next = Object.keys(patch).length ? JSON.stringify(patch) : "";
    if (field.value === next) return false;
    field.value = next;
    return true;
  };
  const stageCssDraft = () => {
    const type = selected?.dataset["npBlockType"];
    if (!cssEditor || !cssControl || !type || editor.hidden || !supports("css")) return false;
    const value = cssDraftValue(cssEditor.value);
    const patch = parse(field.value);
    const blockChanges = record(patch[type]);
    const address = prefix() + "css";
    if (previous("css") === value) delete blockChanges[address];
    else blockChanges[address] = value;
    renderResetState(cssControl, value);
    if (!writePatch(patch, type, blockChanges)) return false;
    cssDraftPending = true;
    return true;
  };
  const commitCssDraft = () => {
    if (!cssDraftPending) return;
    cssDraftPending = false;
    field.dispatchEvent(new Event("change", { bubbles: true }));
  };
  const publishScope = (active = true, restoring = false) => {
    form.dispatchEvent(new CustomEvent("np:theme-block-scope", { detail: {
      type: active ? selected?.dataset["npBlockType"] : undefined,
      variant: activeVariant, state: state?.value ?? "", viewport, restoring,
    } }));
  };
  const announceDetail = (active = true) => {
    const type = active ? selected?.dataset["npBlockType"] ?? "" : "";
    const detail = type && activeVariant ? `${type}/variations/${activeVariant}` : type;
    form.dispatchEvent(new CustomEvent("np:theme-style-detail", { detail: { detail } }));
  };
  const configureStates = () => {
    if (!state || !stateField) return;
    let any = false;
    let devices = false;
    for (const button of viewportButtons) {
      const value = button.dataset["npBlockViewport"]!;
      button.hidden = Boolean(value) && !properties.some(key => key.startsWith(`${variantPrefix()}viewport.${value}.`));
      button.setAttribute("aria-checked", String(viewport === value));
      devices ||= Boolean(value) && !button.hidden;
    }
    for (const option of state.options) {
      if (!option.value) continue;
      option.disabled = !properties.some((key) => key.startsWith(`${viewportPrefix()}state.${option.value}.`));
      any ||= !option.disabled;
    }
    if (state.selectedOptions[0]?.disabled || !any) state.value = "";
    if (pseudoGroup) pseudoGroup.hidden = !any;
    if (viewportGroup) viewportGroup.hidden = !devices;
    for (const button of pseudoButtons) {
      const value = button.dataset["npBlockPseudo"]!;
      button.hidden = Boolean(state.querySelector<HTMLOptionElement>(`option[value="${value}"]`)?.disabled);
      button.setAttribute("aria-checked", String(state.value === value));
    }
    if (stateValue) {
      const device = viewport && viewportButtons.find(button => button.dataset["npBlockViewport"] === viewport)?.textContent;
      const pseudo = state.value && state.selectedOptions[0]?.text;
      stateValue.textContent = [device, pseudo].filter(Boolean).join(" · ");
      stateValue.hidden = !stateValue.textContent;
    }
    stateField.hidden = !any && !devices;
  };
  let renderAdvanced = () => {};
  const refresh = () => {
    const url = imageUrl(current("backgroundImage"));
    if (focal) focal.style.backgroundImage = url ? "url(" + JSON.stringify(url) + ")" : "";
    const imageActive = supports("backgroundImage") && Boolean(url);
    for (const control of controls) {
      const key = control.dataset["npBlockProperty"] ?? "";
      control.hidden = !supports(key) || imageOptions.includes(key) && !imageActive;
      if (!control.hidden) render(control, current(key));
    }
    if (widthPresets) widthPresets.hidden = selected?.dataset["npBlockType"] !== "core/button";
    for (const group of [...groups, ...elementGroups]) {
      group.hidden = !group.querySelector("[data-np-block-property]:not([hidden])");
    }
    renderAdvanced();
  };

  const openVisibleGroup = () => {
    if (groups.some((group) => !group.hidden && group.open)) return;
    const first = groups.find((group) => !group.hidden);
    if (first) first.open = true;
  };

  const variantButton = (value: string) => [...variantChoices?.querySelectorAll<HTMLButtonElement>("[data-np-block-variant-choice]") ?? []]
    .find((button) => button.dataset["npBlockVariantChoice"] === value);
  const setVariant = (value: string) => {
    activeVariant = value;
    if (variant) variant.value = value;
    editor.toggleAttribute("data-np-block-variant-active", Boolean(value));
    if (variantChoices && variantField) {
      variantField.hidden = Boolean(value || state?.value || viewport) || variantChoices.childElementCount < 2;
    }
    for (const button of variantChoices?.querySelectorAll<HTMLButtonElement>("[data-np-block-variant-choice]") ?? []) {
      button.setAttribute("aria-pressed", String(button.dataset["npBlockVariantChoice"] === value));
    }
    title.textContent = (activeVariant && variantButton(activeVariant)?.textContent) || selected?.dataset["label"] || "";
  };

  const open = (button: HTMLButtonElement, focus = true, routeVariant?: string, restoring = false) => {
    commitCssDraft();
    const changed = selected !== button;
    selected = button;
    properties = button.dataset["properties"]?.split(" ") ?? [];
    if (changed && variantField) {
      const choices = Object.entries(parse(button.dataset["npBlockVariants"]))
        .filter((entry): entry is [string, string] => typeof entry[1] === "string");
      const defaultOption = variant?.options[0];
      if (defaultOption) variant?.replaceChildren(defaultOption, ...choices.map(([id, name]) => new Option(name, id)));
      if (variantChoices && defaultVariant) variantChoices.replaceChildren(defaultVariant, ...choices.map(([id, name]) => {
        const choice = defaultVariant.cloneNode(false) as HTMLButtonElement;
        choice.dataset["npBlockVariantChoice"] = id;
        choice.textContent = name;
        return choice;
      }));
      variantField.hidden = choices.length === 0;
    }
    if (changed || (routeVariant !== undefined && routeVariant !== activeVariant)) {
      if (state) state.value = "";
      viewport = "";
    }
    setVariant(routeVariant ?? (changed ? "" : activeVariant));
    configureStates();
    directory.hidden = true;
    editor.hidden = false;
    refresh();
    if (changed) {
      const first = groups.find((group) => !group.hidden);
      for (const group of editor.querySelectorAll<HTMLDetailsElement>("[data-np-block-fold]")) {
        group.open = siteEditor ? groups.includes(group) && !group.hasAttribute("data-np-block-advanced") : group === first;
      }
    }
    publishScope(true, restoring);
    if (focus) title.focus();
  };

  const commitValues = (values: Record<string, string>) => {
    const type = selected?.dataset["npBlockType"];
    const updates = new Map(Object.entries(values).filter(([key, value]) => supports(key) && (!value || valid(key, value))));
    if (!type || !updates.size) return;
    commitCssDraft();

    const patch = parse(field.value);
    const changes = record(patch[type]);
    const block = base();
    const address = prefix();
    const forced = new Set<string>();
    for (const key of [...updates.keys()]) {
      const group = shorthandFor(key);
      if (!group || !shorthandValue(block, group.name) || !group.keys.every(supports)) continue;
      const remaining = group.keys.map(item => [item, updates.get(item) ?? effective(block, changes, item, address)] as const);
      if (remaining.some(([item, value]) => value && !valid(item, value))) continue;
      for (const [item, value] of remaining) {
        updates.set(item, value);
        forced.add(item);
      }
    }
    // 简写按整组替换。单次操作的全部属性共用一个历史点。
    for (const [key, value] of updates) {
      if (!forced.has(key) && previous(key) === value) delete changes[address + key];
      else changes[address + key] = value;
    }
    const changed = writePatch(patch, type, changes);
    refresh();
    if (changed) field.dispatchEvent(new Event("change", { bubbles: true }));
  };

  const commit = (control: HTMLElement, value: string, extras: Record<string, string> = {}) => {
    const key = control.dataset["npBlockProperty"];
    if (key) commitValues({ ...extras, [key]: value });
  };

  bindStyleCustomColors(form, editor, "block", () => {
    if (!selected) return;
    for (const control of controls) {
      if (control.querySelector('[data-np-style-custom-colors="block"]')) updatePreset(control, current(control.dataset["npBlockProperty"]!));
    }
  });

  for (const control of controls) {
    const trigger = control.querySelector<HTMLButtonElement>("[data-np-style-color-toggle]");
    const panel = control.querySelector<HTMLElement>("[data-np-style-color-picker]");
    const outer = control.querySelector<HTMLElement>(".pg-design__block-field-popover");
    const opener = control.querySelector<HTMLButtonElement>("[data-np-block-field-toggle]");
    if (!trigger || !panel || !outer || !opener) continue;

    const picker = createThemeColorPicker(panel, form);
    trigger.addEventListener("click", () => {
      const key = control.dataset["npBlockProperty"]!;
      const sample = trigger.querySelector<HTMLElement>("[data-np-style-color-sample]")!;
      void picker.toggle(trigger, {
        value: sample.style.backgroundColor || current(key),
        commit: (value) => commit(control, value),
        preview: (value) => value ? paintThemeColorSwatch(trigger, value) : updatePreset(control, current(key)),
      });
    });
    outer.addEventListener("beforetoggle", (event) => {
      if ((event as ToggleEvent).newState === "closed") picker.close();
    });
    outer.addEventListener("keydown", (event) => {
      if (event.key !== "Escape" || event.isComposing || !outer.matches(":popover-open")) return;
      event.preventDefault();
      event.stopPropagation();
      outer.hidePopover();
      opener.focus({ preventScroll: true });
    });
  }

  if (siteEditor) {
    const surface: BlockControlSurface = {
      read: current,
      supports,
      write: commitValues,
      scope: () => `${selected?.dataset["npBlockType"] ?? ""}/${prefix()}`,
    };
    const typography = initBlockTypography(form, surface);
    const dimensions = initBlockDimensions(form, surface);
    const borders = initBlockBorders(form, surface);
    for (const control of controls) {
      const key = control.dataset["npBlockProperty"] ?? "";
      if (typography && enhancedTypography.has(key) ||
          dimensions && (enhancedDimensions.has(key) || /^(margin|padding)(Top|Right|Bottom|Left)$/.test(key)) ||
          borders && /^border(?:TopLeft|TopRight|BottomRight|BottomLeft|Top|Right|Bottom|Left)?(?:Width|Style|Color|Radius)$/.test(key)) {
        control.setAttribute("data-np-block-replaced", "");
      }
    }
    renderAdvanced = () => { typography?.(); dimensions?.(); borders?.(); };
  }

  const removeImage = (control: HTMLElement) => {
    commit(control, "", Object.fromEntries(imageOptions.map((key) => [key, ""])));
    imagePicker?.focus();
  };

  const chooseImage = () => {
    if (!imagePicker || !imageControl) return;
    const choice = selected;
    const scope = prefix();
    imagePicker.focus();
    void pickMedia({ mime: "image/", title: imagePicker.dataset["title"] }).then((items) => {
      const image = items?.[0];
      if (!image || !root.isConnected || editor.hidden || selected !== choice || prefix() !== scope || !safeImageUrl(image.url)) return;
      const value = JSON.stringify({ url: image.url, id: image.id, source: "core-media", title: image.title.slice(0, 1024) });
      if (value.length > 8192) return;
      const defaults: Record<string, string> = {};
      if (!imageUrl(current("backgroundImage"))) {
        for (const [key, initial] of [["backgroundSize", "cover"], ["backgroundPosition", "center center"], ["backgroundRepeat", "no-repeat"]] as const) {
          if (!current(key)) defaults[key] = initial;
        }
      }
      commit(imageControl, value, defaults);
    });
  };

  const refreshShadows = (presets: ShadowPreset[], inherited = true) => {
    if (!shadowSelect || !shadowControl) return;
    const options = new Map((inherited ? shadowOptions : [])
      .filter((option) => !originalShadowSlugs.has(option.value.slice("var(--np-shadow-".length, -1)))
      .map((option) => [option.value, option]));
    for (const preset of presets) {
      const value = `var(--np-shadow-${preset.slug})`;
      const option = new Option(preset.name, value);
      option.dataset["sample"] = preset.value;
      options.set(value, option);
    }
    const placeholder = shadowSelect.options[0];
    if (placeholder) shadowSelect.replaceChildren(placeholder, ...options.values());
    renderShadowCards(shadowControl, [...options.values()]);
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
    const found = buttons.filter((button) => !button.hidden).length;
    empty.hidden = found > 0;
    if (count) count.textContent = query ? counts[found === 1 ? 0 : 1]?.replace("{0}", String(found)) ?? "" : "";
    if (clear) clear.hidden = search.value === "";
  };

  const resetSearch = () => {
    search.value = "";
    filter();
    search.focus();
  };

  const showDirectory = (returnFocus = false, restoring = false) => {
    commitCssDraft();
    if (statePopup?.matches(":popover-open")) statePopup.hidePopover();
    editor.hidden = true;
    directory.hidden = false;
    publishScope(false, restoring);
    if (returnFocus) (selected && !selected.hidden ? selected : search).focus();
  };
  const enterBlock = (button: HTMLButtonElement) => changeStyleScreen(form, false, () => {
    open(button, true, form.hasAttribute("data-site-style-shell") ? "" : undefined);
    announceDetail();
  });
  const changeVariant = (value: string) => {
    if (value === activeVariant) return;
    const opener = variantButton(activeVariant);
    changeStyleScreen(form, value === "", () => {
      commitCssDraft();
      if (variantChoices && state) state.value = "";
      viewport = "";
      setVariant(value);
      configureStates();
      refresh();
      openVisibleGroup();
      publishScope();
      announceDetail();
      if (variantChoices) (value ? title : opener)?.focus({ preventScroll: true });
    }, !!variantChoices);
  };
  const leaveBlock = () => {
    if (variantChoices && activeVariant) {
      changeVariant("");
      return;
    }
    changeStyleScreen(form, true, () => {
      showDirectory(true);
      announceDetail(false);
    });
  };

  const refreshScope = () => {
    commitCssDraft();
    configureStates();
    setVariant(activeVariant);
    refresh();
    openVisibleGroup();
    publishScope();
  };

  const menuItems = (panel: HTMLElement) => [...panel.querySelectorAll<HTMLButtonElement>("button:not(:disabled)")]
    .filter(button => !button.closest("[hidden]"));
  const fieldsForMenu = (panel: HTMLElement) => controls.filter(control =>
    !control.hidden && panel.closest("[data-np-block-group]")?.contains(control));

  const toolsKey = (property: string) => {
    if (!siteEditor) return property;
    if (property === "fontWeight" || property === "fontStyle") return "appearance";
    if (/^(padding|margin)(Top|Right|Bottom|Left)$/.test(property)) return property.startsWith("padding") ? "padding" : "margin";
    if (property.startsWith("border")) return property.endsWith("Radius") ? "radius" : "border";
    return property;
  };

  const buildToolsMenu = (panel: HTMLElement) => {
    const entries = new Map<string, { label: string; disabled: boolean }>();
    for (const control of fieldsForMenu(panel)) {
      const property = control.dataset["npBlockProperty"]!;
      const key = toolsKey(property);
      const label = root.dataset[key + "Label"] ?? control.dataset["label"] ?? key;
      const entry = entries.get(key);
      const disabled = (entry?.disabled ?? true) && !current(property);
      entries.set(key, { label, disabled });
    }
    const options = [...entries].map(([key, entry]) => {
      const button = document.createElement("button");
      button.type = "button";
      button.setAttribute("role", "menuitemcheckbox");
      button.setAttribute("aria-checked", "true");
      button.dataset["npBlockResetTool"] = key;
      button.textContent = entry.label;
      button.disabled = entry.disabled;
      return button;
    });
    panel.querySelector("[data-np-block-tool-fields]")!.replaceChildren(...options);
    panel.querySelector<HTMLButtonElement>("[data-np-block-reset-group]")!.disabled = options.every(button => button.disabled);
  };

  const resetMenu = (panel: HTMLElement, key?: string) => {
    const properties = fieldsForMenu(panel).map(control => control.dataset["npBlockProperty"]!)
      .filter(property => (!key || toolsKey(property) === key) && current(property));
    commitValues(Object.fromEntries(properties.map(property => [property, ""])));
    panel.hidePopover();
    document.getElementById(panel.dataset["npAnchor"] ?? "")?.focus();
  };

  for (const panel of root.querySelectorAll<HTMLElement>("[popover][data-np-anchor]")) {
    panel.addEventListener("beforetoggle", event => {
      document.getElementById(panel.dataset["npAnchor"] ?? "")?.setAttribute("aria-expanded", String((event as ToggleEvent).newState === "open"));
    });
    if (panel.getAttribute("role") !== "menu") continue;
    panel.addEventListener("keydown", event => {
      if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
      const items = menuItems(panel);
      if (!items.length) return;
      event.preventDefault();
      const index = items.findIndex(button => button === document.activeElement);
      const next = event.key === "Home" ? 0 : event.key === "End" ? items.length - 1 :
        (index + (event.key === "ArrowDown" ? 1 : -1) + items.length) % items.length;
      items[next]?.focus();
    });
  }

  root.addEventListener("input", (event) => {
    if (event.target === field) return;
    // 无名的搜索和编辑控件只在写入草稿字段后才标记工作区为脏。
    event.stopPropagation();
    if (event.target === search) filter();
    if (cssEditor && event.target === cssEditor) {
      reportCss(cssEditor, false);
      if (siteEditor && stageCssDraft()) field.dispatchEvent(new Event("input", { bubbles: true }));
    }
  });

  cssEditor?.addEventListener("blur", () => {
    reportCss(cssEditor);
    commitCssDraft();
  });

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button") : null;
    if (!button) return;
    if (button.hasAttribute("data-np-block-type")) {
      enterBlock(button);
    } else if (button.hasAttribute("data-np-block-back")) {
      leaveBlock();
    } else if (variantChoices?.contains(button) && button.dataset["npBlockVariantChoice"] !== undefined) {
      changeVariant(button.dataset["npBlockVariantChoice"]);
    } else if (button === clear) {
      resetSearch();
    } else if (button.matches("[data-np-block-state-menu], [data-np-block-tools], [data-np-block-field-toggle]")) {
      const panel = document.getElementById(button.getAttribute("aria-controls") ?? "");
      if (!panel) return;
      if (panel.matches(":popover-open")) panel.hidePopover();
      else {
        if (panel.hasAttribute("data-np-block-tools-menu")) buildToolsMenu(panel);
        (panel.showPopover as (options: { source: HTMLElement }) => void)({ source: button });
        if (panel.getAttribute("role") === "menu") menuItems(panel)[0]?.focus();
        else panel.querySelector<HTMLButtonElement>("[data-np-style-color-toggle]")?.focus({ preventScroll: true });
      }
    } else if (statePopup?.contains(button) && state) {
      const device = button.dataset["npBlockViewport"];
      const pseudo = button.dataset["npBlockPseudo"];
      if (device !== undefined) viewport = device;
      if (pseudo !== undefined) state.value = pseudo;
      statePopup.hidePopover();
      stateMenu?.focus();
      refreshScope();
    } else if (button.matches("[data-np-block-reset-tool], [data-np-block-reset-group]")) {
      const panel = button.closest<HTMLElement>("[data-np-block-tools-menu]");
      if (panel) resetMenu(panel, button.dataset["npBlockResetTool"]);
    } else {
      const control = button.closest<HTMLElement>("[data-np-block-property]");
      const key = control?.dataset["npBlockProperty"];
      if (!control || !key) return;
      const choice = button.dataset["npBlockChoice"];
      if (choice !== undefined) {
        commit(control, choice);
      } else if (button === imagePicker) {
        chooseImage();
      } else if (button.hasAttribute("data-np-block-image-remove")) {
        removeImage(control);
      } else if (button.hasAttribute("data-np-block-reset")) {
        const hadFocus = document.activeElement === button;
        commit(control, "");
        if (hadFocus) {
          control.querySelector<HTMLElement>("[data-np-block-input], [data-np-block-toggle], [data-np-block-number], [data-np-block-choice], [data-np-block-preset]")?.focus();
        }
      } else if (button.hasAttribute("data-np-block-step")) {
        const value = Math.max(1, Math.min(6, (Number(current(key)) || 1) + Number(button.dataset["npBlockStep"])));
        commit(control, String(value));
      }
    }
  });

  root.addEventListener("change", (event) => {
    const input = event.target;
    if (input === field || !(input instanceof HTMLInputElement || input instanceof HTMLSelectElement || input instanceof HTMLTextAreaElement)) return;
    event.stopPropagation();
    if (siteEditor && input === cssEditor) {
      stageCssDraft();
      commitCssDraft();
      return;
    }
    if (input === variant) {
      changeVariant(variant.value);
      return;
    }
    if (input === state) {
      refreshScope();
      return;
    }
    const control = input.closest<HTMLElement>("[data-np-block-property]");
    if (!control) return;
    const key = control.dataset["npBlockProperty"] ?? "";
    if (input instanceof HTMLInputElement && input.hasAttribute("data-np-block-toggle")) {
      commit(control, String(input.checked));
      return;
    }
    if (input.hasAttribute("data-np-block-unit") || input.hasAttribute("data-np-block-number")) {
      const number = control.querySelector<HTMLInputElement>("[data-np-block-number]");
      const unit = control.querySelector<HTMLSelectElement>("[data-np-block-unit]");
      if (!number || !unit) return;
      if (number.validity.badInput) { showError(control, true); return; }
      if (number.value === "" && input === unit) return;
      const value = number.value === "" ? "" : number.value + unit.value;
      if (value && !valid(key, value)) { showError(control, true); return; }
      commit(control, value);
      return;
    }
    if (input instanceof HTMLSelectElement) {
      if (input.value || !control.querySelector("[data-np-block-input]")) commit(control, input.value);
      return;
    }
    if (input instanceof HTMLInputElement && input.validity.badInput) { showError(control, true); return; }
    const text = input === cssEditor ? cssDraftValue(input.value) : input.value.trim();
    if (key === "backgroundImage" && text) {
      const value = current(key);
      if (text === imageUrl(value)) {
        render(control, value);
        return;
      }
    }
    const value = key === "backgroundImage" && text ? JSON.stringify({ url: text }) : text;
    if (text && !valid(key, text)) {
      if (input === cssEditor) reportCss(cssEditor);
      else showError(control, true);
      return;
    }
    if (key === "backgroundImage" && !text) removeImage(control);
    else commit(control, value);
  });

  root.addEventListener("keydown", (event) => {
    if (event.target === search && event.key === "Escape" && search.value && !event.isComposing) {
      event.preventDefault();
      resetSearch();
      return;
    }
    if (event.key === "Escape" && !event.isComposing && !editor.hidden && event.target instanceof Element && editor.contains(event.target)) {
      if (root.querySelector('[aria-haspopup][aria-expanded="true"]')) return;
      event.preventDefault();
      event.stopPropagation();
      const fold = event.target.closest<HTMLDetailsElement>("[data-np-block-fold][open]");
      if (fold) {
        fold.open = false;
        fold.querySelector("summary")?.focus();
      } else leaveBlock();
      return;
    }
    if (event.key !== "Enter" || event.isComposing || !(event.target instanceof HTMLInputElement) ||
      (event.target !== search && !event.target.matches("[data-np-block-input], [data-np-block-number]"))) return;
    event.preventDefault();
    if (event.target === search) {
      const result = buttons.find((button) => !button.hidden);
      if (result) enterBlock(result);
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
  form.addEventListener("np:theme-style-detail-restore", (event) => {
    const route = (event as CustomEvent<{ section: string; routeDetail: string; focus: boolean }>).detail;
    const [type, variant = ""] = route.section === "blocks" ? route.routeDetail.split("/variations/") : [];
    const button = type && buttons.find((entry) => entry.dataset["npBlockType"] === type);
    if (button) open(button, route.focus, variant, true);
    else if (!editor.hidden) showDirectory(false, true);
  });
  form.addEventListener("np:theme-style-sync", (event) => {
    cssDraftPending = false;
    const styles = record((event as CustomEvent<{ styles: unknown }>).detail?.styles);
    source = record(record(styles["styles"])["blocks"]);
    settings = record(styles["settings"]);
    const shadowPatch = form.elements.namedItem("styleShadowPresets");
    const shadows = shadowPatch instanceof HTMLInputElement && shadowPatch.value
      ? readShadows(json(shadowPatch.value)) : userShadows(styles);
    refreshShadows(shadows);
    refresh();
  });
  form.addEventListener("np:theme-shadow-options", (event) => {
    refreshShadows(readShadows((event as CustomEvent<{ presets: unknown }>).detail?.presets), false);
  });
}

function cssDraftValue(text: string): string {
  return text.length <= blockCssMax && whitespace.test(text) ? "" : text;
}

function render(control: HTMLElement, value: string): void {
  const key = control.dataset["npBlockProperty"];
  const text = control.querySelector<HTMLInputElement | HTMLTextAreaElement>("[data-np-block-input]");
  const toggle = control.querySelector<HTMLInputElement>("[data-np-block-toggle]");
  const number = control.querySelector<HTMLInputElement>("[data-np-block-number]");
  const unit = control.querySelector<HTMLSelectElement>("[data-np-block-unit]");
  if (text && text !== number) {
    const next = key === "backgroundImage" ? imageUrl(value) : value;
    if (text.value !== next) text.value = next;
  }
  if (toggle) toggle.checked = value === "true";
  if (number && unit) {
    const match = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|em|rem|ch|%|vw|vh)?$/.exec(value);
    number.value = match?.[1] ?? "";
    if (match?.[2]) unit.value = match[2];
  }
  if (key === "backgroundImage") renderImage(control, value);
  renderResetState(control, value);
  if (text instanceof HTMLTextAreaElement && text.hasAttribute("data-np-css-editor")) reportCss(text);
  else showError(control, false);
  updatePreset(control, value);
}

function renderResetState(control: HTMLElement, value: string): void {
  const reset = control.querySelector<HTMLButtonElement>("[data-np-block-reset]");
  const inherited = control.querySelector<HTMLElement>("[data-np-block-inherited]");
  if (reset) reset.disabled = !value;
  if (inherited) inherited.hidden = Boolean(value);
}

function updatePreset(control: HTMLElement, value: string): void {
  const key = control.dataset["npBlockProperty"];
  const select = control.querySelector<HTMLSelectElement>("[data-np-block-preset]");
  const color = control.querySelector<HTMLInputElement>("[data-np-block-color]");
  const sample = control.querySelector<HTMLElement>("[data-np-block-sample]");
  const fieldSwatch = control.querySelector<HTMLElement>("[data-np-block-field-swatch]");
  const preset = [...select?.options ?? []].find((option) => option.value === value);
  if (select) select.value = preset?.value ?? "";
  const selected = key === "backgroundPosition" ? normalizedPosition(value) : key === "aspectRatio" ? value.replace(/\s+/g, "") : value;
  const buttons = [...control.querySelectorAll<HTMLButtonElement>("[data-np-block-choice]:not([hidden])")];
  for (const button of buttons) {
    button.setAttribute("aria-pressed", String(Boolean(selected) && button.dataset["npBlockChoice"] === selected));
  }
  const swatch = buttons.find((button) => button.dataset["npBlockChoice"] === selected)
    ?.querySelector<HTMLElement>(".pg-design__block-swatch");
  const visual = preset?.dataset["sample"] ?? (swatch?.style.backgroundColor || swatch?.style.backgroundImage || value);
  if (color) {
    const short = /^#([\da-f])([\da-f])([\da-f])[\da-f]?$/i.exec(visual);
    color.value = short ? `#${short[1]}${short[1]}${short[2]}${short[2]}${short[3]}${short[3]}`
      : /^#[\da-f]{6}(?:[\da-f]{2})?$/i.test(visual) ? visual.slice(0, 7) : rgbHex(visual);
  }
  const custom = control.querySelector<HTMLButtonElement>("[data-np-style-color-toggle]");
  if (custom) {
    const selectedPreset = buttons.find(button => button.dataset["npBlockChoice"] === selected);
    paintThemeColorSwatch(custom, value, visual, selectedPreset?.getAttribute("aria-label") ?? undefined);
  }
  if (sample) {
    const property = key === "shadow" ? "box-shadow" : "background-image";
    sample.style.removeProperty(property);
    if (visual && (key === "shadow" ? validShadow(visual) : validGradient(visual))) sample.style.setProperty(property, visual);
    sample.hidden = !sample.style.getPropertyValue(property);
  }
  if (fieldSwatch) {
    fieldSwatch.style.removeProperty("background");
    fieldSwatch.style.removeProperty("box-shadow");
    if (visual && key === "shadow" && validShadow(visual)) fieldSwatch.style.boxShadow = visual;
    else if (visual && (valid("color", visual) || validGradient(visual))) fieldSwatch.style.background = visual;
  }
}

function showError(control: HTMLElement, invalid: boolean): void {
  const error = control.querySelector<HTMLElement>("[data-np-block-error]");
  const input = control.querySelector<HTMLElement>("[data-np-block-input], [data-np-block-number]");
  if (error) error.hidden = !invalid;
  if (invalid) input?.setAttribute("aria-invalid", "true");
  else input?.removeAttribute("aria-invalid");
}

function effective(block: RecordValue, patch: RecordValue, key: string, prefix = "", previous?: string): string {
  const value = patch[prefix + key];
  return typeof value === "string" ? value : previous ?? override(block, key);
}

function override(block: RecordValue, key: string): string {
  const element = elementField.exec(key);
  if (element || key === "linkHoverColor") {
    const target = record(record(block["elements"])[element?.[1] ?? "link"]);
    const color = record((key === "linkHoverColor" ? record(target[":hover"]) : target)["color"]);
    const part = element?.[2] === "BackgroundColor" ? "background" : element?.[2] === "Gradient" ? "gradient" : "text";
    return stored(color[part])
      .replace(/^var:preset\|gradient\|([a-z0-9-]+)$/, "var(--wp--preset--gradient--$1)")
      .replace(/^var:preset\|color\|([a-z0-9-]+)$/, "var(--np-color-$1)")
      .replace(/^var\(--wp--preset--color--([a-z0-9-]+)\)$/, "var(--np-color-$1)");
  }
  if (key === "duotone") return stored(record(block["filter"])["duotone"])
    .replace(/^var:preset\|duotone\|([a-z0-9-]+)$/, "$1")
    .replace(/^var\(--wp--preset--duotone--([a-z0-9-]+)\)$/, "$1");
  const value = block[key] ?? nativeField(block, key);
  if (key === "backgroundImage") return value && typeof value === "object" ? JSON.stringify(value) : stored(value);
  if (key === "shadow") return stored(value).replace(/^var:preset\|shadow\|([a-z0-9-]+)$/, "var(--np-shadow-$1)")
    .replace(/^var\(--wp--preset--shadow--([a-z0-9-]+)\)$/, "var(--np-shadow-$1)");
  const direct = key === "gradient" ? stored(value).replace(/^var:preset\|gradient\|([a-z0-9-]+)$/, "var(--wp--preset--gradient--$1)") : normalizePreset(stored(value));
  if (direct) return direct;

  const group = shorthandFor(key);
  const parts = group ? shorthandValue(block, group.name).trim().split(/ +/).filter(Boolean) : [];
  if (!group || !parts.length) return "";
  if (group.name === "margin" || group.name === "padding" || group.name === "borderRadius") {
    const normalized = parts.map(normalizePreset);
    if (normalized.length > 4 || !normalized.every((part) => valid(key, part))) return "";
    const [top, right = top, bottom = top, left = right] = normalized;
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
  if (corners.some(corner => key === "border" + corner + "Radius"))
    return { name: "borderRadius", keys: corners.map(corner => "border" + corner + "Radius") };
  const border = /^(border(?:Top|Right|Bottom|Left)?)(Width|Style|Color)$/.exec(key)?.[1];
  if (border) return { name: border, keys: ["Width", "Style", "Color"].map((part) => border + part) };
  return undefined;
}

function shorthandValue(block: RecordValue, key: string): string {
  const shaped = key === "margin" || key === "padding" ? record(block["spacing"])[key] :
    key === "borderRadius" ? record(block["border"])["radius"] : undefined;
  return stored(block[key] ?? shaped);
}

function nativeField(block: RecordValue, key: string): unknown {
  if (key.startsWith("background")) return record(block["background"])[key];
  if (["fontFamily", "fontSize", "fontStyle", "fontWeight", "lineHeight", "letterSpacing", "textAlign", "textDecoration",
    "textTransform", "writingMode", "textIndent", "textColumns"].includes(key)) return record(block["typography"])[key];
  if (["width", "minWidth", "minHeight", "aspectRatio"].includes(key)) return record(block["dimensions"])[key];
  const spacing = record(block["spacing"]);
  if (key === "blockGap") return spacing[key];
  if (key === "rowGap" || key === "columnGap") return record(spacing["blockGap"])[key === "rowGap" ? "top" : "left"];
  const edge = /^(padding|margin)(Top|Right|Bottom|Left)$/.exec(key);
  if (edge) return record(spacing[edge[1]!])[edge[2]!.toLowerCase()];
  const border = record(block["border"]);
  if (key === "borderRadius") return border["radius"];
  const corner = /^border(TopLeft|TopRight|BottomRight|BottomLeft)Radius$/.exec(key)?.[1];
  if (corner) return record(border["radius"])[corner[0]!.toLowerCase() + corner.slice(1)];
  const side = /^border(Top|Right|Bottom|Left)?(Width|Style|Color)$/.exec(key);
  if (side) return (side[1] ? record(border[side[1].toLowerCase()]) : border)[side[2]!.toLowerCase()];
  return undefined;
}

function normalizePreset(value: string): string {
  return value.replace(/^var:preset\|(font-size|font-family|spacing|color)\|([a-z0-9-]+)$/, "var(--np-$1-$2)")
    .replace(/^var\(--wp--preset--(font-size|font-family|spacing|color)--([a-z0-9-]+)\)$/, "var(--np-$1-$2)");
}

function valid(key: string, value: string): boolean {
  if (key === "color" || key.endsWith("Color")) {
    return hex.test(value) || colorPreset.test(value) && (!key.startsWith("border") || value.length <= 256);
  }
  if (key.startsWith("border")) return key.endsWith("Style") ? lineStyles.includes(value) : value.length <= 64 && length.test(value);
  if (key.startsWith("margin") && value.startsWith("-")) return value !== "-0" && length.test(value.slice(1));
  if (key.startsWith("margin") || key.startsWith("padding") || key.endsWith("Gap")) return length.test(value) || spacingPreset.test(value);
  if (key.endsWith("Gradient")) return validGradient(value);
  switch (key) {
    case "css": return validCss(value, blockCssMax);
    case "textColumns": return /^[1-6]$/.test(value);
    case "textIndent": return /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|ch|%|vw|vh))$/.test(value);
    case "aspectRatio": return /^\s*(?:\d+(?:\.\d+)?|\.\d+)\s*(?:\/\s*(?:\d+(?:\.\d+)?|\.\d+)\s*)?$/.test(value)
      && value.split("/").every((part) => Number(part) > 0);
    case "fontFamily": return /^var\(--np-font-family-[a-z0-9][a-z0-9-]*\)$/.test(value);
    case "fontSize": return length.test(value) && !value.endsWith("%") || /^var\(--np-font-size-[a-z0-9][a-z0-9-]*\)$/.test(value);
    case "fontWeight": return /^(?:normal|bold|[1-9]\d{0,2}|1000)$/.test(value);
    case "fontStyle": return value === "normal" || value === "italic";
    case "lineHeight": return /^(?:\d+(?:\.\d+)?|\.\d+)$/.test(value);
    case "letterSpacing": return value === "normal" || length.test(value) || value.startsWith("-") && value !== "-0" && length.test(value.slice(1));
    case "minHeight":
    case "minWidth": return length.test(value);
    case "width": return value.length <= 64 && length.test(value) || value.length <= 128 && /^var:preset\|dimension\|[a-z0-9][a-z0-9-]*$/.test(value);
    case "backgroundImage": return safeImageUrl(value);
    case "backgroundSize": return value.length <= 64 && (length.test(value) || ["cover", "contain", "auto"].includes(value));
    case "backgroundPosition": return value.length <= 64 && validPosition(value);
    case "shadow": return validShadow(value);
    case "gradient": return validGradient(value);
    default: return false;
  }
}

function rgbHex(value: string): string {
  const rgb = /^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})/i.exec(value);
  return rgb ? "#" + rgb.slice(1, 4).map((channel) => Number(channel).toString(16).padStart(2, "0")).join("") : "#000000";
}

function normalizedPosition(value: string): string {
  return value.replace(/left|top/g, "0%").replace(/center/g, "50%").replace(/right|bottom/g, "100%")
    .split(" ").map((part) => part === "0" ? "0%" : part).join(" ");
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
  const url = stored(parse(value)["url"]) || value;
  return safeImageUrl(url) ? url : "";
}

function renderImage(control: HTMLElement, value: string): void {
  const image = parse(value);
  const url = imageUrl(value);
  const thumb = control.querySelector<HTMLElement>("[data-np-block-image-thumb]");
  const name = control.querySelector<HTMLElement>("[data-np-block-image-name]");
  const picker = control.querySelector<HTMLButtonElement>("[data-np-block-image-pick]");
  const remove = control.querySelector<HTMLButtonElement>("[data-np-block-image-remove]");
  if (thumb) {
    if (url && thumb.querySelector("img")?.getAttribute("src") !== url) {
      const img = document.createElement("img");
      img.alt = "";
      img.src = url;
      thumb.replaceChildren(img);
    } else if (!url) thumb.replaceChildren();
    thumb.hidden = !url;
  }
  if (name) name.textContent = url ? stored(image["title"]) || url : "";
  if (picker) picker.textContent = picker.dataset[url ? "replace" : "select"] ?? "";
  if (remove) remove.hidden = !url;
}

function renderShadowCards(control: HTMLElement, options: HTMLOptionElement[]): void {
  const cards = control.querySelector<HTMLElement>("[data-np-block-cards]");
  const template = control.querySelector<HTMLTemplateElement>("[data-np-block-shadow-template]");
  if (!cards || !template) return;
  const existing = new Map([...cards.querySelectorAll<HTMLButtonElement>("button")].map((button) => [button.dataset["npBlockChoice"], button]));
  options.forEach((option, index) => {
    const button = existing.get(option.value) ?? template.content.querySelector("button")?.cloneNode(true) as HTMLButtonElement | undefined;
    if (!button) return;
    existing.delete(option.value);
    button.dataset["npBlockChoice"] = option.value;
    const label = button.querySelector<HTMLElement>("[data-np-block-choice-label]");
    const sample = button.querySelector<HTMLElement>(".pg-design__block-sample");
    const visual = option.dataset["sample"] ?? "";
    if (label) label.textContent = option.text;
    if (sample) sample.style.boxShadow = validShadow(visual) ? visual : "";
    const at = cards.children[index];
    if (at !== button) cards.insertBefore(button, at ?? null);
  });
  for (const button of existing.values()) button.remove();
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
  return typeof value === "string" || typeof value === "number" || typeof value === "boolean" ? String(value) : "";
}
