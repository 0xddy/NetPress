import { expect, it, vi } from "vitest";

import { initStyleOutline } from "./site-style-outline";

it("同页后退和前进保留样式草稿，并让离开工作区的事件继续传播", () => {
  const route = "/admin/site-editor/styles";
  history.replaceState(null, "", route);
  document.body.innerHTML = `
    <form data-site-style-shell="${route}">
      <input name="styleSection" value="overview" />
      <div data-site-style-subheader><h3 data-site-style-title></h3></div>
      <div data-site-style-panel="overview"><a href="?section=colors" data-site-style-link="colors" data-style-label="Colors">Colors</a></div>
      <div data-site-style-panel="colors" hidden><input name="token.color.base" value="#ffffff" /></div>
    </form>`;
  const form = document.querySelector("form")!;
  const navigate = vi.fn();
  const enhancedNavigation = vi.fn();
  window.addEventListener("popstate", enhancedNavigation);
  try {
    const outline = initStyleOutline(form, navigate)!;
    const overviewState = history.state;
    outline.open("colors");
    const colorState = history.state;
    const color = form.querySelector<HTMLInputElement>('input[name="token.color.base"]')!;
    color.value = "#123456";

    history.replaceState(overviewState, "", route);
    window.dispatchEvent(new PopStateEvent("popstate", { state: overviewState }));
    expect(form.dataset["siteStyleSection"]).toBe("overview");
    expect(enhancedNavigation).not.toHaveBeenCalled();

    history.replaceState(colorState, "", `${route}?section=colors`);
    window.dispatchEvent(new PopStateEvent("popstate", { state: colorState }));
    expect(form.dataset["siteStyleSection"]).toBe("colors");
    expect(color.value).toBe("#123456");

    history.replaceState(null, "", "/admin/site-editor");
    window.dispatchEvent(new PopStateEvent("popstate"));
    expect(enhancedNavigation).toHaveBeenCalledOnce();
  } finally {
    form.remove();
    window.dispatchEvent(new PopStateEvent("popstate"));
    window.removeEventListener("popstate", enhancedNavigation);
    history.replaceState(null, "", "/");
  }
});
