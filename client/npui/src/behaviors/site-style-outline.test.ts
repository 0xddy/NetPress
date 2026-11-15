import { expect, it, vi } from "vitest";

import { initStyleOutline } from "./site-style-outline";
import { initThemeBlocks } from "./theme-design-blocks";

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
  vi.stubGlobal("matchMedia", () => ({ matches: false }));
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
    vi.unstubAllGlobals();
    history.replaceState(null, "", "/");
  }
});

it("样式手册内打开区块后可选择变体，并在返回时保留草稿及恢复焦点", async () => {
  const route = "/admin/site-editor/styles";
  history.replaceState(null, "", `${route}?preview=stylebook`);
  document.body.innerHTML = `
    <form data-site-style-shell="${route}">
      <input name="styleSection" value="overview" />
      <input name="styleDetail" /><input name="stylePreview" />
      <button type="button" data-site-style-preview>Site preview</button>
      <button type="button" data-site-style-controls>Styles</button>
      <div><div data-site-style-screen>
        <div data-site-style-subheader><h3 data-site-style-title tabindex="-1"></h3></div>
        <div data-site-style-panel="overview">
          <a href="?section=blocks" data-site-style-link="blocks" data-style-label="Blocks">Blocks</a>
        </div>
        <div data-site-style-panel="blocks" data-np-style-blocks hidden>
          <input type="hidden" name="styleBlockPatch" />
          <div data-np-block-directory>
            <input data-np-block-search />
            <button type="button" data-np-block-type="core/button" data-label="Button"
                    data-properties="color variant.outline.color" data-np-block-variants='{"outline":"Outline"}'>Button</button>
            <p data-np-block-empty hidden></p>
          </div>
          <div data-np-block-editor hidden>
            <button type="button" data-np-block-back>Back</button>
            <h3 data-np-block-title tabindex="-1"></h3>
            <div data-np-block-variant-field hidden>
              <div data-np-block-variant-choices>
                <button type="button" data-np-block-variant-choice="" aria-pressed="true">Default</button>
              </div>
            </div>
          </div>
        </div>
      </div></div>
    </form>`;
  const form = document.querySelector("form")!;
  const screen = form.querySelector("[data-site-style-screen]")!;
  const navigator = vi.fn();
  const scope = vi.fn();
  const animation = vi.fn((options: StartViewTransitionOptions) => {
    const finished = Promise.resolve().then(() => options.update?.());
    return { ready: finished, finished, skipTransition: vi.fn() };
  });
  const original = document.startViewTransition;
  document.startViewTransition = animation as unknown as typeof document.startViewTransition;
  vi.spyOn(screen, "getClientRects").mockReturnValue([{ width: 380 }] as unknown as DOMRectList);
  vi.stubGlobal("CSS", { supports: () => true });
  let mobile = false;
  let reduced = false;
  vi.stubGlobal("matchMedia", (query: string) => ({ matches: query.includes("prefers-reduced-motion") ? !reduced : mobile }));
  const settle = async () => { await animation.mock.results.at(-1)?.value.finished; await Promise.resolve(); };
  const field = form.querySelector<HTMLInputElement>('input[name="styleBlockPatch"]')!;
  const blockTitle = form.querySelector<HTMLElement>("[data-np-block-title]")!;
  form.addEventListener("np:theme-block-scope", scope);
  initThemeBlocks(form);
  const outline = initStyleOutline(form, navigator)!;
  try {
    outline.open("blocks", "core/button");
    await settle();
    expect(animation.mock.calls[0]?.[0].types).toEqual(["np-style-screen", "np-style-next"]);
    expect(navigator).toHaveBeenLastCalledWith("blocks", true);
    const base = { url: location.href, state: history.state };
    outline.open("blocks", "core/button");
    expect(animation).toHaveBeenCalledTimes(1);

    const variant = form.querySelector<HTMLButtonElement>('[data-np-block-variant-choice="outline"]')!;
    const draft = '{"core/button":{"variant.outline.color":"#123456"}}';
    field.value = draft;
    variant.click();
    await settle();
    expect(new URL(location.href).searchParams.get("detail")).toBe("core/button/variations/outline");
    expect(variant.getAttribute("aria-pressed")).toBe("true");
    expect(blockTitle.textContent).toBe("Outline");
    expect(document.activeElement).toBe(blockTitle);
    expect(scope.mock.lastCall?.[0].detail).toMatchObject({ type: "core/button", variant: "outline" });
    expect(animation.mock.calls[1]?.[0].types).toEqual(["np-style-screen", "np-style-next"]);
    const detail = { url: location.href, state: history.state };

    vi.spyOn(variant, "getClientRects").mockReturnValue([{ width: 70 }] as unknown as DOMRectList);
    history.replaceState(base.state, "", base.url);
    window.dispatchEvent(new PopStateEvent("popstate", { state: base.state }));
    await settle();
    expect(animation.mock.calls[2]?.[0].types).toEqual(["np-style-screen", "np-style-back"]);
    expect(document.activeElement).toBe(variant);
    expect(variant.getAttribute("aria-pressed")).toBe("false");

    history.replaceState(detail.state, "", detail.url);
    window.dispatchEvent(new PopStateEvent("popstate", { state: detail.state }));
    await settle();
    expect(variant.getAttribute("aria-pressed")).toBe("true");
    form.querySelector<HTMLButtonElement>("[data-np-block-back]")!.click();
    await settle();
    expect(new URL(location.href).searchParams.get("detail")).toBe("core/button");
    expect(document.activeElement).toBe(variant);
    expect(field.value).toBe(draft);

    const animations = animation.mock.calls.length;
    mobile = true;
    outline.open("overview", "", false);
    expect(navigator).toHaveBeenLastCalledWith("overview", true);
    mobile = false;
    reduced = true;
    outline.open("blocks", "core/button");
    expect(navigator).toHaveBeenLastCalledWith("blocks", true);
    expect(animation).toHaveBeenCalledTimes(animations);

    mobile = true;
    const mobileBlock = { url: location.href, state: history.state };
    variant.click();
    const mobileVariant = { url: location.href, state: history.state };
    const traverse = (frame: { url: string; state: unknown }) => {
      history.replaceState(frame.state, "", frame.url);
      window.dispatchEvent(new PopStateEvent("popstate", { state: frame.state }));
    };
    traverse(mobileBlock);
    expect(form.classList.contains("is-style-preview")).toBe(false);
    expect(document.activeElement).toBe(variant);
    traverse(mobileVariant);
    expect(form.classList.contains("is-style-preview")).toBe(false);
    expect(document.activeElement).toBe(blockTitle);

    form.querySelector<HTMLButtonElement>("[data-site-style-preview]")!.click();
    const mobilePreview = { url: location.href, state: history.state };
    traverse(mobileBlock);
    expect(form.classList.contains("is-style-preview")).toBe(false);
    traverse(mobilePreview);
    expect(form.classList.contains("is-style-preview")).toBe(true);
    expect(document.activeElement).toBe(form.querySelector("[data-site-style-controls]"));
    expect(field.value).toBe(draft);
  } finally {
    outline.destroy();
    form.remove();
    document.startViewTransition = original;
    vi.unstubAllGlobals();
    history.replaceState(null, "", "/");
  }
});
