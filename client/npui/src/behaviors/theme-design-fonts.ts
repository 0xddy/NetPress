import { changeStyleScreen } from "./site-style-motion";
import { effectivePresetId } from "./theme-design-presets";

interface Face {
  id: string;
  slug: string;
  family: string;
  style: string;
  weight: number;
  maxWeight: number;
  url: string;
}

interface Family {
  slug: string;
  label: string;
  stack: string;
  theme: boolean;
  faces: Face[];
}

interface Activation {
  active: Set<string>;
  disabled: Set<string>;
}

type Json = Record<string, unknown>;

const endpoint = "/api/v1/admin/theme-fonts";
const bundled = new Map([
  ["manrope", { stack: '"NP TT5 Manrope", sans-serif', weight: 200, maxWeight: 800 }],
  ["fira-code", { stack: '"NP TT5 Fira Code", monospace', weight: 300, maxWeight: 700 }],
  ["fira-sans", { stack: '"NP TT5 Fira Sans", sans-serif', weight: 400, maxWeight: 400 }],
  ["beiruti", { stack: '"NP TT5 Beiruti", sans-serif', weight: 200, maxWeight: 900 }],
  ["literata", { stack: '"NP TT5 Literata", serif', weight: 400, maxWeight: 400 }],
  ["platypi", { stack: '"NP TT5 Platypi", serif', weight: 300, maxWeight: 800 }],
  ["roboto-slab", { stack: '"NP TT5 Roboto Slab", serif', weight: 100, maxWeight: 900 }],
  ["vollkorn", { stack: '"NP TT5 Vollkorn", serif', weight: 400, maxWeight: 900 }],
  ["ysabeau-office", { stack: '"NP TT5 Ysabeau Office", sans-serif', weight: 100, maxWeight: 900 }],
]);
const initialised = new WeakSet<HTMLFormElement>();

