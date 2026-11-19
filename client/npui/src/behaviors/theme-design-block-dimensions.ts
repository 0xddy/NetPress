import type { BlockControlSurface } from "./theme-design-block-control";

const edges: Readonly<Record<string, readonly string[]>> = {
  vertical: ["Top", "Bottom"], horizontal: ["Left", "Right"],
  top: ["Top"], bottom: ["Bottom"], left: ["Left"], right: ["Right"],
};
const amount = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|em|rem|%|vw|vh)?$/;
const spacingToken = /^var\(--np-spacing-[a-z0-9][a-z0-9-]*\)$/;
const widthToken = /^var:preset\|dimension\|[a-z0-9][a-z0-9-]*$/;

type Preset = { value: string; label: string; amount?: string };
type RowMode = { custom?: boolean; unit?: string };
const customRangeMax: Readonly<Record<string, number>> = { px: 100, em: 10, rem: 10, "%": 100, vw: 100, vh: 100 };

/** 将区块支持的间距和尺寸绑定到同一个草稿入口。 */
export function initBlockDimensions(form: HTMLFormElement, surface: BlockControlSurface): (() => void) | undefined {
  const root = form.querySelector<HTMLElement>("[data-np-block-dimensions]:not([data-np-theme-layout], [data-np-theme-layout] *)");
  if (root) return initDimensions(root, surface);
}

