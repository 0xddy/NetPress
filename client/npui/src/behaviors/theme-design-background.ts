import { pickMedia } from "./media-picker";
import { initGradientAngle } from "./theme-gradient-angle";
import { gradientAngle, gradientWithDirection, initGradientTrack, parseGradient } from "./theme-gradient-track";

type Key = "color" | "gradient" | "media" | "backgroundSize" | "backgroundPosition" | "backgroundRepeat" | "backgroundAttachment";
type Patch = Partial<Record<Key, string>>;
type Control = HTMLInputElement | HTMLSelectElement;
type Image = { id: string; url: string; title: string };

const IMAGE_KEYS = ["backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment"] as const;
const KEYS: readonly Key[] = ["color", "gradient", "media", ...IMAGE_KEYS];
const SIZE = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|%|em|rem|vw|vh))$/;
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
  const swatches = [...panel.querySelectorAll<HTMLButtonElement>("[data-np-bg-color]")];
  const sample = panel.querySelector<HTMLElement>("[data-np-bg-gradient-sample]");
  const track = initGradientTrack(panel.querySelector<HTMLElement>("[data-np-gradient-track]")!, {
    preview: paintGradient,
    commit: commitGradient,
  });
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

  function field(name: string): Control | null {
    return panel.querySelector<Control>(`[data-np-bg-field="${name}"]`);
  }

  function show(selector: string, visible: boolean): void {
    panel.querySelector<HTMLElement>(selector)?.toggleAttribute("hidden", !visible);
  }

  function set(name: string, value: string): void {
    const control = field(name);
    if (control) control.value = value;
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

  function commitGradient(gradient: string): void {
    commit({ gradient, ...(gradient && hasImage() ? removeImage() : {}) });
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
    track.setValue(gradient);
    set("gradientType", parts?.type ?? "linear");
    show("[data-np-bg-gradient-angle]", parts?.type === "linear");

    const thumb = panel.querySelector<HTMLElement>("[data-np-bg-image-thumb]");
    const url = safeImageUrl(image?.url);
    if (thumb) {
      const existing = thumb.querySelector("img");
      if (url && existing?.getAttribute("src") !== url) {
        const img = document.createElement("img");
        img.alt = "";
        img.src = url;
        thumb.replaceChildren(img);
      } else if (!url) thumb.replaceChildren();
      thumb.hidden = !url;
    }
    const title = panel.querySelector<HTMLElement>("[data-np-bg-image-name]");
    if (title) title.textContent = image?.title || image?.url || "";
    if (picker) picker.textContent = picker.dataset[image ? "replace" : "select"] ?? "";
    show('[data-np-bg-clear="media"]', Boolean(image));
    show("[data-np-bg-image-options]", Boolean(image));

    const size = values.backgroundSize || "";
    const customSize = SIZE.test(size);
    set("backgroundSize", customSize ? "custom" : size);
    set("backgroundWidth", customSize ? size : "");
    show("[data-np-bg-width]", customSize);
    const [left = "", top = ""] = values.backgroundPosition?.split(" ") ?? [];
    set("positionLeft", String(position(left) ?? ""));
    set("positionTop", String(position(top) ?? ""));
    set("backgroundRepeat", values.backgroundRepeat || "");
    set("backgroundAttachment", values.backgroundAttachment || "");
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
    for (const button of swatches) {
      const token = button.dataset["npBgColor"] || "";
      const sample = button.querySelector<HTMLElement>("[data-np-bg-swatch]");
      const color = computed?.getPropertyValue(token.slice(4, -1)).trim() || sample?.dataset["npBgSwatch"] || "";
      if (sample) sample.style.backgroundColor = color;
      if (selected === token) activeColor = color;
    }
    set("color", colorInput(activeColor, "#ffffff"));
  }

  form.addEventListener("np:theme-style-sync", (event) => {
    if (!(event instanceof CustomEvent)) return;
    const draft = object(object(event.detail)["styles"]);
    const styles = object(draft["styles"]);
    const color = object(styles["color"]);
    gradientPresets = readGradients(object(object(draft["settings"])["color"])["gradients"]);
    base = { color: colorToken(text(color["background"])), gradient: text(color["gradient"]) };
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
    if (event.target instanceof Element && event.target.hasAttribute("data-np-bg-field")) event.stopPropagation();
  });

  panel.addEventListener("change", (event) => {
    const control = event.target;
    if (!(control instanceof HTMLInputElement || control instanceof HTMLSelectElement)) return;
    const name = control.dataset["npBgField"];
    if (!name) return;
    const value = control.value;
    switch (name) {
      case "color":
        commit({ color: value, ...(current().gradient ? { gradient: "" } : {}) });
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
      case "backgroundSize":
        if (value === "custom") {
          const size = current().backgroundSize || "";
          commit({ backgroundSize: SIZE.test(size) ? size : "100%" });
          field("backgroundWidth")?.focus();
        } else commit({ backgroundSize: value });
        break;
      case "backgroundWidth":
        if (SIZE.test(value.trim())) commit({ backgroundSize: value.trim() });
        else render();
        break;
      case "positionLeft":
      case "positionTop": {
        if (!control.validity.valid) {
          render();
          return;
        }
        const left = field("positionLeft")?.value || "";
        const top = field("positionTop")?.value || "";
        commit({ backgroundPosition: left || top ? `${decimalText(Number(left))}% ${decimalText(Number(top))}%` : "" });
        break;
      }
      case "backgroundRepeat":
      case "backgroundAttachment":
        commit({ [name]: value });
        break;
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
    if (color) commit({ color, ...(current().gradient ? { gradient: "" } : {}) });
    const reset = button.dataset["npBgClear"];
    if (reset === "color" || reset === "backgroundPosition" || reset === "media") {
      commit(reset === "media" ? removeImage() : { [reset]: "" });
      if (reset === "media") picker?.focus();
    }
  });

  picker?.addEventListener("click", () => {
    void pickMedia({ mime: "image/", title: picker.dataset["title"] }).then((selected) => {
      const image = selected?.[0];
      if (!image || !panel.isConnected) return;
      const id = String(image.id);
      images.set(id, { id, url: image.thumbUrl || image.url, title: image.title });
      const values = current();
      const changes: Patch = { media: id };
      if (!hasImage()) {
        if (!values.backgroundSize) changes.backgroundSize = "cover";
        if (!values.backgroundPosition) changes.backgroundPosition = "center center";
        if (!values.backgroundRepeat) changes.backgroundRepeat = "no-repeat";
      }
      commit(changes);
    });
  });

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

function position(value: string): number | undefined {
  if (value === "left" || value === "top" || value === "0") return 0;
  if (value === "center") return 50;
  if (value === "right" || value === "bottom") return 100;
  if (value.endsWith("%")) return Number(value.slice(0, -1));
  return undefined;
}
