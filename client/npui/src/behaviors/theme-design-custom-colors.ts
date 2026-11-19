export const STYLE_CUSTOM_COLORS = "np:theme-custom-colors";

type CustomColor = { slug: string; name: string; value: string };

/** 用当前调色板草稿填充区块和边框色板的自定义分组。 */
export function bindStyleCustomColors(form: HTMLFormElement, root: HTMLElement, kind: "block" | "border", refresh: () => void): void {
  const border = kind === "border";
  const option = border ? "npBorderColorChoice" : "npBlockChoice";
  const selector = border ? "[data-np-border-color-choice]" : "[data-np-block-choice]";
  const groups = [...root.querySelectorAll<HTMLElement>(`[data-np-style-custom-colors="${kind}"]`)].map((group) => ({
    group,
    list: group.querySelector<HTMLElement>("[data-np-style-custom-choices]")!,
    original: [...group.parentElement!.querySelectorAll<HTMLButtonElement>(selector)],
  }));
  if (!groups.length) return;

  let previous = "";
  form.addEventListener(STYLE_CUSTOM_COLORS, (event) => {
    if (!(event instanceof CustomEvent)) return;
    const { colors, stored } = event.detail as { colors: readonly CustomColor[]; stored: readonly CustomColor[] };
    const key = JSON.stringify(event.detail);
    if (key === previous) return;
    previous = key;

    const managed = new Set([...colors, ...stored].map(({ slug }) => reference(slug)));
    for (const { group, list, original } of groups) {
      // 仅以实时自定义分组替换本编辑器管理的预设。保留站点导入的其他颜色。
      for (const button of original) button.hidden = managed.has(button.dataset[option]!);
      list.replaceChildren(...colors.map((color) => {
        const button = document.createElement("button");
        button.className = "np-btn np-btn--sm";
        button.type = "button";
        button.title = color.name;
        button.setAttribute("aria-label", color.name);
        button.setAttribute("aria-pressed", "false");
        button.dataset[option] = reference(color.slug);
        if (border) button.dataset["sample"] = color.value;
        const swatch = document.createElement("span");
        swatch.className = border ? "pg-block-controls__swatch" : "pg-design__block-swatch";
        swatch.setAttribute("aria-hidden", "true");
        swatch.style.backgroundColor = color.value;
        button.append(swatch);
        return button;
      }));
      group.hidden = colors.length === 0;
    }
    refresh();
  });
}


function reference(slug: string): string {
  return `var(--np-color-${slug})`;
}