export function initThemeFonts(form: HTMLFormElement): void {
  const panel = form.querySelector<HTMLElement>("[data-np-theme-fonts]");
  if (!panel || initialised.has(form)) return;
  const root = panel;
  initialised.add(form);

  function find<T extends HTMLElement>(name: string): T {
    return root.querySelector<T>(`[data-fonts-${name}]`)!;
  }

  const patch = root.querySelector<HTMLInputElement>('input[name="styleFontPatch"]')!;
  const dialog = find<HTMLDialogElement>("dialog");
  const confirm = find<HTMLDialogElement>("confirm");
  const choice = find<HTMLSelectElement>("choice");
  const tabs = [...dialog.querySelectorAll<HTMLButtonElement>("[data-fonts-tab]")];
  const panels = [...dialog.querySelectorAll<HTMLElement>("[data-fonts-panel]")];
  const drop = find("drop");
  const file = find<HTMLInputElement>("file");
  const status = find("status");
  const selectAll = find<HTMLInputElement>("select-all");
  const variants = find("variants");
  const scroll = find("scroll");
  const themeStyles = json(root.dataset["themeStyles"]);
  const parentStyles = json(root.dataset["parentStyles"]);
  const variations = new Map([...root.querySelectorAll<HTMLElement>("[data-font-variation]")].map((entry) => [
    entry.dataset["fontVariation"], { styles: json(entry.dataset["styles"]), settings: json(entry.dataset["settings"]) },
  ]));
  const layeredPresets = Boolean(form.querySelector('input[name="stylePresetPatch"]'));
  const hasBundledFonts = Boolean(root.querySelector("[data-theme-font][data-bundled]"));
  const themeFamilies: Family[] = [...root.querySelectorAll<HTMLElement>("[data-theme-font]")].map((entry) => {
    const slug = entry.dataset["themeFont"]!;
    return themeFamily(slug, entry.dataset["label"] || slug, entry.dataset["stack"] ?? "", Boolean(entry.dataset["bundled"]));
  });
  const installed = new Map<string, Face>();
  const previews = new Map<string, FontFace>();
  let stored = activation({});
  let draft = activation({});
  let pending = activation({});
  let draftStyles: Json = {};
  let opening: HTMLButtonElement | undefined;
  let leafOpening: HTMLButtonElement | undefined;
  let element = "";
  let familySlug = "";
  let tab = "library";
  let libraryScroll = 0;
  let busy = false;
  let loaded = false;
  let loading: Promise<void> | undefined;
  let deletion: { slug: string; id?: string } | undefined;
  const sizesPanel = root.querySelector<HTMLElement>("[data-fonts-sizes-panel]");

  function message(key: string, ...values: (string | number)[]): string {
    return (root.dataset[key] ?? "").replace(/\{(\d+)\}/g, (token, index: string) => String(values[Number(index)] ?? token));
  }

  function notice(key = "", error = false): void {
    status.textContent = message(key);
    status.toggleAttribute("data-error", error);
  }

  function families(): Family[] {
    const groups = new Map<string, Family>();
    for (const face of installed.values()) {
      const group = groups.get(face.slug);
      if (group) group.faces.push(face);
      else groups.set(face.slug, { slug: face.slug, label: face.family, stack: `"${face.slug}"`, theme: false, faces: [face] });
    }
    return [...themeFamilies, ...groups.values()].sort((a, b) => a.label.localeCompare(b.label));
  }

  function enabled(family: Family, face: Face, state: Activation): boolean {
    return family.theme ? !state.disabled.has(family.slug) : state.active.has(canonical(face.id));
  }

  function activeFamilies(state: Activation, settings?: Json): Family[] {
    const available = families();
    if (layeredPresets && settings) {
      const typography = record(settings["typography"]);
      const slugs = new Set(available.map((family) => family.slug));
      for (const definition of array(typography["fontFamilies"])) {
        const { slug, name, fontFamily, value } = record(definition);
        const stack = fontFamily ?? value;
        if (typeof slug !== "string" || typeof stack !== "string" || slugs.has(slug)) continue;
        available.push(themeFamily(slug, typeof name === "string" ? name : slug, stack, hasBundledFonts));
        slugs.add(slug);
      }
      available.sort((a, b) => a.label.localeCompare(b.label));
    }
    return available.filter((family) => family.faces.some((face) => enabled(family, face, state)));
  }

  function setFace(family: Family, face: Face, value: boolean): void {
    if (family.theme) setMembership(pending.disabled, family.slug, !value);
    else setMembership(pending.active, canonical(face.id), value);
  }

  function changed(): boolean {
    return !sameSet(pending.active, stored.active) || !sameSet(pending.disabled, stored.disabled);
  }

  function currentTarget(): string {
    return element === "heading"
      ? find("heading-levels").querySelector<HTMLInputElement>("input:checked")?.value ?? element : element;
  }

  function activeVariation() {
    return variations.get(effectivePresetId(form, "typography"));
  }

  function defaultFont(target: string, styles = activeVariation()?.styles): string {
    return (styles && fontValue(styles, target)) ||
      fontValue(themeStyles, target) || fontValue(parentStyles, target);
  }

  function valueFor(target: string, styles: Json): string {
    const assignment = json(patch.value)[target];
    return typeof assignment === "string" ? assignment || defaultFont(target, styles) :
      fontValue(draftStyles, target) || defaultFont(target, styles);
  }

  function renderChoice(): void {
    const variation = activeVariation();
    const styles = variation?.styles ?? {};
    const active = activeFamilies(draft, variation?.settings);
    const target = currentTarget();
    for (const sample of root.querySelectorAll<HTMLElement>("[data-font-sample], [data-fonts-element-sample]")) {
      const name = sample.dataset["fontSample"] ?? target;
      const value = valueFor(name, styles);
      const family = active.find((entry) => entry.slug === value);
      sample.style.fontFamily = family?.stack ?? "";
      sample.dataset["target"] = name;
    }
    if (!target) return;
    const value = valueFor(target, styles);
    choice.replaceChildren(new Option(choice.dataset["default"] ?? "", ""),
      ...active.map((entry) => new Option(entry.label, entry.slug)));
    if (value && !active.some((entry) => entry.slug === value)) {
      const assigned = json(patch.value)[target] === value || fontValue(draftStyles, target) === value;
      if (assigned) {
        const unavailable = new Option(message("unavailable", families().find((entry) => entry.slug === value)?.label ?? value), value);
        unavailable.disabled = true;
        choice.add(unavailable);
      }
    }
    choice.value = [...choice.options].some((option) => option.value === value) ? value : "";
    const family = active.find((entry) => entry.slug === choice.value);
    const faces = family?.faces.filter((face) => enabled(family, face, draft)) ?? [];
    form.dispatchEvent(new CustomEvent("np:theme-typography-target", { detail: { target, faces } }));
  }

  function openLeaf(button: HTMLButtonElement, focus: boolean): void {
    element = button.dataset["fontsElement"] ?? "";
    leafOpening = button;
    root.dataset["fontsLeaf"] = element || "sizes";
    find("directory").hidden = true;
    find("element-panel").hidden = !element;
    if (sizesPanel) sizesPanel.hidden = Boolean(element);
    if (!element) {
      if (focus) sizesPanel?.querySelector("h3")?.focus();
      return;
    }
    const title = find("element-title");
    title.textContent = button.dataset["label"] ?? "";
    find("element-description").textContent = button.dataset["description"] ?? "";
    const levels = find("heading-levels");
    levels.hidden = element !== "heading";
    levels.querySelector<HTMLInputElement>('input[value="heading"]')!.checked = true;
    renderChoice();
    if (focus) title.focus();
  }

  function closeLeaf(focus: boolean): void {
    element = "";
    delete root.dataset["fontsLeaf"];
    find("directory").hidden = false;
    find("element-panel").hidden = true;
    if (sizesPanel) sizesPanel.hidden = true;
    if (focus) leafOpening?.focus();
  }

  function navigateLeaf(detail: string): void {
    form.dispatchEvent(new CustomEvent("np:theme-style-detail", { detail: { detail } }));
  }

  function row(family: Family, text: string, summary = false): HTMLLIElement {
    const item = document.createElement("li");
    const button = document.createElement("button");
    button.type = "button";
    button.className = "pg-typography__row";
    button.dataset[summary ? "fontsOpen" : "fontsFamily"] = family.slug;
    if (summary) button.setAttribute("aria-haspopup", "dialog");
    const label = document.createElement("span");
    label.className = "pg-typography__family";
    label.style.fontFamily = family.stack;
    label.textContent = family.label;
    const count = document.createElement("span");
    count.className = "pg-typography__count";
    count.textContent = text;
    button.append(label, count);
    if (!summary) {
      const arrow = document.createElement("span");
      arrow.className = "pg-font-library__arrow";
      arrow.setAttribute("aria-hidden", "true");
      button.append(arrow);
    }
    item.append(button);
    return item;
  }

  function renderSummary(): void {
    const list = find("summary");
    const focused = document.activeElement instanceof HTMLButtonElement && list.contains(document.activeElement)
      ? document.activeElement.dataset["fontsOpen"] : undefined;
    list.replaceChildren(...activeFamilies(draft).map((family) => {
      const count = family.faces.filter((face) => enabled(family, face, draft)).length;
      return row(family, count === 1 ? message("variantOne") : message("variants", count), true);
    }));
    list.hidden = !list.childElementCount;
    if (focused) (findButton("open", focused) ?? find("open")).focus();
    renderChoice();
  }

  function findButton(name: string, slug: string): HTMLButtonElement | undefined {
    return [...root.querySelectorAll<HTMLButtonElement>(`[data-fonts-${name}]`)]
      .find((button) => button.getAttribute(`data-fonts-${name}`) === slug);
  }

  function variantLabel(face: Face): string {
    if (face.weight !== face.maxWeight) return `${face.family} ${face.weight} ${face.maxWeight}`;
    const style = face.style === "italic" ? message("italic") : message("normal");
    return `${face.family} ${style}${face.weight === 400 ? "" : ` ${face.weight}`}`;
  }

  function renderLibrary(): void {
    const options = families();
    const detail = options.find((family) => family.slug === familySlug);
    const focus = document.activeElement instanceof HTMLElement ? document.activeElement.dataset["fontsFamily"] : undefined;
    for (const group of dialog.querySelectorAll<HTMLElement>("[data-fonts-group]")) {
      const items = options.filter((family) => family.theme === (group.dataset["fontsGroup"] === "theme"));
      group.hidden = !items.length;
      group.querySelector("ul")!.replaceChildren(...items.map((family) =>
        row(family, message("activeCount", family.faces.filter((face) => enabled(family, face, pending)).length, family.faces.length))));
    }
    find("empty").hidden = !loaded || options.length > 0;
    find("index").hidden = Boolean(detail);
    find("detail").hidden = !detail;
    find("delete").hidden = !detail || detail.theme;
    if (detail) {
      find("family-title").textContent = detail.label;
      variants.replaceChildren(...detail.faces.map((face) => {
        const item = document.createElement("li");
        const label = document.createElement("label");
        label.className = "pg-font-library__variant";
        const checkbox = document.createElement("input");
        checkbox.type = "checkbox";
        checkbox.dataset["fontFace"] = face.id;
        const sample = document.createElement("span");
        sample.className = "pg-font-library__variant-sample";
        sample.style.fontFamily = detail.stack;
        sample.style.fontWeight = String(Math.min(face.maxWeight, Math.max(face.weight, 400)));
        sample.style.fontStyle = face.style;
        sample.textContent = variantLabel(face);
        label.append(checkbox, sample);
        item.append(label);
        if (!detail.theme && detail.faces.length > 1) {
          const remove = document.createElement("button");
          remove.type = "button";
          remove.className = "pg-typography__icon pg-font-library__action--danger";
          remove.textContent = "×";
          remove.dataset["fontsRemoveFace"] = face.id;
          remove.title = message("deleteLabel", sample.textContent);
          remove.setAttribute("aria-label", remove.title);
          item.append(remove);
        }
        return item;
      }));
    }
    renderActivation();
    if (focus && !detail && dialog.open) findButton("family", focus)?.focus({ preventScroll: true });
  }

  function renderActivation(): void {
    find<HTMLButtonElement>("update").disabled = busy || !changed();
    const family = families().find((entry) => entry.slug === familySlug);
    if (!family) return;
    let count = 0;
    for (const input of variants.querySelectorAll<HTMLInputElement>("input[data-font-face]")) {
      const face = family.faces.find((entry) => entry.id === input.dataset["fontFace"]);
      input.checked = Boolean(face && enabled(family, face, pending));
      count += Number(input.checked);
    }
    selectAll.checked = count === family.faces.length;
    selectAll.indeterminate = count > 0 && !selectAll.checked;
  }

  function showTab(name: string, focus = false): void {
    tab = name;
    for (const button of tabs) {
      const current = button.dataset["fontsTab"] === name;
      button.setAttribute("aria-selected", String(current));
      button.tabIndex = current ? 0 : -1;
      if (current && focus) button.focus();
    }
    for (const panel of panels) panel.hidden = panel.dataset["fontsPanel"] !== name;
  }

  function open(trigger: HTMLButtonElement): void {
    opening = trigger;
    familySlug = trigger.dataset["fontsOpen"] || "";
    pending = copy(stored);
    libraryScroll = 0;
    notice();
    showTab("library");
    renderLibrary();
    dialog.showModal();
    scroll.scrollTop = 0;
    if (familySlug) find("back").focus();
    if (!loaded) void load();
  }

  function close(): void {
    if (busy) return;
    if (changed()) {
      ask();
      return;
    }
    dialog.close();
  }

  function ask(family?: Family, face?: Face): void {
    deletion = family ? { slug: family.slug } : undefined;
    if (deletion && face) deletion.id = face.id;
    for (const name of ["title", "description"]) {
      find(`discard-${name}`).hidden = Boolean(family);
      find(`delete-${name}`).hidden = !family;
    }
    const label = find("delete-name");
    label.hidden = !family;
    label.textContent = face ? variantLabel(face) : family?.label ?? "";
    find("confirm-discard").hidden = Boolean(family);
    find("confirm-delete").hidden = !family;
    confirm.setAttribute("aria-labelledby", family ? "np-font-delete-title" : "np-font-confirm-title");
    confirm.showModal();
  }

  async function load(): Promise<void> {
    if (loading) return loading;
    find("retry").hidden = true;
    loading = (async () => {
      try {
        const response = await fetch(endpoint);
        if (!response.ok) throw new Error();
        for (const face of await response.json() as Face[]) register(face);
        loaded = true;
        if (!busy) notice();
        renderSummary();
        renderLibrary();
      } catch {
        if (!busy) notice("loadError", true);
        find("retry").hidden = false;
      } finally {
        loading = undefined;
      }
    })();
    return loading;
  }

  function register(face: Face): void {
    installed.set(canonical(face.id), face);
    if (previews.has(face.id) || !/^\/_np\/theme-fonts\/[a-f0-9]{32}$/i.test(face.url)) return;
    try {
      const font = new FontFace(face.slug, `url("${face.url}")`, {
        style: face.style, weight: face.weight === face.maxWeight ? String(face.weight) : `${face.weight} ${face.maxWeight}`,
      });
      document.fonts.add(font);
      previews.set(face.id, font);
    } catch {
      // 浏览器拒绝单个字形描述时，保留可管理的库记录。
    }
  }

  async function post(action: string, data: Record<string, string | File>): Promise<Response> {
    const body = new FormData();
    body.set("__RequestVerificationToken", field("__RequestVerificationToken"));
    body.set("action", action);
    for (const [name, value] of Object.entries(data)) body.set(name, value);
    return fetch(endpoint, { method: "POST", body });
  }

  function field(name: string): string {
    return form.querySelector<HTMLInputElement>(`input[name="${name}"]`)?.value ?? "";
  }

  async function save(state: Activation): Promise<void> {
    const response = await post("update", {
      theme: field("theme"), designVersion: field("designVersion"),
      activation: JSON.stringify({ active: [...state.active].map(dashed), disabled: [...state.disabled] }),
    });
    if (response.status === 409) throw new Error("conflict");
    if (!response.ok) throw new Error("error");
    const result = await response.json() as { version: number; styles: Json | null };
    form.dispatchEvent(new CustomEvent("np:theme-font-library-saved", { detail: result }));
  }

  function usedByDraft(state: Activation): boolean {
    const available = new Set(activeFamilies(state, activeVariation()?.settings).map((family) => family.slug));
    return Object.values(json(patch.value)).some((value) =>
      typeof value === "string" && value !== "" && !available.has(value));
  }

  async function operate(control: HTMLElement, operation: () => Promise<void>): Promise<void> {
    if (busy) return;
    busy = true;
    notice();
    dialog.setAttribute("aria-busy", "true");
    for (const input of dialog.querySelectorAll<HTMLInputElement>("input")) input.disabled = true;
    for (const button of dialog.querySelectorAll<HTMLButtonElement>("button")) button.setAttribute("aria-disabled", "true");
    try {
      await operation();
    } catch (error) {
      notice(error instanceof Error && error.message === "conflict" ? "conflict" : "error", true);
    } finally {
      busy = false;
      dialog.removeAttribute("aria-busy");
      for (const input of dialog.querySelectorAll<HTMLInputElement>("input")) input.disabled = false;
      for (const button of dialog.querySelectorAll<HTMLButtonElement>("button")) button.removeAttribute("aria-disabled");
      renderActivation();
      if (control.isConnected && !control.closest("[hidden]") && !control.matches(":disabled")) control.focus();
      else if (!dialog.contains(document.activeElement)) {
        if (familySlug) find("back").focus();
        else tabs.find((button) => button.dataset["fontsTab"] === tab)?.focus();
      }
    }
  }

  async function upload(files: File[]): Promise<void> {
    if (!files.length || busy) return;
    await operate(find("pick"), async () => {
      const state = copy(stored);
      let failures = 0;
      for (const item of files) {
        if (!/\.(ttf|otf|woff2?)$/i.test(item.name)) {
          failures++;
          continue;
        }
        try {
          const response = await post("upload", { font: item });
          if (!response.ok) throw new Error();
          const face = await response.json() as Face;
          register(face);
          state.active.add(canonical(face.id));
          pending.active.add(canonical(face.id));
        } catch {
          failures++;
        }
      }
      renderLibrary();
      if (!sameSet(state.active, stored.active)) {
        try {
          await save(state);
        } catch (error) {
          notice(error instanceof Error && error.message === "conflict" ? "conflict" : "activationError", true);
          showTab("library", true);
          return;
        }
      }
      notice(failures ? "uploadError" : "installed", failures > 0);
    });
  }

  async function remove(target: { slug: string; id?: string }): Promise<void> {
    await operate(find("back"), async () => {
      const removed = [...installed.values()].filter((face) => face.slug === target.slug && (!target.id || face.id === target.id));
      const state = copy(stored);
      for (const face of removed) state.active.delete(canonical(face.id));
      if (usedByDraft(state)) {
        notice("inUse", true);
        return;
      }
      if (!sameSet(state.active, stored.active)) await save(state);
      const response = await post("delete", target.id ? { slug: target.slug, id: target.id } : { slug: target.slug });
      if (response.status !== 204) throw new Error();
      for (const face of removed) {
        const font = previews.get(face.id);
        if (font) document.fonts.delete(font);
        previews.delete(face.id);
        installed.delete(canonical(face.id));
        pending.active.delete(canonical(face.id));
      }
      if (!target.id) familySlug = "";
      renderSummary();
      renderLibrary();
      if (!target.id) {
        scroll.scrollTop = libraryScroll;
        tabs.find((button) => button.dataset["fontsTab"] === "library")?.focus();
      }
      notice("deleted");
    });
  }

  form.addEventListener("np:theme-style-sync", (event) => {
    const detail = record((event as CustomEvent<unknown>).detail);
    const next = activation(detail["storedStyles"]);
    // 保留本次弹窗中的逐项切换，并以最新已发布启用集合为基线。
    pending = dialog.open
      ? { active: rebase(stored.active, pending.active, next.active), disabled: rebase(stored.disabled, pending.disabled, next.disabled) }
      : copy(next);
    stored = next;
    draft = activation(detail["styles"]);
    draftStyles = record(record(detail["styles"])["styles"]);
    renderSummary();
    if (dialog.open) renderActivation();
  });

  form.addEventListener("change", (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === "variation") renderChoice();
  });

  form.addEventListener("np:theme-reset-typography-target", (event) => {
    const target = record((event as CustomEvent<unknown>).detail)["target"];
    if (typeof target !== "string" || target !== currentTarget()) return;
    const values = json(patch.value);
    const before = patch.value;
    if (fontValue(draftStyles, target)) values[target] = "";
    else delete values[target];
    patch.value = Object.keys(values).length ? JSON.stringify(values) : "";
    form.dispatchEvent(new CustomEvent("np:theme-reset-element-color", { detail: { target } }));
    if (patch.value !== before) {
      patch.dispatchEvent(new Event("input", { bubbles: true }));
      patch.dispatchEvent(new Event("change", { bubbles: true }));
    }
    renderChoice();
  });

  form.addEventListener("np:theme-style-detail-restore", (event) => {
    const detail = record((event as CustomEvent<unknown>).detail)["detail"];
    const leaf = typeof detail === "string" && detail.startsWith("sizes/") ? "sizes" : detail;
    if (typeof leaf !== "string" || !leaf) {
      if (root.hasAttribute("data-fonts-leaf")) closeLeaf(false);
      return;
    }
    if (root.dataset["fontsLeaf"] === leaf) return;
    const opening = root.querySelector<HTMLButtonElement>(leaf === "sizes"
      ? "[data-fonts-open-sizes]" : `[data-fonts-element="${CSS.escape(leaf)}"]`);
    if (opening) openLeaf(opening, false);
  });

  root.addEventListener("change", (event) => {
    const target = event.target;
    if (target === choice) {
      const key = currentTarget();
      const values = json(patch.value);
      const explicit = fontValue(draftStyles, key);
      if (choice.value === explicit || (!explicit && choice.value === defaultFont(key))) delete values[key];
      else values[key] = choice.value;
      patch.value = Object.keys(values).length ? JSON.stringify(values) : "";
      patch.dispatchEvent(new Event("input", { bubbles: true }));
      patch.dispatchEvent(new Event("change", { bubbles: true }));
      renderChoice();
      return;
    }
    if (!(target instanceof HTMLInputElement)) return;
    if (target.name === "np-font-heading-level") renderChoice();
    if (target === file) {
      void upload([...file.files ?? []]);
      file.value = "";
    }
    if (busy) return;
    const family = families().find((entry) => entry.slug === familySlug);
    if (!family || (target !== selectAll && !target.dataset["fontFace"])) return;
    for (const face of family.faces) {
      if (target === selectAll || target.dataset["fontFace"] === face.id) setFace(family, face, target.checked);
    }
    renderActivation();
  });

  root.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest("button") : null;
    if (!button) return;
    if (button.dataset["fontsTab"]) event.stopPropagation();
    if (dialog.contains(button) && busy) {
      event.preventDefault();
      return;
    }
    if (button.hasAttribute("data-fonts-open")) open(button);
    if (button.hasAttribute("data-fonts-close")) close();
    if (button.hasAttribute("data-fonts-cancel")) confirm.close();
    if (button.hasAttribute("data-fonts-confirm-discard")) {
      confirm.close();
      dialog.close();
    }
    if (button.hasAttribute("data-fonts-confirm-delete") && deletion) {
      confirm.close();
      void remove(deletion);
    }
    if (button.hasAttribute("data-fonts-retry")) void load();
    if (button.hasAttribute("data-fonts-pick")) file.click();
    if (button.dataset["fontsTab"]) {
      if (tab !== button.dataset["fontsTab"]) notice();
      showTab(button.dataset["fontsTab"]);
    }
    if (button.hasAttribute("data-fonts-back")) {
      const last = familySlug;
      familySlug = "";
      renderLibrary();
      scroll.scrollTop = libraryScroll;
      findButton("family", last)?.focus();
    }
    if (button.dataset["fontsFamily"]) {
      libraryScroll = scroll.scrollTop;
      familySlug = button.dataset["fontsFamily"];
      notice();
      renderLibrary();
      scroll.scrollTop = 0;
      find("back").focus();
    }
    if (button.hasAttribute("data-fonts-update")) {
      void operate(button, async () => {
        if (usedByDraft(pending)) {
          notice("inUse", true);
          return;
        }
        await save(pending);
        notice("updated");
      });
    }
    if (button.hasAttribute("data-fonts-delete") || button.dataset["fontsRemoveFace"]) {
      const family = families().find((entry) => entry.slug === familySlug);
      if (family && !family.theme) ask(family, family.faces.find((face) => face.id === button.dataset["fontsRemoveFace"]));
    }
    if (button.dataset["fontsElement"] || button.hasAttribute("data-fonts-open-sizes")) {
      changeStyleScreen(form, false, () => {
        openLeaf(button, true);
        navigateLeaf(element || "sizes");
      });
    }
    if (button.hasAttribute("data-fonts-leaf-back")) {
      changeStyleScreen(form, true, () => {
        closeLeaf(true);
        navigateLeaf("");
      });
    }
  });

  dialog.addEventListener("keydown", (event) => {
    if (!(event.target instanceof HTMLButtonElement)) return;
    const index = tabs.indexOf(event.target);
    if (index < 0) return;
    const rtl = getComputedStyle(dialog).direction === "rtl";
    const step = event.key === "ArrowRight" ? (rtl ? -1 : 1) : event.key === "ArrowLeft" ? (rtl ? 1 : -1) : 0;
    const next = step ? (index + step + tabs.length) % tabs.length : event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1 : -1;
    const name = tabs[next]?.dataset["fontsTab"];
    if (name) {
      event.preventDefault();
      event.stopPropagation();
      if (!busy) {
        notice();
        showTab(name, true);
      }
    }
  });
  dialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    close();
  });
  dialog.addEventListener("close", () => {
    pending = copy(stored);
    const slug = opening?.dataset["fontsOpen"];
    (slug ? findButton("open", slug) ?? find("open") : opening)?.focus({ preventScroll: true });
  });
  drop.addEventListener("dragover", (event) => {
    if (!event.dataTransfer?.types.includes("Files")) return;
    event.preventDefault();
    if (!busy) drop.dataset["dragging"] = "";
  });
  drop.addEventListener("dragleave", (event) => {
    if (!(event.relatedTarget instanceof Node) || !drop.contains(event.relatedTarget)) delete drop.dataset["dragging"];
  });
  drop.addEventListener("drop", (event) => {
    event.preventDefault();
    delete drop.dataset["dragging"];
    if (event.dataTransfer) void upload([...event.dataTransfer.files]);
  });

  renderSummary();
  void load();
}

