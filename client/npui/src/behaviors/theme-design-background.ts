import { pickMedia } from "./media-picker";
import { initBackgroundFocal, type BackgroundPoint } from "./theme-background-focal";
import { initGradientAngle } from "./theme-gradient-angle";
import { gradientAngle, gradientWithDirection, initGradientTrack, parseGradient } from "./theme-gradient-track";

type Key = "color" | "gradient" | "media" | "backgroundSize" | "backgroundPosition" | "backgroundRepeat" | "backgroundAttachment";
type Patch = Partial<Record<Key, string>>;
type Control = HTMLInputElement | HTMLSelectElement;
type Image = { id: string; url: string; title: string; thumb?: string | undefined };
type SizeMode = "cover" | "contain" | "tile";
type BackgroundTool = "color" | "gradient" | "media";

const IMAGE_KEYS = ["backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment"] as const;
const KEYS: readonly Key[] = ["color", "gradient", "media", ...IMAGE_KEYS];
const WIDTH = /^(\d+(?:\.\d+)?|\.\d+)(px|%|em|rem|vw|vh)$/;
const TILE_POSITION = "50% 0";
const IMAGE_NUMBERS = ["backgroundWidth", "positionLeft", "positionTop"];
const DEFAULT_GRADIENT = "linear-gradient(135deg,#ffceec 0%,#9896f0 100%)";
const initialized = new WeakSet<HTMLElement>();

