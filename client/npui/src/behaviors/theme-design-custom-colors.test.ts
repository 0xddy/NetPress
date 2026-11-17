import { expect, it, vi } from "vitest";
import { bindStyleCustomColors, STYLE_CUSTOM_COLORS } from "./theme-design-custom-colors";

it("区块与边框实时替换各自的草稿色，仍显示导入站点的颜色", () => {
  const form = document.createElement("form");
  const stored = [{ slug: "np-custom-1", name: "Original", value: "#123456" }];
  const send = (colors: typeof stored) => form.dispatchEvent(new CustomEvent(STYLE_CUSTOM_COLORS, { detail: { colors, stored } }));
  const selectors = { block: "data-np-block-choice", border: "data-np-border-color-choice" };
  for (const kind of ["block", "border"] as const) {
    const root = document.createElement("div");
    const attribute = selectors[kind];
    root.innerHTML = `
      <button ${attribute}="var(--np-color-legacy)">Imported</button>
      <button ${attribute}="var(--np-color-np-custom-1)">Original</button>
      <div data-np-style-custom-colors="${kind}"><div data-np-style-custom-choices></div></div>`;
    form.append(root);
    const refresh = vi.fn();
    bindStyleCustomColors(form, root, kind, refresh);
    const visible = () => [...root.querySelectorAll<HTMLButtonElement>(`[${attribute}]:not([hidden])`)];
    send([{ ...stored[0]!, name: "Edited", value: "#33669988" }]);
    expect(visible().map(button => button.getAttribute("aria-label") ?? button.textContent)).toEqual(["Imported", "Edited"]);
    expect(refresh).toHaveBeenCalledOnce();
    send([]);
    expect(visible().map(button => button.textContent)).toEqual(["Imported"]);
    expect(refresh).toHaveBeenCalledTimes(2);
    send(stored);
    expect(visible().map(button => button.getAttribute("aria-label") ?? button.textContent)).toEqual(["Imported", "Original"]);
  }
});