function themeFamily(slug: string, label: string, stack: string, useBundled: boolean): Family {
  const preview = useBundled ? bundled.get(slug) : undefined;
  const face = {
    id: slug, slug, family: label, style: "normal", weight: preview?.weight ?? 400, maxWeight: preview?.maxWeight ?? 400, url: "",
  };
  return { slug, label, stack: preview?.stack ?? stack, theme: true, faces: [face] };
}

function record(value: unknown): Json {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Json : {};
}

function json(value: string | undefined): Json {
  try {
    return record(value ? JSON.parse(value) : undefined);
  } catch {
    return {};
  }
}

function array(value: unknown): unknown[] {
  return Array.isArray(value) ? value : [];
}

function canonical(id: string): string {
  return id.replaceAll("-", "").toLowerCase();
}

function dashed(id: string): string {
  return `${id.slice(0, 8)}-${id.slice(8, 12)}-${id.slice(12, 16)}-${id.slice(16, 20)}-${id.slice(20)}`;
}

function activation(styles: unknown): Activation {
  const typography = record(record(record(styles)["settings"])["typography"]);
  const active = new Set<string>();
  const disabled = new Set<string>();
  for (const family of array(typography["fontFamilies"])) {
    for (const face of array(record(family)["npInstalledFaces"])) {
      const id = record(face)["id"];
      if (typeof id === "string") active.add(canonical(id));
    }
  }
  for (const slug of array(typography["disabledFontFamilies"])) if (typeof slug === "string") disabled.add(slug);
  return { active, disabled };
}

function fontValue(styles: Json, target: string): string {
  const container = target === "text" ? styles : record(record(styles["elements"])[target]);
  const value = record(container["typography"])["fontFamily"] ?? container["fontFamily"];
  if (typeof value !== "string") return "";
  return /^(?:var:preset\|font-family\|([\w-]+)|var\(--(?:np-font-family-|wp--preset--font-family--)([\w-]+)\))$/
    .exec(value)?.slice(1).find(Boolean) ?? "";
}

function copy(state: Activation): Activation {
  return { active: new Set(state.active), disabled: new Set(state.disabled) };
}

function sameSet(first: Set<string>, second: Set<string>): boolean {
  return first.size === second.size && [...first].every((item) => second.has(item));
}

function setMembership(set: Set<string>, item: string, included: boolean): void {
  if (included) set.add(item);
  else set.delete(item);
}

function rebase(previous: Set<string>, pending: Set<string>, next: Set<string>): Set<string> {
  const result = new Set(next);
  for (const item of previous) if (!pending.has(item)) result.delete(item);
  for (const item of pending) if (!previous.has(item)) result.add(item);
  return result;
}