/** 将站点背景控件接到设计草稿、预览和撤销历史。 */
export function initThemeBackground(form: HTMLFormElement): void {
  const element = form.querySelector<HTMLElement>("[data-np-style-background]");
  const patchInput = element?.querySelector<HTMLInputElement>('input[name="styleBackgroundPatch"]');
  if (!element || !patchInput || initialized.has(element)) return;
  const panel = element;
  const hidden = patchInput;
  initialized.add(panel);

  const images = new Map<string, Image>();
  const frame = form.querySelector<HTMLIFrameElement>("iframe[data-np-theme-frame]");
  const picker = panel.querySelector<HTMLButtonElement>("[data-np-bg-pick]");
  const options = panel.querySelector<HTMLElement>("[data-np-bg-image-options]");
  const optionsToggle = panel.querySelector<HTMLButtonElement>("[data-np-bg-options-toggle]");
  const toolsToggle = panel.querySelector<HTMLButtonElement>("[data-np-bg-tools]");
  const toolsMenu = panel.querySelector<HTMLElement>("[data-np-bg-tools-menu]");
  const tools = [...panel.querySelectorAll<HTMLButtonElement>("[data-np-bg-reset-tool]")];
  const widthUnit = panel.querySelector<HTMLSelectElement>('[data-np-bg-field="backgroundWidthUnit"]');
  const repeat = panel.querySelector<HTMLInputElement>("[data-np-bg-repeat-toggle]");
  const fixed = panel.querySelector<HTMLInputElement>("[data-np-bg-fixed-toggle]");
  const sizes = [...panel.querySelectorAll<HTMLButtonElement>("[data-np-bg-size-mode]")];
  const focalButton = panel.querySelector<HTMLButtonElement>("[data-np-bg-focal]");
  const focalImage = panel.querySelector<HTMLImageElement>("[data-np-bg-focal-image]");
  const focalDescription = panel.querySelector<HTMLElement>("[data-np-bg-focal-description]");
  const focal = focalButton && focalDescription ? initBackgroundFocal(focalButton, focalDescription, {
    preview: previewPosition,
    commit: (point) => commit({ backgroundPosition: pointCss(point) }),
  }) : undefined;
  const swatches = [...panel.querySelectorAll<HTMLButtonElement>("[data-np-bg-color]")];
  const sample = panel.querySelector<HTMLElement>("[data-np-bg-gradient-sample]");
  const trackHost = panel.querySelector<HTMLElement>("[data-np-gradient-track]");
  const track = trackHost ? initGradientTrack(trackHost, {
    preview: paintGradient,
    commit: commitGradient,
  }) : undefined;
  const angleInput = panel.querySelector<HTMLInputElement>('[data-np-bg-field="gradientAngle"]');
  const angleDial = panel.querySelector<HTMLButtonElement>("[data-gradient-angle-dial]");
  const direction = angleInput && angleDial ? initGradientAngle(angleInput, angleDial, {
    preview: (angle) => {
      const css = cssAtAngle(angle);
      if (css !== undefined) paintGradient(css);
    },
    commit: commitAngle,
    cancel: () => paintGradient(gradientSource ?? ""),
  }) : undefined;
  let base: Patch = {};
  let baseImage: Image | undefined;
  let gradientPresets = new Map<string, string>();
  let gradientSource: string | undefined;
  let lastLinearAngle = 135;
  let livePoint: BackgroundPoint | undefined;
  let painted: { body: HTMLElement; value: string; priority: string } | undefined;
  let pendingNumber: HTMLInputElement | undefined;

  function field(name: string): Control | null {
    return panel.querySelector<Control>(`[data-np-bg-field="${name}"]`);
  }

  function show(selector: string, visible: boolean): void {
    panel.querySelector<HTMLElement>(selector)?.toggleAttribute("hidden", !visible);
  }

  function set(name: string, value: string): void {
    const control = field(name);
    if (control && control !== pendingNumber) control.value = value;
  }

  function current(): Patch {
    return { ...base, ...readPatch(hidden.value) };
  }

  function commit(changes: Patch): void {
    const patch = readPatch(hidden.value);
    for (const key of KEYS) {
      const value = changes[key];
      if (value === undefined) continue;
      if (key === "media" && value === "" && baseImage && !baseImage.id) patch.media = "";
      else if (value === (base[key] ?? "")) delete patch[key];
      else patch[key] = value;
    }
    const serialized = KEYS.some((key) => patch[key] !== undefined) ? JSON.stringify(patch) : "";
    const changed = hidden.value !== serialized;
    hidden.value = serialized;
    render();
    if (changed) hidden.dispatchEvent(new Event("change", { bubbles: true }));
  }

  function restorePosition(): void {
    if (!painted) return;
    painted.body.style.setProperty("background-position", painted.value, painted.priority);
    painted = undefined;
  }

  function previewPosition(point: BackgroundPoint | undefined): void {
    livePoint = point;
    const body = point ? frame?.contentDocument?.body : undefined;
    if (body !== painted?.body) restorePosition();
    if (point && body) {
      painted ??= { body, value: body.style.getPropertyValue("background-position"),
        priority: body.style.getPropertyPriority("background-position") };
      body.style.setProperty("background-position", pointCss(point), "important");
    }
    const position = point ?? backgroundPoint(current().backgroundPosition);
    set("positionLeft", String(position.x));
    set("positionTop", String(position.y));
  }

  function commitGradient(gradient: string): void {
    commit({ gradient });
  }

  function paintGradient(css: string): void {
    if (sample) sample.style.backgroundImage = css;
  }

  function cssAtAngle(angle: number): string | undefined {
    const source = gradientSource ?? "";
    const parts = parseGradient(source);
    if (parts?.type === "linear") return angle === lastLinearAngle ? source : gradientWithDirection(parts, "linear", angle);
  }

  function restoreAngleInput(): void {
    if (direction) direction.setValue(lastLinearAngle);
    else set("gradientAngle", String(lastLinearAngle));
  }

  function commitAngle(angle: number): void {
    const css = cssAtAngle(angle);
    if (css !== undefined && css !== gradientSource) commitGradient(css);
    else {
      restoreAngleInput();
      paintGradient(gradientSource ?? "");
    }
  }

  function render(): void {
    const patch = readPatch(hidden.value);
    const values = { ...base, ...patch };
    const id = patch.media;
    const image = id === undefined ? baseImage : id ? images.get(id) ?? { id, url: "", title: `#${id}` } : undefined;

    for (const button of swatches) {
      button.setAttribute("aria-pressed", String(button.dataset["npBgColor"] === values.color));
    }
    refreshSwatches();

    const select = field("gradient");
    const gradient = gradientValue(values.gradient || "");
    if (select instanceof HTMLSelectElement) {
      select.value = [...select.options].some((option) => option.value === gradient) ? gradient : "custom";
    }
    const parts = parseGradient(gradient);
    // 预览框重新载入时可能仍在拖动；仅当来源变化时重绘转盘和采样。
    if (gradientSource !== gradient) {
      gradientSource = gradient;
      if (sample) sample.dataset["gradientSource"] = gradient;
      paintGradient(parts ? gradient : "");
      if (parts?.type === "linear") lastLinearAngle = Number(gradientAngle(parts, true));
      else if (!parts) lastLinearAngle = 135;
      restoreAngleInput();
    }
    show("[data-np-bg-gradient-sample]", Boolean(parts));
    show("[data-np-bg-gradient-editor]", Boolean(parts));
    track?.setValue(gradient);
    const gradientSwatch = panel.querySelector<HTMLElement>("[data-np-bg-sample=gradient]");
    if (gradientSwatch) {
      gradientSwatch.style.backgroundImage = parts ? gradient : "";
      gradientSwatch.toggleAttribute("data-empty", !parts);
    }
    set("gradientType", parts?.type ?? "linear");
    show("[data-np-bg-gradient-angle]", parts?.type === "linear");

    const thumb = panel.querySelector<HTMLElement>("[data-np-bg-image-thumb]");
    const url = safeImageUrl(image?.url);
    if (thumb) {
      const existing = thumb.querySelector("img");
      const src = safeImageUrl(image?.thumb) || url;
      if (src && existing?.getAttribute("src") !== src) {
        const img = document.createElement("img");
        img.alt = "";
        img.src = src;
        thumb.replaceChildren(img);
      } else if (!src) thumb.replaceChildren();
    }
    const title = panel.querySelector<HTMLElement>("[data-np-bg-image-name]");
    if (title) title.textContent = image?.title || image?.url || "";
    if (picker) picker.hidden = Boolean(url);
    if (optionsToggle) optionsToggle.hidden = !url;
    show('[data-np-bg-clear="media"]', Boolean(url));
    if (!url) setImageOptions(false);
    if (focalButton) focalButton.hidden = !url;
    if (focalImage && (focalImage.getAttribute("src") ?? "") !== url) {
      focal?.cancel();
      if (url) focalImage.src = url;
      else focalImage.removeAttribute("src");
    }
    focal?.setPoint(backgroundPoint(values.backgroundPosition));
    previewPosition(livePoint);

    const size = values.backgroundSize ?? "";
    const mode = sizeMode(size);
    const width = WIDTH.exec(size);
    set("backgroundWidth", width?.[1] ?? (size === "0" ? "0" : ""));
    if (widthUnit) {
      if (width?.[2]) widthUnit.value = width[2];
      widthUnit.disabled = mode !== "tile";
    }
    const input = field("backgroundWidth");
    if (input) input.disabled = mode !== "tile";
    for (const button of sizes) button.setAttribute("aria-pressed", String(button.dataset["npBgSizeMode"] === mode));
    if (repeat) {
      repeat.disabled = mode === "cover";
      repeat.checked = values.backgroundRepeat === "repeat" || !values.backgroundRepeat && mode === "tile";
    }
    if (fixed) fixed.checked = values.backgroundAttachment === "fixed";
    syncTools(Boolean(image), values);
  }

  function gradientValue(value: string): string {
    const slug = /^var:preset\|gradient\|([a-z0-9][a-z0-9-]*)$/.exec(value)?.[1] ??
      /^var\(--(?:wp--preset--gradient--|np-gradient-)([a-z0-9][a-z0-9-]*)\)$/.exec(value)?.[1];
    if (!slug) return value;
    const preview = frame?.contentDocument;
    const selected = field("gradient");
    const themePreset = selected instanceof HTMLSelectElement
      ? [...selected.options].find((option) => option.dataset["gradientSlug"] === slug)?.value : undefined;
    const patch = object(parse(form.querySelector<HTMLInputElement>('input[name="stylePalettePatch"]')?.value ?? ""));
    const updatedPreset = Array.isArray(patch["gradients"]) ? readGradients(patch["gradients"]).get(slug) : undefined;
    return updatedPreset || gradientPresets.get(slug) || preview?.defaultView?.getComputedStyle(preview.documentElement)
      .getPropertyValue(`--wp--preset--gradient--${slug}`).trim() || themePreset || value;
  }

  function refreshSwatches(): void {
    const preview = frame?.contentDocument;
    const computed = preview?.body && preview.defaultView?.getComputedStyle(preview.body);
    const selected = current().color || "";
    let activeColor = selected || computed?.backgroundColor || "";
    if (/^var\(--np-color-[a-z0-9-]+\)$/.test(selected)) {
      activeColor = computed?.getPropertyValue(selected.slice(4, -1)).trim() || activeColor;
    }
    for (const button of swatches) {
      const token = button.dataset["npBgColor"] || "";
      const sample = button.querySelector<HTMLElement>("[data-np-bg-swatch]");
      const color = computed?.getPropertyValue(token.slice(4, -1)).trim() || sample?.dataset["npBgSwatch"] || "";
      if (sample) sample.style.backgroundColor = color;
      if (selected === token) activeColor = color;
    }
    set("color", colorInput(activeColor, "#ffffff"));
    const sample = panel.querySelector<HTMLElement>("[data-np-bg-sample=color]");
    if (sample) {
      sample.style.backgroundColor = activeColor;
      sample.toggleAttribute("data-empty", !activeColor);
    }
  }

  form.addEventListener("np:theme-style-sync", (event) => {
    if (!(event instanceof CustomEvent)) return;
    const draft = object(object(event.detail)["styles"]);
    const styles = object(draft["styles"]);
    const color = object(styles["color"]);
    gradientPresets = readGradients(object(object(draft["settings"])["color"])["gradients"]);
    base = { color: colorToken(text(color["background"])),
      gradient: text(object(styles["background"])["gradient"]) || text(color["gradient"]) };
    for (const key of IMAGE_KEYS) base[key] = text(styles[key]);
    baseImage = readImage(styles["backgroundImage"]);
    if (baseImage?.id) {
      base.media = baseImage.id;
      images.set(baseImage.id, baseImage);
    }
    render();
  });
  hidden.addEventListener("input", render);
  hidden.addEventListener("change", render);
  form.addEventListener("change", (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === "stylePalettePatch") render();
  });

  // 临时控件不会交给表单离开提示；只有已写入的草稿会标记为未保存。
  panel.addEventListener("input", (event) => {
    const target = event.target;
    if (!(target instanceof Element) || !target.hasAttribute("data-np-bg-field")) return;
    event.stopPropagation();
    if (target instanceof HTMLInputElement && IMAGE_NUMBERS.includes(target.dataset["npBgField"] ?? "")) pendingNumber = target;
  });
  panel.addEventListener("focusout", (event) => {
    if (event.target === pendingNumber) pendingNumber = undefined;
  });

  panel.addEventListener("change", (event) => {
    const control = event.target;
    if (!(control instanceof HTMLInputElement || control instanceof HTMLSelectElement)) return;
    if (control === pendingNumber) pendingNumber = undefined;
    const name = control.dataset["npBgField"];
    if (!name) return;
    const value = control.value;
    switch (name) {
      case "color":
        commit({ color: value });
        break;
      case "gradient":
        if (value === "custom") {
          const selected = current().gradient || "";
          commitGradient(parseGradient(gradientValue(selected)) ? selected : DEFAULT_GRADIENT);
        } else commitGradient(value);
        break;
      case "gradientType": {
        const parts = parseGradient(gradientValue(current().gradient || ""));
        if (!parts) return;
        const type = value === "radial" ? "radial" : "linear";
        const css = gradientWithDirection(parts, type, lastLinearAngle);
        if (css === undefined) render();
        else commitGradient(css);
        break;
      }
      case "gradientAngle":
        if (control.validity.valid && value) commitAngle(Number(value));
        else restoreAngleInput();
        break;
      case "backgroundWidth":
      case "backgroundWidthUnit": {
        const width = field("backgroundWidth");
        const specified = `${width?.value ?? ""}${widthUnit?.value ?? ""}`;
        if (!width?.value && width?.validity.valid) commit({ backgroundSize: "auto" });
        else if (width?.validity.valid && specified.length <= 64 && WIDTH.test(specified)) commit({ backgroundSize: specified });
        else render();
        break;
      }
      case "positionLeft":
      case "positionTop": {
        if (!control.validity.valid) {
          render();
          return;
        }
        const point = backgroundPoint(current().backgroundPosition);
        const axis = name === "positionLeft" ? "x" : "y";
        if (value) point[axis] = Number(value);
        commit({ backgroundPosition: pointCss(point) });
        break;
      }
    }
  });

  function hasImage(): boolean {
    const value = readPatch(hidden.value).media;
    return value === undefined ? Boolean(baseImage) : Boolean(value);
  }

  panel.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest("button") : null;
    if (!button) return;
    const color = button.dataset["npBgColor"];
    if (color) commit({ color });
    const mode = button.dataset["npBgSizeMode"] as SizeMode | undefined;
    if (mode && mode !== sizeMode(current().backgroundSize ?? "")) {
      commit({ backgroundSize: mode === "tile" ? "auto" : mode,
        backgroundPosition: mode === "tile" && current().media ? TILE_POSITION : "",
        backgroundRepeat: mode === "contain" ? "no-repeat" : "" });
    }
    const reset = button.dataset["npBgClear"];
    if (reset === "color" || reset === "gradient" || reset === "backgroundPosition" || reset === "media") {
      commit(reset === "media" ? removeImage() : { [reset]: "" });
      if (reset === "media") picker?.focus();
      else if (reset !== "backgroundPosition") panel.querySelector<HTMLElement>(`[data-np-bg-open="${reset === "color" ? "background" : reset}"]`)?.focus();
    }
    const channel = button.dataset["npBgOpen"];
    if (channel === "background" || channel === "gradient") {
      form.dispatchEvent(new CustomEvent("np:theme-open-element-color", { detail: { target: "background", anchor: button, channel } }));
    }
    const tool = button.dataset["npBgResetTool"];
    if (tool && button.getAttribute("aria-disabled") !== "true") {
      if (tool === "all") commit({ ...removeImage(), color: "", gradient: "" });
      else if (tool === "media") commit(removeImage());
      else if (tool === "color" || tool === "gradient") commit({ [tool]: "" });
    }
  });

  const doc = panel.ownerDocument;

  function syncTools(hasMedia: boolean, values: Patch): void {
    const available: Record<BackgroundTool, boolean> = { color: Boolean(values.color), gradient: Boolean(values.gradient), media: hasMedia };
    for (const button of tools) {
      const key = button.dataset["npBgResetTool"];
      if (key === "all") {
        button.setAttribute("aria-disabled", String(!Object.values(available).some(Boolean)));
        continue;
      }
      if (key !== "media" && key !== "color" && key !== "gradient") continue;
      const active = available[key];
      button.setAttribute("role", active ? "menuitem" : "menuitemcheckbox");
      button.setAttribute("aria-disabled", String(!active));
      if (active) {
        button.removeAttribute("aria-checked");
        button.setAttribute("aria-label", button.dataset["resetLabel"] ?? "");
      } else {
        button.setAttribute("aria-checked", "true");
        button.removeAttribute("aria-label");
      }
    }
    show('[data-np-bg-clear="color"][data-np-bg-row-reset]', available.color);
    show('[data-np-bg-clear="gradient"][data-np-bg-row-reset]', available.gradient);
  }

  function outsideTools(event: PointerEvent): void {
    const path = event.composedPath();
    if (toolsMenu && !path.includes(toolsMenu) && toolsToggle && !path.includes(toolsToggle)) setTools(false);
  }

  function setTools(open: boolean, focus = false): void {
    if (!toolsMenu || !toolsToggle || toolsMenu.matches(":popover-open") === open) return;
    toolsToggle.setAttribute("aria-expanded", String(open));
    if (open) {
      toolsMenu.showPopover();
      doc.addEventListener("pointerdown", outsideTools, true);
      (tools.find((button) => button.getAttribute("aria-disabled") !== "true") ?? tools[0])?.focus({ preventScroll: true });
    } else {
      doc.removeEventListener("pointerdown", outsideTools, true);
      toolsMenu.hidePopover();
      if (focus) toolsToggle.focus({ preventScroll: true });
    }
  }

  toolsToggle?.addEventListener("click", () => setTools(!toolsMenu?.matches(":popover-open"), true));
  toolsMenu?.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      setTools(false, true);
      return;
    }
    const index = tools.findIndex((button) => button === event.target);
    const next = { ArrowUp: (index + tools.length - 1) % tools.length, ArrowDown: (index + 1) % tools.length,
      Home: 0, End: tools.length - 1 }[event.key];
    if (typeof next !== "number") return;
    event.preventDefault();
    event.stopPropagation();
    tools[next]?.focus({ preventScroll: true });
  });

  function outsideOptions(event: PointerEvent): void {
    const path = event.composedPath();
    if (options && !path.includes(options) && optionsToggle && !path.includes(optionsToggle)) setImageOptions(false);
  }

  function setImageOptions(open: boolean, focus = false): void {
    if (!options || !optionsToggle || options.matches(":popover-open") === open) return;
    optionsToggle.setAttribute("aria-expanded", String(open));
    if (open) {
      options.showPopover();
      doc.addEventListener("pointerdown", outsideOptions, true);
      focalButton?.focus({ preventScroll: true });
    } else {
      focal?.cancel();
      doc.removeEventListener("pointerdown", outsideOptions, true);
      options.hidePopover();
      if (focus) (optionsToggle.hidden ? picker : optionsToggle)?.focus({ preventScroll: true });
    }
  }

  function chooseImage(): void {
    setImageOptions(false, true);
    void pickMedia({ mime: "image/", title: picker?.dataset["title"] }).then((selected) => {
      const image = selected?.[0];
      if (!image || !panel.isConnected) return;
      const id = String(image.id);
      images.set(id, { id, url: image.url, thumb: image.thumbUrl, title: image.title });
      const values = current();
      const changes: Patch = { media: id };
      if (!hasImage()) {
        if (!values.backgroundSize) changes.backgroundSize = "auto";
        if (!values.backgroundPosition && sizeMode(values.backgroundSize ?? "") === "tile") changes.backgroundPosition = TILE_POSITION;
      }
      commit(changes);
      optionsToggle?.focus({ preventScroll: true });
    });
  }

  optionsToggle?.addEventListener("click", () => setImageOptions(!options?.matches(":popover-open"), true));
  options?.addEventListener("keydown", (event) => {
    if (event.key !== "Escape" || event.isComposing) return;
    event.preventDefault();
    event.stopPropagation();
    setImageOptions(false, true);
  });
  picker?.addEventListener("click", chooseImage);
  panel.querySelector("[data-np-bg-replace]")?.addEventListener("click", chooseImage);
  repeat?.addEventListener("change", () => commit({ backgroundRepeat: repeat.checked ? "repeat" : "no-repeat" }));
  fixed?.addEventListener("change", () => commit({ backgroundAttachment: fixed.checked ? "fixed" : "scroll" }));
  const section = panel.closest("details");
  if (section) {
    const visibility = new MutationObserver(() => {
      if (section.hidden || !section.open || form.classList.contains("is-style-preview")) {
        setImageOptions(false);
        setTools(false);
      }
    });
    visibility.observe(section, { attributes: true, attributeFilter: ["open", "hidden"] });
    visibility.observe(form, { attributes: true, attributeFilter: ["class"] });
  }

  frame?.addEventListener("load", render);
  render();
}

