import type { BlockControlSurface } from "./theme-design-block-control";
import { createThemeColorPicker, paintThemeColorSwatch } from "./theme-design-color-picker";
import { bindStyleCustomColors } from "./theme-design-custom-colors";

const sides = ["Top", "Right", "Bottom", "Left"];
const corners = ["TopLeft", "TopRight", "BottomLeft", "BottomRight"];
const length = /^((?:\d+(?:\.\d+)?|\.\d+))(px|em|rem|vw|vh|%)$/;
const color = /^(?:#(?:[\da-fA-F]{3,4}|[\da-fA-F]{6}|[\da-fA-F]{8})|var\(--np-color-[a-z0-9][a-z0-9-]*\))$/;

type Part = { base: string; positions: Readonly<Record<string, string>> };
type Reading = { value: string; mixed: boolean };

function borderPart(kind: string, positions: readonly string[]): Part {
  return { base: `border${kind}`, positions: Object.fromEntries(positions.map(position => [position, `border${position}${kind}`])) };
}

const borderWidth = borderPart("Width", sides);
const borderColor = borderPart("Color", sides);
const borderStyle = borderPart("Style", sides);
const borderRadius = borderPart("Radius", corners);

/** 绑定现代区块的边框与圆角，返回同一作用域的数据刷新函数。 */
export function initBlockBorders(form: HTMLFormElement, surface: BlockControlSurface): (() => void) | undefined {
  const root = form.querySelector<HTMLElement>("[data-np-block-borders]");
  if (!root) return;
  const mixedLabel = root.dataset["mixed"] ?? "";

  const groups = [...root.querySelectorAll<HTMLElement>("[data-np-border-section]")].map(element => {
    const radius = element.dataset["npBorderSection"] === "radius";
    const measure = radius ? borderRadius : borderWidth;
    const parts = radius ? [measure] : [measure, borderColor, borderStyle];
    return {
      element, measure, parts, modes: new Map<string, boolean>(),
      mode: element.querySelector<HTMLButtonElement>("[data-np-border-mode]")!,
      rows: [...element.querySelectorAll<HTMLElement>("[data-np-border-row]")].map(row => borderRow(row, form)),
    };
  });
  let lastScope: string | undefined;

  const partKey = (part: Part, position: string) => part.positions[position] ?? part.base;
  const hasSide = (part: Part) => Object.values(part.positions).some(key => surface.supports(key));
  const sideValue = (part: Part, key: string) => surface.read(key) || surface.read(part.base);
  const read = (part: Part, position: string): Reading => {
    if (position) return { value: sideValue(part, partKey(part, position)), mixed: false };
    const values = Object.values(part.positions).map(key => sideValue(part, key));
    const mixed = new Set(values).size > 1;
    return { value: mixed ? "" : values[0] ?? "", mixed };
  };
  const writePart = (updates: Record<string, string>, part: Part, position: string, value: string) => {
    const key = partKey(part, position);
    if (!surface.supports(key)) return;
    const sideKeys = Object.values(part.positions);
    if (!position) {
      for (const side of sideKeys.filter(item => surface.supports(item))) updates[side] = "";
    } else if (surface.supports(part.base) && surface.read(part.base) && sideKeys.every(item => surface.supports(item))) {
      // 移除组合值之前，把其余边当前显示的值保留下来。
      for (const side of sideKeys) updates[side] = sideValue(part, side);
      updates[part.base] = "";
    }
    updates[key] = value;
  };

  const commitMeasure = (part: Part, position: string, value: string) => {
    const updates: Record<string, string> = {};
    writePart(updates, part, position, value);
    if (part === borderWidth && Number.parseFloat(value) > 0) {
      if (position) {
        if (!read(borderStyle, position).value) writePart(updates, borderStyle, position, "solid");
      } else if (!surface.read(borderStyle.base)) {
        const missing = Object.values(borderStyle.positions).filter(key => !surface.read(key));
        if (missing.length && surface.supports(borderStyle.base)) updates[borderStyle.base] = "solid";
        else for (const key of missing.filter(item => surface.supports(item))) updates[key] = "solid";
      }
    }
    surface.write(updates);
  };

  const refresh = () => {
    const scope = surface.scope();
    const changedScope = scope !== lastScope;
    lastScope = scope;
    for (const group of groups) {
      const canLink = group.parts.some(part => surface.supports(part.base));
      const canSplit = group.parts.some(hasSide);
      if ((canLink || canSplit) && !group.modes.has(scope)) {
        group.modes.set(scope, !canLink || group.parts.some(part => Object.values(part.positions)
          .some(key => surface.supports(key) && Boolean(surface.read(key)))));
      }
      const split = canSplit && (!canLink || group.modes.get(scope) === true);
      group.element.hidden = !canLink && !canSplit;
      group.mode.hidden = !canLink || !canSplit;
      const modeLabel = group.mode.dataset[split ? "link" : "unlink"] ?? "";
      group.mode.setAttribute("aria-label", modeLabel);
      group.mode.setAttribute("aria-pressed", String(!split));
      group.mode.title = modeLabel;
      group.mode.querySelector<HTMLElement>("[data-np-border-linked]")!.hidden = split;
      group.mode.querySelector<HTMLElement>("[data-np-border-split]")!.hidden = !split;

      for (const row of group.rows) {
        const { position, picker } = row;
        const shown = (part: Part) => surface.supports(partKey(part, position)) &&
          (position ? split || !surface.supports(part.base) : !split || !hasSide(part));
        const showMeasure = shown(group.measure);
        const showColor = Boolean(picker && shown(borderColor));
        const showStyle = Boolean(picker && shown(borderStyle));
        row.element.hidden = !showMeasure && !showColor && !showStyle;
        row.measure.hidden = !showMeasure;
        if (showMeasure) renderMeasure(row, read(group.measure, position), mixedLabel, changedScope);
        if (picker) {
          if (changedScope || (!showColor && !showStyle)) closePicker(picker);
          else if (!showColor) picker.colorPicker.close();
          renderPicker(picker, showColor, showStyle, read(borderColor, position), read(borderStyle, position), mixedLabel);
        }
      }
    }
    root.hidden = groups.every(group => group.element.hidden);
  };

  for (const group of groups) {
    group.mode.addEventListener("click", () => {
      const scope = surface.scope();
      group.modes.set(scope, !group.modes.get(scope));
      refresh();
    });
    for (const row of group.rows) {
      const { number, unit, range, measure, picker, position } = row;
      const changeMeasure = () => {
        const value = number.value ? number.value + unit.value : "";
        const invalid = number.validity.badInput || Boolean(value && (value.length > 64 || !length.test(value)));
        showError(measure, number, invalid);
        if (!invalid) commitMeasure(group.measure, position, value);
      };
      number.addEventListener("change", changeMeasure);
      unit.addEventListener("change", () => {
        if (number.value || number.validity.badInput) changeMeasure();
        else setRangeUnit(range, unit.value);
      });
      range.addEventListener("input", () => { number.value = range.value; });
      range.addEventListener("change", () => commitMeasure(group.measure, position, range.value + unit.value));
      if (!picker) continue;

      picker.panel.addEventListener("beforetoggle", event => {
        picker.trigger.setAttribute("aria-expanded", String((event as ToggleEvent).newState === "open"));
        if ((event as ToggleEvent).newState === "closed") picker.colorPicker.close();
      });
      picker.panel.addEventListener("toggle", event => {
        if ((event as ToggleEvent).newState === "open") focusPicker(picker);
      });
      picker.colorTrigger.addEventListener("click", () => {
        const shade = read(borderColor, position);
        const preset = colorChoice(picker, shade.value);
        void picker.colorPicker.toggle(picker.colorTrigger, {
          value: preset?.dataset["sample"] ?? shade.value,
          commit: value => editPicker(position, { color: value }),
          preview: value => paintPickerColor(picker, value === undefined ? read(borderColor, position) : { value, mixed: false }, mixedLabel),
        });
      });
      picker.text.addEventListener("change", () => {
        const value = picker.text.value.trim();
        const invalid = Boolean(value && (value.length > 256 || !color.test(value)));
        showError(picker.colors, picker.text, invalid);
        if (!invalid) editPicker(position, { color: value });
      });
      picker.colors.addEventListener("click", (event) => {
        const choice = event.target instanceof Element ? event.target.closest<HTMLButtonElement>("[data-np-border-color-choice]") : null;
        if (choice) editPicker(position, { color: choice.dataset["npBorderColorChoice"]! });
      });
      for (const choice of picker.styleChoices) {
        choice.addEventListener("click", () => editPicker(position, {
          style: choice.getAttribute("aria-pressed") === "true" ? "" : choice.dataset["npBorderStyleChoice"]!,
        }));
      }
      picker.reset.addEventListener("click", () => {
        const updates: { color?: string; style?: string } = {};
        if (!picker.colors.hidden) updates.color = "";
        if (!picker.styles.hidden) updates.style = "";
        editPicker(position, updates);
        focusPicker(picker);
      });
      row.element.addEventListener("keydown", event => {
        if (event.key !== "Escape" || event.isComposing || !closePicker(picker)) return;
        event.preventDefault();
        event.stopPropagation();
        picker.trigger.focus();
      });
    }
  }

  root.addEventListener("keydown", event => {
    const input = event.target;
    if (event.key !== "Enter" || event.isComposing || !(input instanceof HTMLInputElement) ||
        !input.matches("[data-np-border-number], [data-np-border-color]")) return;
    event.preventDefault();
    if (input.value !== input.defaultValue || input.validity.badInput) input.dispatchEvent(new Event("change", { bubbles: true }));
  });

  function editPicker(position: string, values: { color?: string; style?: string }): void {
    const updates: Record<string, string> = {};
    if (values.color !== undefined) writePart(updates, borderColor, position, values.color);
    if (values.style !== undefined) writePart(updates, borderStyle, position, values.style);
    surface.write(updates);
  }

  bindStyleCustomColors(form, root, "border", refresh);
  return refresh;
}

function borderRow(element: HTMLElement, form: HTMLFormElement) {
  const picker = element.querySelector<HTMLElement>("[data-np-border-pick]");
  return {
    element,
    position: element.dataset["npBorderRow"] ?? "",
    measure: element.querySelector<HTMLElement>("[data-np-border-measure]")!,
    number: element.querySelector<HTMLInputElement>("[data-np-border-number]")!,
    unit: element.querySelector<HTMLSelectElement>("[data-np-border-unit]")!,
    range: element.querySelector<HTMLInputElement>("[data-np-border-range]")!,
    picker: picker ? borderPicker(picker, form) : undefined,
  };
}

function borderPicker(element: HTMLElement, form: HTMLFormElement) {
  const colors = element.querySelector<HTMLElement>("[data-np-border-color-fields]")!;
  return {
    element,
    trigger: element.querySelector<HTMLButtonElement>("[data-np-border-picker]")!,
    panel: element.querySelector<HTMLElement>("[data-np-border-popover]")!,
    swatch: element.querySelector<HTMLElement>("[data-np-border-swatch]")!,
    colors,
    styles: element.querySelector<HTMLElement>("[data-np-border-style-fields]")!,
    colorTrigger: colors.querySelector<HTMLButtonElement>("[data-np-style-color-toggle]")!,
    colorPicker: createThemeColorPicker(colors.querySelector<HTMLElement>(".pg-design__color-picker")!, form),
    text: element.querySelector<HTMLInputElement>("[data-np-border-color]")!,
    styleChoices: [...element.querySelectorAll<HTMLButtonElement>("[data-np-border-style-choice]")],
    reset: element.querySelector<HTMLButtonElement>("[data-np-border-picker-reset]")!,
  };
}

function renderMeasure(row: ReturnType<typeof borderRow>, reading: Reading, mixedLabel: string, changedScope: boolean): void {
  const { number, unit, range, measure } = row;
  const match = length.exec(reading.value);
  number.value = number.defaultValue = match?.[1] ?? (reading.value === "0" ? "0" : "");
  number.placeholder = reading.mixed ? mixedLabel : "0";
  range.disabled = reading.mixed;
  unit.value = match?.[2] ?? (changedScope ? "px" : unit.value);
  setRangeUnit(range, unit.value);
  range.value = number.value || "0";
  showError(measure, number, false);
}

function setRangeUnit(range: HTMLInputElement, unit: string): void {
  range.max = unit === "px" ? range.dataset["pixelMax"] ?? "100" : "10";
  range.step = unit === "px" ? "1" : "0.1";
}

function renderPicker(picker: ReturnType<typeof borderPicker>, showColor: boolean, showStyle: boolean, shade: Reading, line: Reading, mixedLabel: string): void {
  picker.element.hidden = !showColor && !showStyle;
  picker.colors.hidden = !showColor;
  picker.styles.hidden = !showStyle;
  const label = picker.trigger.dataset[showColor && showStyle ? "both" : showColor ? "color" : "style"] ?? "";
  picker.trigger.setAttribute("aria-label", label);
  picker.panel.setAttribute("aria-label", label);
  const colorValue = showColor ? shade.value : "";
  const styleValue = showStyle ? line.value : "";
  picker.text.value = picker.text.defaultValue = colorValue;
  for (const choice of picker.colors.querySelectorAll<HTMLButtonElement>("[data-np-border-color-choice]")) {
    choice.setAttribute("aria-pressed", String(choice.dataset["npBorderColorChoice"] === colorValue));
  }
  for (const choice of picker.styleChoices) {
    choice.setAttribute("aria-pressed", String(choice.dataset["npBorderStyleChoice"] === styleValue));
  }
  paintPickerColor(picker, { value: colorValue, mixed: showColor && shade.mixed }, mixedLabel);
  picker.swatch.dataset["line"] = styleValue;
  picker.reset.disabled = !(showColor && (shade.value || shade.mixed)) && !(showStyle && (line.value || line.mixed));
  showError(picker.colors, picker.text, false);
}

function colorChoice(picker: ReturnType<typeof borderPicker>, value: string): HTMLButtonElement | undefined {
  return picker.colors.querySelector<HTMLButtonElement>(`[data-np-border-color-choice="${CSS.escape(value)}"]:not([hidden])`) ?? undefined;
}

function paintPickerColor(picker: ReturnType<typeof borderPicker>, shade: Reading, mixedLabel: string): void {
  const choice = colorChoice(picker, shade.value);
  const sample = choice?.dataset["sample"] ?? shade.value;
  paintThemeColorSwatch(picker.colorTrigger, shade.value, sample, choice?.getAttribute("aria-label") ?? undefined);
  if (shade.mixed) picker.colorTrigger.querySelector<HTMLElement>("[data-np-style-color-label]")!.textContent = mixedLabel;
  picker.swatch.style.backgroundColor = "";
  if (sample) picker.swatch.style.backgroundColor = sample;
  picker.swatch.dataset["sampleEmpty"] = String(!sample);
}

function focusPicker(picker: ReturnType<typeof borderPicker>): void {
  (picker.colors.hidden ? picker.styleChoices[0] : picker.colorTrigger)?.focus({ preventScroll: true });
}

function showError(container: HTMLElement, input: HTMLInputElement, invalid: boolean): void {
  container.querySelector<HTMLElement>("[data-np-border-error]")!.hidden = !invalid;
  if (invalid) input.setAttribute("aria-invalid", "true");
  else input.removeAttribute("aria-invalid");
}

function closePicker(picker: ReturnType<typeof borderPicker>): boolean {
  if (!picker.panel.matches(":popover-open")) return false;
  picker.panel.hidePopover();
  return true;
}
