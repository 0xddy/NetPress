import "./theme-gradient-track.css";

type Stop = { color: string; offset: string | undefined; position: number };
type Gradient = { type: "linear" | "radial"; direction: string; stops: Stop[] };
type Drag = { handle: HTMLButtonElement; pointer: number; index: number; x: number; y: number; offset: number; initial: Gradient; moved: boolean };
type Tap = { pointer: number; x: number; y: number; moved: boolean };

const GRADIENT = /^(?:(linear)-gradient\((?:(-?\d{1,3}(?:\.\d+)?deg), *)?|(radial)-gradient\((?:(circle), *)?)([^\r\n]+)\)$/;
const STOP = /^(#(?:[\da-fA-F]{3,4}|[\da-fA-F]{6}|[\da-fA-F]{8})|rgba?\( *\d{1,3} *, *\d{1,3} *, *\d{1,3}(?: *, *(?:0?\.\d+|[01](?:\.0+)?))? *\))(?: +(\d{1,3}(?:\.\d+)?)%)?$/;
const HEX_COLOR = /^#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})$/i;
const MIN_STOPS = 2;
const MAX_STOPS = 32;

/** 与 BlockGradient 接受相同的色标，并解析 CSS 自动分布的百分比。 */
export function parseGradient(css: string): Gradient | undefined {
  if (css.length > 4096 || css !== css.trim() || !CSS.supports("background-image", css)) return undefined;
  const match = GRADIENT.exec(css);
  if (!match) return undefined;
  const parts = match[5]!.split(/, *(?![^()]*\))/);
  if (parts.length < MIN_STOPS || parts.length > MAX_STOPS) return undefined;
  const stops: Stop[] = [];
  let previous = 0;
  for (const part of parts) {
    const parsed = STOP.exec(part);
    if (!parsed) return undefined;
    const offset = parsed[2];
    const position = offset === undefined ? NaN : Number(offset);
    if (position < previous || position > 100) return undefined;
    if (offset !== undefined) previous = position;
    stops.push({ color: parsed[1]!, offset, position });
  }
  if (stops[0]!.offset === undefined) stops[0]!.position = 0;
  if (stops.at(-1)!.offset === undefined) stops.at(-1)!.position = 100;
  for (let start = 0; start < stops.length - 1;) {
    let end = start + 1;
    while (Number.isNaN(stops[end]!.position)) end++;
    const left = stops[start]!.position;
    const distance = stops[end]!.position - left;
    for (let index = start + 1; index < end; index++) {
      stops[index]!.position = left + distance * (index - start) / (end - start);
    }
    start = end;
  }
  return { type: match[1] ? "linear" : "radial", direction: match[2] ?? match[4] ?? "", stops };
}

export function gradientAngle(gradient: Gradient, unsigned = false): string {
  const raw = gradient.type === "linear" ? gradient.direction.slice(0, -3) || "180" : "135";
  const angle = Number(raw);
  if (unsigned && angle < 0) return decimal((angle % 360 + 360) % 360);
  return Math.abs(angle) > 360 ? decimal(angle % 360) : raw;
}

/** 修改类型或角度时保留现有色标、透明度和显式百分比。 */
export function gradientWithDirection(gradient: Gradient, type: "linear" | "radial", angle: number): string | undefined {
  const css = formatGradient({ ...gradient, type, direction: type === "linear" ? `${decimal(angle)}deg` : "circle" });
  return parseGradient(css) ? css : undefined;
}

function formatGradient({ type, direction, stops }: Gradient): string {
  const prefix = direction ? direction + "," : "";
  return `${type}-gradient(${prefix}${stops.map(({ color, offset }) => offset === undefined ? color : `${color} ${offset}%`).join(",")})`;
}

function decimal(value: number): string {
  return value.toFixed(6).replace(/\.?0+$/, "");
}

function clamp(value: number): number {
  return Math.min(100, Math.max(0, value));
}

function channels(color: string): [number, number, number, number] {
  if (color.startsWith("#")) {
    let hex = color.slice(1);
    if (hex.length <= 4) hex = [...hex].map((digit) => digit.repeat(2)).join("");
    const bytes = hex.match(/../g)!.map((pair) => Number.parseInt(pair, 16));
    return [bytes[0]!, bytes[1]!, bytes[2]!, (bytes[3] ?? 255) / 255];
  }
  const [r, g, b, a = 1] = color.slice(color.indexOf("(") + 1, -1).split(",").map(Number);
  return [Math.min(255, r!), Math.min(255, g!), Math.min(255, b!), a];
}

function rgba(r: number, g: number, b: number, alpha: number): string {
  return alpha === 1 ? `rgb(${r},${g},${b})` : `rgba(${r},${g},${b},${decimal(alpha)})`;
}

function hex(...bytes: number[]): string {
  return "#" + bytes.map((byte) => byte.toString(16).padStart(2, "0")).join("");
}

function hexForColor(color: string): string {
  if (color.startsWith("#")) return color;
  const [r, g, b, a] = channels(color);
  return a === 1 ? hex(r, g, b) : hex(r, g, b, Math.round(a * 255));
}

function recolor(color: string, r: number, g: number, b: number, alpha: number): string {
  // 改色时保留原 RGBA 的 alpha 文本，十六进制颜色也保留原 alpha 字节。
  const alphaText = color.startsWith("rgb") ? color.slice(color.indexOf("(") + 1, -1).split(",")[3]?.trim() : undefined;
  if (alphaText !== undefined) return `rgba(${r},${g},${b},${alphaText})`;
  const digits = color.slice(1);
  if (color.startsWith("#") && (digits.length === 4 || digits.length === 8)) {
    return hex(r, g, b, Math.round(alpha * 255));
  }
  return rgba(r, g, b, alpha);
}

function sample(stops: Stop[], position: number): string {
  const right = stops.findIndex((stop) => stop.position > position);
  if (right <= 0) return (right < 0 ? stops.at(-1) : stops[0])!.color;
  const left = stops[right - 1]!;
  const next = stops[right]!;
  const fraction = (position - left.position) / (next.position - left.position);
  const [r, g, b, a] = channels(left.color);
  const [rr, gg, bb, aa] = channels(next.color);
  // 用预乘透明度采样，让点击添加时尽量保持轨道原有外观。
  const alpha = a * (1 - fraction) + aa * fraction;
  const blend = (from: number, to: number) => alpha ? Math.round((from * a * (1 - fraction) + to * aa * fraction) / alpha) : 0;
  return rgba(blend(r, rr), blend(g, gg), blend(b, bb), alpha);
}

/** 共享的渐变轨道：指针预览留在控件内，完成操作才向调用方提交。 */
export function initGradientTrack(host: HTMLElement, callbacks: {
  preview: (css: string) => void;
  commit: (css: string) => void;
}): { setValue: (css: string, reset?: boolean) => void } {
  const rail = document.createElement("div");
  rail.dataset["gradientRail"] = "";
  rail.setAttribute("role", "group");
  rail.setAttribute("aria-label", host.dataset["gradientLabel"] ?? "");
  const instructions = document.createElement("span");
  instructions.className = "np-sr";
  instructions.id = `${host.id}-instructions`;
  instructions.textContent = host.dataset["gradientInstructions"] ?? "";
  rail.setAttribute("aria-describedby", instructions.id);

  const add = button(host.dataset["gradientAddLabel"] ?? "", "+");
  add.dataset["gradientAdd"] = "";
  const colorLabel = host.dataset["gradientColorLabel"] ?? "";
  const panel = document.createElement("div");
  panel.id = `${host.id}-stop-panel`;
  panel.dataset["gradientStopPanel"] = "";
  panel.setAttribute("popover", "manual");
  panel.setAttribute("role", "dialog");
  panel.setAttribute("aria-label", colorLabel);
  const position = document.createElement("span");
  position.dataset["gradientPosition"] = "";
  const colorText = document.createElement("input");
  colorText.type = "text";
  colorText.autocomplete = "off";
  colorText.spellcheck = false;
  colorText.dataset["gradientColorText"] = "";
  colorText.className = "np-input";
  const color = document.createElement("input");
  color.type = "color";
  color.dataset["gradientColor"] = "";
  color.className = "np-input";
  color.setAttribute("aria-label", colorLabel);
  const opacity = document.createElement("input");
  opacity.type = "number";
  opacity.min = "0";
  opacity.max = "100";
  opacity.step = "any";
  opacity.inputMode = "decimal";
  opacity.className = "np-input";
  opacity.dataset["gradientOpacity"] = "";
  const remove = button(host.dataset["gradientRemoveLabel"] ?? "", "×");
  remove.dataset["gradientRemove"] = "";
  panel.append(position, field(colorText, colorLabel), color,
    field(opacity, `${host.dataset["gradientOpacityLabel"] ?? ""} (%)`), remove);
  host.append(rail, instructions, add, panel);

  let source = "";
  let value: Gradient | undefined;
  let selected: number | undefined;
  let editingStop: number | undefined;
  let drag: Drag | undefined;
  let tap: Tap | undefined;
  let ignorePointerClick = false;
  const handles: HTMLButtonElement[] = [];
  const doc = rail.ownerDocument;
  const view = doc.defaultView;

  function render(): void {
    host.hidden = !value;
    if (!value) return;
    const stops = value.stops;
    rail.style.setProperty("--np-gradient-rail", formatGradient({ type: "linear", direction: "90deg", stops }));
    rail.style.setProperty("--np-gradient-first", stops[0]!.color);
    rail.style.setProperty("--np-gradient-last", stops.at(-1)!.color);
    while (handles.length > stops.length) handles.pop()?.remove();
    for (let index = 0; index < stops.length; index++) {
      const stop = stops[index]!;
      const handle = handles[index] ?? button("");
      if (!handles[index]) {
        handle.id = `${host.id}-stop-${index}`;
        handle.className = "np-gradient-track__stop";
        handle.dataset["gradientStop"] = String(index);
        handle.setAttribute("role", "slider");
        handle.setAttribute("aria-haspopup", "dialog");
        handle.setAttribute("aria-controls", panel.id);
        rail.append(handle);
        handles.push(handle);
      }
      const percent = decimal(stop.position);
      handle.dataset["gradientSelected"] = String(index === selected);
      handle.style.left = `${percent}%`;
      handle.style.setProperty("--np-gradient-stop", stop.color);
      handle.setAttribute("aria-label", (host.dataset["gradientStopLabel"] ?? "").replace("{0}", percent).replace("{1}", stop.color));
      handle.setAttribute("aria-valuenow", percent);
      handle.setAttribute("aria-valuemin", decimal(stops[index - 1]?.position ?? 0));
      handle.setAttribute("aria-valuemax", decimal(stops[index + 1]?.position ?? 100));
      handle.setAttribute("aria-valuetext", `${percent}%`);
      handle.title = `${percent}%`;
    }
    add.disabled = stops.length >= MAX_STOPS;
    const stop = editingStop === undefined ? undefined : stops[editingStop];
    if (stop) {
      const [r, g, b, a] = channels(stop.color);
      position.textContent = `${decimal(stop.position)}%`;
      colorText.value = hexForColor(stop.color);
      colorText.removeAttribute("aria-invalid");
      color.value = hex(r, g, b);
      opacity.value = decimal(a * 100);
      remove.disabled = stops.length <= MIN_STOPS;
    }
  }

  function setValue(css: string, reset = false): void {
    if (source === css && !reset) return;
    closeStopPanel();
    if (drag) endDrag(drag);
    if (tap) {
      tap = undefined;
      ignorePointerClick = true;
    }
    source = css;
    value = parseGradient(css);
    if (reset || !value || selected !== undefined && selected >= value.stops.length) selected = undefined;
    render();
  }

  function publish(next: Gradient, focus?: number): void {
    const css = formatGradient(next);
    if (!parseGradient(css)) return;
    const changed = css !== source;
    value = next;
    source = css;
    render();
    if (changed) callbacks.commit(css);
    if (focus !== undefined) handles[focus]?.focus({ preventScroll: true });
  }

  function at(clientX: number): number | undefined {
    const rect = rail.getBoundingClientRect();
    return rect.width > 0 ? clamp(Math.round(100 * (clientX - rect.left) / rect.width)) : undefined;
  }

  function move(base: Gradient, index: number, position: number): Gradient | undefined {
    const stops = base.stops;
    const previous = stops[index - 1];
    const next = stops[index + 1];
    const target = clamp(position);
    if (target < (previous?.position ?? 0) || target > (next?.position ?? 100)) return undefined;
    if (target === stops[index]!.position) return base;
    const offset = previous?.position === target ? offsetText(previous)
      : next?.position === target ? offsetText(next) : offsetText({ position: target, offset: undefined });
    return {
      ...base,
      // 先固定隐式色标，再移动指定色标，其他控制点不会随拖动漂移。
      stops: stops.map((stop, i) => i === index ? { ...stop, position: target, offset } : explicit(stop)),
    };
  }

  function insert(position: number): void {
    if (!value || value.stops.length >= MAX_STOPS) return;
    closeStopPanel();
    const stops = value.stops.map(explicit);
    const next = stops.findIndex((stop) => stop.position > position);
    selected = next < 0 ? stops.length : next;
    stops.splice(selected, 0, { color: sample(stops, position), position, offset: decimal(position) });
    publish({ ...value, stops }, selected);
  }

  function discard(index: number): void {
    if (!value || value.stops.length <= MIN_STOPS) return;
    closeStopPanel();
    const stops = value.stops.filter((_, i) => i !== index).map(explicit);
    selected = Math.min(index, stops.length - 1);
    publish({ ...value, stops }, selected);
  }

  function stopIndex(event: Event): number {
    return event.target instanceof HTMLButtonElement ? handles.indexOf(event.target) : -1;
  }

  function openStopPanel(index: number): void {
    if (!value || drag) return;
    selected = index;
    if (editingStop !== index) {
      closeStopPanel();
      editingStop = index;
      panel.dataset["npAnchor"] = handles[index]!.id;
      render();
      panel.showPopover();
      doc.addEventListener("pointerdown", dismissOnOutsidePointer, true);
      doc.addEventListener("keydown", dismissOnEscape, true);
    }
    colorText.focus({ preventScroll: true });
    colorText.select();
  }

  function closeStopPanel(restoreFocus = false): void {
    if (editingStop === undefined) return;
    const handle = handles[editingStop];
    editingStop = undefined;
    doc.removeEventListener("pointerdown", dismissOnOutsidePointer, true);
    doc.removeEventListener("keydown", dismissOnEscape, true);
    // 原生 popover 关闭时可能恢复原焦点，外部操作应保留自己的焦点。
    if (!restoreFocus) blurPanelControl();
    if (panel.isConnected) panel.hidePopover();
    if (restoreFocus) handle?.focus({ preventScroll: true });
  }

  function blurPanelControl(): void {
    const focused = doc.activeElement;
    if (focused instanceof HTMLElement && panel.contains(focused)) focused.blur();
  }

  function dismissOnOutsidePointer(event: PointerEvent): void {
    if (event.composedPath().includes(panel)) return;
    blurPanelControl();
    closeStopPanel();
  }

  function dismissOnEscape(event: KeyboardEvent): void {
    if (event.key !== "Escape") return;
    event.stopPropagation();
    if (event.isComposing) return;
    event.preventDefault();
    closeStopPanel(true);
  }

  rail.addEventListener("focusin", (event) => {
    const index = stopIndex(event);
    if (index < 0) return;
    selected = index;
    render();
  });

  rail.addEventListener("click", (event) => {
    // 触屏松手可能补发 click，已经处理的手势不能再被当作加点。
    if (ignorePointerClick && event.detail > 0) {
      event.preventDefault();
      event.stopPropagation();
      return;
    }
    const index = stopIndex(event);
    if (index >= 0) openStopPanel(index);
    else if (event.target === rail && !drag) {
      const position = at(event.clientX);
      if (position !== undefined) insert(position);
    }
  });

  rail.addEventListener("pointerdown", (event) => {
    if (!event.isPrimary || event.button !== 0 || drag) return;
    ignorePointerClick = false;
    const index = stopIndex(event);
    if (!value) return;
    if (index < 0) {
      if (event.pointerType === "touch" && event.target === rail) {
        tap = { pointer: event.pointerId, x: event.clientX, y: event.clientY, moved: false };
      }
      return;
    }
    const handle = handles[index]!;
    const rect = rail.getBoundingClientRect();
    drag = { handle, pointer: event.pointerId, index, x: event.clientX, y: event.clientY,
      offset: event.clientX - rect.left - value.stops[index]!.position / 100 * rect.width, initial: value, moved: false };
    handle.setPointerCapture(event.pointerId);
    view?.addEventListener("blur", cancelDrag);
    handle.focus({ preventScroll: true });
  });

  function endDrag({ handle, pointer }: Drag, suppressClick = true): void {
    drag = undefined;
    ignorePointerClick = suppressClick;
    view?.removeEventListener("blur", cancelDrag);
    if (handle.hasPointerCapture(pointer)) handle.releasePointerCapture(pointer);
  }

  function cancelDrag(): void {
    if (!drag) return;
    const { initial } = drag;
    endDrag(drag);
    if (value === initial) return;
    value = initial;
    render();
    callbacks.preview(source);
  }

  function preview(event: PointerEvent, active: Drag): void {
    const position = at(event.clientX - active.offset);
    const moved = Math.abs(event.clientX - active.x) >= 2;
    active.moved ||= Math.hypot(event.clientX - active.x, event.clientY - active.y) >= 2;
    const next = moved && position !== undefined ? move(active.initial, active.index, position) : active.initial;
    if (!next || next === value) return;
    const css = next === active.initial ? source : formatGradient(next);
    if (!parseGradient(css)) return;
    value = next;
    render();
    callbacks.preview(css);
  }

  rail.addEventListener("pointermove", (event) => {
    if (drag?.pointer === event.pointerId) preview(event, drag);
    if (tap?.pointer === event.pointerId) tap.moved ||= movedFromTap(event, tap);
  });
  rail.addEventListener("pointerup", (event) => {
    if (tap?.pointer === event.pointerId) {
      const active = tap;
      tap = undefined;
      ignorePointerClick = true;
      // 浏览器有时会省略拖动后紧接着的触屏 click，轻触轨道直接在松手时处理。
      const position = at(event.clientX);
      if (!active.moved && !movedFromTap(event, active) && position !== undefined) insert(position);
      return;
    }
    if (drag?.pointer !== event.pointerId) return;
    const active = drag;
    preview(event, active);
    const touchActivation = event.pointerType === "touch" && !active.moved;
    endDrag(active, active.moved || touchActivation);
    if (value && value !== active.initial) publish(value);
    if (touchActivation) openStopPanel(active.index);
  });
  const cancel = (event: PointerEvent) => {
    if (tap?.pointer === event.pointerId) {
      tap = undefined;
      ignorePointerClick = true;
    }
    if (drag?.pointer === event.pointerId) cancelDrag();
  };
  rail.addEventListener("pointercancel", cancel);
  rail.addEventListener("lostpointercapture", cancel);

  rail.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && drag) {
      event.preventDefault();
      event.stopPropagation();
      cancelDrag();
      return;
    }
    const index = stopIndex(event);
    if (!value || index < 0 || drag) return;
    const start = value.stops[index]!.position;
    const step = 10;
    const next = { ArrowLeft: start - step, ArrowDown: start - step, ArrowRight: start + step,
      ArrowUp: start + step, Home: value.stops[index - 1]?.position ?? 0, End: value.stops[index + 1]?.position ?? 100 }[event.key];
    const deleting = event.key === "Delete" || event.key === "Backspace";
    if (next === undefined && !deleting) return;
    event.preventDefault();
    event.stopPropagation();
    if (deleting) discard(index);
    else {
      const updated = move(value, index, next!);
      if (updated && updated !== value) publish(updated);
    }
  });

  add.addEventListener("click", () => {
    if (!value || drag) return;
    const offsets = [0, ...value.stops.map((stop) => stop.position), 100];
    let position = 50;
    let largest = 0;
    for (let index = 1; index < offsets.length; index++) {
      const gap = offsets[index]! - offsets[index - 1]!;
      if (gap > largest) {
        largest = gap;
        position = offsets[index - 1]! + gap / 2;
      }
    }
    insert(Number(decimal(position)));
  });
  remove.addEventListener("click", () => {
    if (editingStop !== undefined && !drag) discard(editingStop);
  });

  panel.addEventListener("input", (event) => {
    event.stopPropagation();
    if (event.target === colorText) colorText.removeAttribute("aria-invalid");
  });
  panel.addEventListener("change", (event) => {
    event.stopPropagation();
    if (event.target instanceof HTMLInputElement) applyStopInput(event.target);
  });
  panel.addEventListener("keydown", (event) => {
    const input = event.target;
    if (event.key !== "Enter" || event.isComposing || !(input instanceof HTMLInputElement) || input === color) return;
    event.preventDefault();
    event.stopPropagation();
    applyStopInput(input);
  });

  function applyStopInput(input: HTMLInputElement): void {
    const stop = editingStop === undefined ? undefined : value?.stops[editingStop];
    if (!value || !stop || drag) return;
    let next = stop.color;
    if (input === colorText) {
      const css = input.value.trim();
      if (!HEX_COLOR.test(css)) {
        input.setAttribute("aria-invalid", "true");
        return;
      }
      input.removeAttribute("aria-invalid");
      if (css.toLowerCase() !== hexForColor(stop.color).toLowerCase()) next = css;
    } else if (!input.validity.valid || !input.value) {
      render();
      return;
    } else {
      const [r, g, b, a] = channels(stop.color);
      if (input === color) {
        const [red, green, blue] = channels(input.value);
        if (r !== red || g !== green || b !== blue) next = recolor(stop.color, red, green, blue, a);
      } else {
        const alpha = input.valueAsNumber / 100;
        if (Math.abs(a - alpha) >= 0.00000001) next = rgba(r, g, b, alpha);
      }
    }
    if (next !== stop.color) publish({ ...value, stops: value.stops.map((item) => item === stop ? { ...item, color: next } : item) });
  }
  render();
  return { setValue };
}

function movedFromTap(event: PointerEvent, { x, y }: Tap): boolean {
  return Math.hypot(event.clientX - x, event.clientY - y) >= 6;
}

function explicit(stop: Stop): Stop {
  return stop.offset === undefined ? { ...stop, offset: offsetText(stop) } : stop;
}

function offsetText({ position, offset }: Pick<Stop, "position" | "offset">): string {
  if (offset !== undefined) return offset;
  const value = String(position);
  const small = /^(\d)(?:\.(\d+))?e-(\d+)$/.exec(value);
  return small ? `0.${"0".repeat(Number(small[3]) - 1)}${small[1]}${small[2] ?? ""}` : value;
}

function button(label: string, text = ""): HTMLButtonElement {
  const element = document.createElement("button");
  element.type = "button";
  if (label) {
    element.setAttribute("aria-label", label);
    element.title = label;
  }
  element.textContent = text;
  return element;
}

function field(input: HTMLInputElement, text: string): HTMLLabelElement {
  const label = document.createElement("label");
  label.append(text, input);
  return label;
}