function removeImage(): Patch {
  return { media: "", backgroundSize: "", backgroundPosition: "", backgroundRepeat: "", backgroundAttachment: "" };
}

function readPatch(raw: string): Patch {
  const values = object(parse(raw));
  const result: Patch = {};
  for (const key of KEYS) {
    if (typeof values[key] === "string") result[key] = key === "color" ? colorToken(values[key]) : values[key];
  }
  return result;
}

function parse(raw: string): unknown {
  if (!raw) return undefined;
  try {
    return JSON.parse(raw) as unknown;
  } catch {
    return undefined;
  }
}

function object(value: unknown): Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value) ? value as Record<string, unknown> : {};
}

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

function readImage(value: unknown): Image | undefined {
  const image = object(typeof value === "string" ? parse(value) : value);
  const url = safeImageUrl(image["url"]);
  if (!url) return undefined;
  const id = image["id"];
  return { id: typeof id === "number" && Number.isSafeInteger(id) && id > 0 ? String(id) : "", url, title: text(image["title"]) };
}

function safeImageUrl(value: unknown): string {
  if (typeof value !== "string" || value.length > 4096 || /[\p{Cc}\\"<>]/u.test(value) || value !== value.trim()) return "";
  if (value.startsWith("/")) return value.startsWith("//") ? "" : value;
  try {
    const url = new URL(value);
    return (url.protocol === "http:" || url.protocol === "https:") && !url.username && !url.password ? value : "";
  } catch {
    return "";
  }
}

function colorToken(value: string): string {
  return value.replace(/^var:preset\|color\|([a-z0-9][a-z0-9-]*)$/, "var(--np-color-$1)");
}

function colorInput(value: string, fallback: string): string {
  const hex = /^#([\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})(?=\s|$)/i.exec(value)?.[1]?.toLowerCase();
  if (hex) return "#" + (hex.length < 5 ? [...hex.slice(0, 3)].map((digit) => digit.repeat(2)).join("") : hex.slice(0, 6));
  const rgb = /^rgba?\( *(\d{1,3}) *, *(\d{1,3}) *, *(\d{1,3})/i.exec(value);
  return rgb ? "#" + rgb.slice(1, 4).map((channel) => Math.min(255, Number(channel)).toString(16).padStart(2, "0")).join("") : fallback;
}

function readGradients(raw: unknown): Map<string, string> {
  const gradients = new Map<string, string>();
  if (Array.isArray(raw)) for (const item of raw) {
    const value = object(item);
    const slug = text(value["slug"]);
    const css = text(value["gradient"]) || text(value["value"]);
    if (slug && parseGradient(css)) gradients.set(slug, css);
  }
  return gradients;
}

function decimalText(value: number): string {
  return value.toFixed(6).replace(/\.?0+$/, "");
}

function sizeMode(value: string): SizeMode {
  return value === "cover" || value === "contain" ? value : "tile";
}

function backgroundPoint(value: string | undefined): BackgroundPoint {
  const [left = "", top = ""] = value?.split(" ") ?? [];
  return { x: position(left) ?? 50, y: position(top) ?? 50 };
}

function pointCss({ x, y }: BackgroundPoint): string {
  return `${decimalText(x)}% ${decimalText(y)}%`;
}

function position(value: string): number | undefined {
  if (value === "left" || value === "top" || value === "0") return 0;
  if (value === "center") return 50;
  if (value === "right" || value === "bottom") return 100;
  if (value.endsWith("%")) {
    const number = Number(value.slice(0, -1));
    if (Number.isFinite(number) && number >= 0 && number <= 100) return number;
  }
  return undefined;
}
