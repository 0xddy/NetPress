// 区块目录与属性编辑共用主题工作区的草稿、预览及撤销栈。
import { pickMedia } from "./media-picker";
import { changeStyleScreen } from "./site-style-motion";

type RecordValue = Record<string, unknown>;
type ShadowPreset = { slug: string; name: string; value: string };

const sides = ["Top", "Right", "Bottom", "Left"];
const hex = /^#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})$/i;
const colorPreset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/;
const length = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const spacingPreset = /^var\(--np-spacing-[a-z0-9][a-z0-9-]*\)$/;
const lineStyles = ["none", "solid", "dashed", "dotted"];
const imageOptions = ["backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment"];
const elementField = /^(link|heading|button|h[1-6])(BackgroundColor|Color|Gradient)$/;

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

  const commit = (control: HTMLElement, value: string, extras: Record<string, string> = {}, notify = true) => {
    const type = selected?.dataset["npBlockType"];
    const key = control.dataset["npBlockProperty"];
    if (!type || !key || !supports(key)) return;

    const patch = parse(field.value);
    const changes = record(patch[type]);
    const block = base();
    const path = prefix() + key;
    const before = previous(key);
    const shorthand = prefix() ? undefined : shorthandFor(key);
    const remaining = value === "" && shorthand && stored(block[shorthand.name]) && shorthand.keys.every(supports)
      ? shorthand.keys.map((item) => [item, item === key ? "" : effective(block, changes, item)] as const)
      : [];
    // 后端收到完整分组才清除旧简写。重置其中一边时保留其余边的原值。
    if (remaining.length && remaining.every(([item, storedValue]) => !storedValue || valid(item, storedValue))) {
      for (const [item, storedValue] of remaining) changes[item] = storedValue;
    } else if (before === value && (!shorthand || !shorthand.keys.every((item) => Object.hasOwn(changes, item)))) {
      delete changes[path];
    } else {
      changes[path] = value;
    }
    for (const [related, next] of Object.entries(extras)) {
      if (!supports(related)) continue;
      if (previous(related) === next) delete changes[prefix() + related];
      else changes[prefix() + related] = next;
    }
    if (Object.keys(changes).length) patch[type] = changes;
    else delete patch[type];
    const next = Object.keys(patch).length ? JSON.stringify(patch) : "";
    const changed = field.value !== next;
    field.value = next;
    if (key === "backgroundImage") refresh();
    else render(control, current(key));
    if (!changed) return;
    if (shorthand) {
      for (const sibling of controls) {
        const property = sibling.dataset["npBlockProperty"] ?? "";
        if (!sibling.hidden && sibling !== control && shorthand.keys.includes(property)) render(sibling, effective(block, changes, property));
      }
    }
    if (notify) field.dispatchEvent(new Event("change", { bubbles: true }));
  };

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

  const buildToolsMenu = (panel: HTMLElement) => {
    const options = fieldsForMenu(panel).map(control => {
      const property = control.dataset["npBlockProperty"]!;
      const button = document.createElement("button");
      button.type = "button";
      button.setAttribute("role", "menuitemcheckbox");
      button.setAttribute("aria-checked", "true");
      button.dataset["npBlockResetTool"] = property;
      button.textContent = control.dataset["label"] ?? property;
      button.disabled = !current(property);
      return button;
    });
    panel.querySelector("[data-np-block-tool-fields]")!.replaceChildren(...options);
    panel.querySelector<HTMLButtonElement>("[data-np-block-reset-group]")!.disabled = options.every(button => button.disabled);
  };

  const resetMenu = (panel: HTMLElement, key?: string) => {
    const original = field.value;
    const available = fieldsForMenu(panel);
    for (const control of available) {
      const property = control.dataset["npBlockProperty"]!;
      if ((!key || property === key) && current(property)) commit(control, "", {}, false);
    }
    if (field.value !== original) field.dispatchEvent(new Event("change", { bubbles: true }));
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
    // 无名的搜索和编辑控件只在写入草稿字段后才标记工作区为脏。
    event.stopPropagation();
    if (event.target === search) filter();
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

function render(control: HTMLElement, value: string): void {
  const key = control.dataset["npBlockProperty"];
  const text = control.querySelector<HTMLInputElement | HTMLTextAreaElement>("[data-np-block-input]");
  const toggle = control.querySelector<HTMLInputElement>("[data-np-block-toggle]");
  const number = control.querySelector<HTMLInputElement>("[data-np-block-number]");
  const unit = control.querySelector<HTMLSelectElement>("[data-np-block-unit]");
  const reset = control.querySelector<HTMLButtonElement>("[data-np-block-reset]");
  const inherited = control.querySelector<HTMLElement>("[data-np-block-inherited]");
  if (text && text !== number) text.value = key === "backgroundImage" ? imageUrl(value) : value;
  if (toggle) toggle.checked = value === "true";
  if (number && unit) {
    const match = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|em|rem|ch|%|vw|vh)?$/.exec(value);
    number.value = match?.[1] ?? "";
    if (match?.[2]) unit.value = match[2];
  }
  if (key === "backgroundImage") renderImage(control, value);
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
  const fieldSwatch = control.querySelector<HTMLElement>("[data-np-block-field-swatch]");
  const preset = [...select?.options ?? []].find((option) => option.value === value);
  if (select) select.value = preset?.value ?? "";
  const selected = key === "backgroundPosition" ? normalizedPosition(value) : key === "aspectRatio" ? value.replace(/\s+/g, "") : value;
  const buttons = [...control.querySelectorAll<HTMLButtonElement>("[data-np-block-choice]")];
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
  const value = block[key] ?? (key.startsWith("background") ? record(block["background"])[key]
    : ["writingMode", "textIndent", "textColumns"].includes(key) ? record(block["typography"])[key] : undefined);
  if (key === "backgroundImage") return value && typeof value === "object" ? JSON.stringify(value) : stored(value);
  if (key === "shadow") return stored(value).replace(/^var:preset\|shadow\|([a-z0-9-]+)$/, "var(--np-shadow-$1)")
    .replace(/^var\(--wp--preset--shadow--([a-z0-9-]+)\)$/, "var(--np-shadow-$1)");
  const direct = key === "gradient" ? stored(value).replace(/^var:preset\|gradient\|([a-z0-9-]+)$/, "var(--wp--preset--gradient--$1)") : stored(value);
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
  if (key.endsWith("Gradient")) return validGradient(value);
  switch (key) {
    case "css": return validCss(value);
    case "textColumns": return /^[1-6]$/.test(value);
    case "textIndent": return /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|ch|%|vw|vh))$/.test(value);
    case "aspectRatio": return /^\s*(?:\d+(?:\.\d+)?|\.\d+)\s*(?:\/\s*(?:\d+(?:\.\d+)?|\.\d+)\s*)?$/.test(value)
      && value.split("/").every((part) => Number(part) > 0);
    case "fontFamily": return /^var\(--np-font-family-[a-z0-9][a-z0-9-]*\)$/.test(value);
    case "fontSize": return length.test(value) && !value.endsWith("%") || /^var\(--np-font-size-[a-z0-9][a-z0-9-]*\)$/.test(value);
    case "fontWeight": return /^(?:normal|bold|[1-9]\d{0,2}|1000)$/.test(value);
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

function validCss(value: string): boolean {
  if (value.length > 8192 || /[<\0]/.test(value)) return false;
  let depth = 0;
  let quote = "";
  for (let i = 0; i < value.length; i++) {
    const char = value[i];
    if (char === "\\") {
      if (++i === value.length) return false;
    } else if (quote) {
      if (char === quote) quote = "";
      else if (char === "\r" || char === "\n" || char === "\f") return false;
    } else if (char === '"' || char === "'") quote = char;
    else if (char === "/" && value[i + 1] === "*") {
      const close = value.indexOf("*/", i + 2);
      if (close < 0) return false;
      i = close + 1;
    } else if (char === "{") depth++;
    else if (char === "}" && --depth < 0) return false;
  }
  return depth === 0 && quote === "";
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