/** 将尺寸控件绑定到指定面板和草稿读写入口。 */
export function initDimensions(root: HTMLElement, surface: BlockControlSurface): (resetRowModes?: boolean) => void {
  const inherited = root.dataset["inherited"] ?? "";
  const presetSources = [...root.querySelectorAll<HTMLElement>("[data-np-dimension-source]")];
  const readPresets = (kind: string, valid: RegExp): Preset[] => {
    const presets = new Map<string, Preset>();
    for (const source of presetSources.filter(source => source.dataset["npDimensionSource"] === kind)) {
      const value = source.dataset["value"] ?? "";
      if (valid.test(value) && value.length <= (kind === "width" ? 128 : 8192)) {
        const amount = source.dataset["amount"];
        presets.set(value, { value, label: source.dataset["label"] ?? value, ...(amount ? { amount } : {}) });
      }
    }
    return [...presets.values()];
  };
  const spacing = readPresets("spacing", spacingToken);
  const widths = readPresets("width", widthToken);
  const spacingSteps = spacing.length ? [{ value: "", label: inherited }, { value: "0", label: "0" }, ...spacing] : [];
  const widthSteps = widths.length ? [{ value: "", label: inherited }, ...widths] : [];

  const groups = [...root.querySelectorAll<HTMLElement>("[data-np-dimension-group]")].map(element => {
    const key = element.dataset["npDimensionGroup"]!;
    const link = element.querySelector<HTMLButtonElement>("[data-np-dimension-link]");
    const rows = [...element.querySelectorAll<HTMLElement>("[data-np-dimension-row]")].map(node => {
      const name = node.dataset["npDimensionRow"]!;
      return {
        element: node, name, keys: link ? edges[name]!.map(side => key + side) : [key],
        range: node.querySelector<HTMLInputElement>("[data-np-dimension-range]"),
        customRange: node.querySelector<HTMLInputElement>("[data-np-dimension-custom-range]"),
        marks: node.querySelector<HTMLElement>("[data-np-dimension-marks]"),
        custom: node.querySelector<HTMLButtonElement>("[data-np-dimension-custom]"),
        measure: node.querySelector<HTMLElement>("[data-np-dimension-measure]")!,
        number: node.querySelector<HTMLInputElement>("[data-np-dimension-number]")!,
        initialNumber: "",
        unit: node.querySelector<HTMLSelectElement>("[data-np-dimension-unit]")!,
        existing: node.querySelector<HTMLElement>("[data-np-dimension-existing]")!,
        error: node.querySelector<HTMLElement>("[data-np-dimension-error]")!,
      };
    });
    return { element, key, link, rows, mixed: element.querySelector<HTMLElement>("[data-np-dimension-mixed]") };
  });
  type Row = typeof groups[number]["rows"][number];
  type Group = typeof groups[number];

  const splitModes = new Map<string, boolean>();
  const rowModes = new Map<string, RowMode>();
  let renderedScope = "";
  const groupId = (group: Group) => `${renderedScope}:${group.key}`;
  const rowId = (group: Group, row: Row) => `${groupId(group)}:${row.name}`;
  const options = (group: Group) => {
    if (group.key === "width") return /^core\/button(?:\/|$)/.test(renderedScope) ? widthSteps : [];
    return ["minWidth", "minHeight", "contentSize", "wideSize"].includes(group.key) ? [] : spacingSteps;
  };
  const read = (key: string) => normalizeDimensionValue(surface.read(key), key);

  const updateRange = (row: Row, presets: Preset[], fallback?: string) => {
    if (!row.range || !presets.length) return;
    const index = row.range.valueAsNumber;
    const label = fallback ?? presets[index]?.label ?? inherited;
    row.range.setAttribute("aria-valuetext", label);
    row.range.title = label;
    row.range.parentElement?.style.setProperty("--np-block-range-progress", `${index / (presets.length - 1) * 100}%`);
  };

  const setInvalid = (row: Row, invalid: boolean) => {
    row.error.hidden = !invalid;
    if (invalid) row.number.setAttribute("aria-invalid", "true");
    else row.number.removeAttribute("aria-invalid");
  };

  const syncCustomRange = (range: HTMLInputElement, number: HTMLInputElement, unit: string) => {
    const value = number.valueAsNumber;
    range.max = String(Math.max(customRangeMax[unit] ?? 100, Number.isFinite(value) ? Math.ceil(value) : 0));
    range.value = Number.isFinite(value) ? number.value : range.min || "0";
    range.setAttribute("aria-valuetext", `${range.value}${unit}`);
  };

  const renderRow = (group: Group, row: Row) => {
    const value = read(row.keys[0]!);
    const presets = options(group);
    const index = presets.findIndex(preset => preset.value === value);
    const mode = rowModes.get(rowId(group, row));
    const custom = !presets.length || (mode?.custom ?? index < 0);
    row.element.dataset["npDimensionMode"] = custom ? "custom" : "preset";
    if (row.range) {
      row.range.parentElement!.hidden = custom;
      row.range.max = String(Math.max(1, presets.length - 1));
      row.range.value = String(Math.max(0, index));
      row.range.toggleAttribute("data-np-dimension-unset", index <= 0);
      updateRange(row, presets, index < 0 ? value : undefined);
      if (row.marks && row.marks.childElementCount !== presets.length) {
        row.marks.replaceChildren(...presets.map(() => document.createElement("i")));
      }
    }
    if (row.custom) {
      const label = root.dataset[custom ? "preset" : "custom"] ?? "";
      row.custom.hidden = !presets.length;
      row.custom.setAttribute("aria-pressed", String(custom));
      row.custom.setAttribute("aria-label", label);
      row.custom.title = label;
    }
    row.measure.hidden = !custom;
    const parsed = amount.exec(presets[index]?.amount ?? value);
    row.initialNumber = parsed?.[1] ?? "";
    row.number.value = row.initialNumber;
    row.number.placeholder = value ? "" : inherited;
    const unit = parsed && Number(parsed[1]) === 0 ? mode?.unit ?? parsed[2] : parsed?.[2];
    row.unit.value = unit ?? mode?.unit ?? (group.key === "width" && presets.length ? "%" : "px");
    if (row.customRange) {
      row.customRange.hidden = !custom;
      syncCustomRange(row.customRange, row.number, row.unit.value);
    }
    row.existing.textContent = presets[index]?.label ?? value;
    row.existing.hidden = !value || (custom ? Boolean(parsed) : index >= 0);
    setInvalid(row, false);
  };

  const render = (resetRowModes = false) => {
    if (resetRowModes) rowModes.clear();
    renderedScope = surface.scope();
    for (const group of groups) {
      const supported = (row: Row) => row.keys.every(surface.supports);
      const paired = group.rows.filter(row => row.keys.length === 2 && supported(row));
      const mixed = paired.filter(row => read(row.keys[0]!) !== read(row.keys[1]!));
      const split = splitModes.get(groupId(group)) ?? false;
      const combined = split ? [] : paired.filter(row => !mixed.includes(row));
      if (group.link) {
        const label = root.dataset[split ? "link" : "unlink"] ?? "";
        group.link.hidden = !paired.length;
        group.link.setAttribute("aria-label", label);
        group.link.title = label;
        group.link.querySelector("[data-np-dimension-linked]")?.toggleAttribute("hidden", split);
        group.link.querySelector("[data-np-dimension-unlinked]")?.toggleAttribute("hidden", !split);
        group.element.toggleAttribute("data-np-dimension-split", split);
      }
      if (group.mixed) group.mixed.hidden = split || !mixed.length;
      for (const row of group.rows) {
        row.element.hidden = row.keys.length === 2 ? !combined.includes(row) :
          !supported(row) || combined.some(pair => pair.keys.includes(row.keys[0]!));
        if (!row.element.hidden) renderRow(group, row);
      }
      group.element.hidden = group.rows.every(row => row.element.hidden);
    }
    root.hidden = groups.every(group => group.element.hidden);
  };

  const write = (group: Group, row: Row, value: string) => {
    if (row.element.hidden || renderedScope !== surface.scope() || row.keys.some(key => !surface.supports(key))) return;
    if (row.keys.every(key => read(key) === value)) return;
    const focus = document.activeElement;
    surface.write(Object.fromEntries(row.keys.map(key => [key, value])));
    if (row.element.hidden && row.element.contains(focus)) {
      const next = group.rows.find(candidate => !candidate.element.hidden && candidate.keys.includes(row.keys[0]!));
      if (next) (next.measure.hidden ? next.range : next.number)?.focus();
    }
  };

  for (const group of groups) {
    group.link?.addEventListener("click", () => {
      splitModes.set(groupId(group), !splitModes.get(groupId(group)));
      render();
    });
    for (const row of group.rows) {
      row.custom?.addEventListener("click", () => {
        const id = rowId(group, row);
        rowModes.set(id, { ...rowModes.get(id), custom: row.measure.hidden });
        render();
      });
      row.range?.addEventListener("input", () => {
        row.range!.toggleAttribute("data-np-dimension-unset", row.range!.value === "0");
        updateRange(row, options(group));
      });
      row.range?.addEventListener("change", () => {
        const selected = options(group)[row.range!.valueAsNumber];
        if (selected) write(group, row, selected.value);
      });

      const commitNumber = () => {
        const raw = row.number.value.replace(/^\+/, "");
        const matched = amount.exec(raw);
        const zero = /^-?(?:0+(?:\.0+)?|\.0+)$/.test(raw);
        const value = raw === "" ? "" : zero ? "0" : raw + row.unit.value;
        const maxLength = group.key === "width" ? 64 :
          group.key === "contentSize" || group.key === "wideSize" || row.customRange ? 128 : 8192;
        const invalid = row.number.validity.badInput || raw !== "" &&
          (!matched || Boolean(matched[2]) || !Number.isFinite(Number(raw)) ||
            row.number.validity.rangeUnderflow || value.length > maxLength);
        setInvalid(row, invalid);
        if (!invalid) write(group, row, value);
      };
      row.number.addEventListener("input", () => {
        setInvalid(row, false);
        if (row.customRange) syncCustomRange(row.customRange, row.number, row.unit.value);
      });
      row.number.addEventListener("change", commitNumber);
      const slider = row.customRange;
      if (slider) {
        const syncNumber = () => {
          row.number.value = slider.value;
          slider.setAttribute("aria-valuetext", `${slider.value}${row.unit.value}`);
          setInvalid(row, false);
        };
        slider.addEventListener("input", syncNumber);
        slider.addEventListener("change", () => {
          syncNumber();
          commitNumber();
        });
      }
      row.number.addEventListener("keydown", event => {
        if (event.key === "Enter") {
          event.preventDefault();
          if (row.number.value !== row.initialNumber || row.number.validity.badInput) commitNumber();
        }
      });
      row.unit.addEventListener("change", () => {
        const id = rowId(group, row);
        rowModes.set(id, { ...rowModes.get(id), unit: row.unit.value });
        if (row.customRange) syncCustomRange(row.customRange, row.number, row.unit.value);
        if (row.number.value || row.number.validity.badInput) commitNumber();
      });
    }
  }
  return render;
}

export function normalizeDimensionValue(value: string, key: string): string {
  const raw = value.trim();
  if (key === "width") {
    return raw.replace(/^var\(--(?:np-dimension-|wp--preset--dimension--)([a-z0-9][a-z0-9-]*)\)$/, "var:preset|dimension|$1");
  }
  return raw.replace(/^var:preset\|spacing\|([a-z0-9][a-z0-9-]*)$/, "var(--np-spacing-$1)")
    .replace(/^var\(--wp--preset--spacing--([a-z0-9][a-z0-9-]*)\)$/, "var(--np-spacing-$1)");
}
