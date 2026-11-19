import { beforeEach, describe, expect, it, vi } from "vitest";

import type { MediaChoice } from "./media-picker";

const picked: (MediaChoice[] | null)[] = [];

vi.mock("./media-picker", () => ({
  pickMedia: vi.fn(() => Promise.resolve(picked.shift() ?? null)),
}));

const { init } = await import("./media-field");
const { pickMedia } = await import("./media-picker");

const FIELD = `
<div class="np-media-field" data-np-media-field data-np-media-mime="image/">
  <input type="hidden" name="featuredMediaId" value="">
  <span class="np-media-field__thumb" data-np-media-thumb><svg data-icon="media"></svg></span>
  <span class="np-media-field__body"><span class="np-media-field__name" data-np-media-name></span>
    <span class="np-row">
      <button type="button" class="np-btn np-btn--sm" data-np-media-pick>选择</button>
      <button type="button" class="np-btn np-btn--sm np-btn--ghost" data-np-media-clear hidden>移除</button>
    </span>
  </span>
</div>`;

function field(): HTMLElement {
  return document.querySelector<HTMLElement>("[data-np-media-field]")!;
}

function hidden(): HTMLInputElement {
  return field().querySelector<HTMLInputElement>("input[type='hidden']")!;
}

function pick(): HTMLButtonElement {
  return field().querySelector<HTMLButtonElement>("[data-np-media-pick]")!;
}

function clear(): HTMLButtonElement {
  return field().querySelector<HTMLButtonElement>("[data-np-media-clear]")!;
}

/** 等行为层那个 await 走完。 */
function settle(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

beforeEach(() => {
  document.body.innerHTML = FIELD;
  picked.length = 0;
  init();
});

describe("[data-np-media-field]", () => {
  it("选完写值、换缩略与文案，并派发冒泡的 input", async () => {
    picked.push([
      {
        id: 7,
        url: "/media/cover.webp",
        thumbUrl: "/media/cover.webp",
        alt: "云海",
        title: "cover.webp",
        caption: "",
        mimeType: "image/webp",
        variants: {},
        align: "none",
        link: "none",
        linkUrl: "",
        size: "full",
      },
    ]);
    const events: string[] = [];
    document.addEventListener("input", (event) =>
      events.push((event.target as HTMLElement).tagName),
    );

    pick().click();
    await settle();

    expect(pickMedia).toHaveBeenCalledWith({ mime: "image/", multiple: false });
    expect(hidden().value).toBe("7");
    expect(field().querySelector("img")?.getAttribute("src")).toBe("/media/cover.webp");
    expect(field().querySelector("[data-np-media-name]")?.textContent).toBe("cover.webp");
    expect(pick().textContent).toBe("更换");
    expect(clear().hidden).toBe(false);
    expect(events).toEqual(["INPUT"]);
  });

  it("取消不动字段", async () => {
    picked.push(null);
    pick().click();
    await settle();

    expect(hidden().value).toBe("");
    expect(pick().textContent).toBe("选择");
    expect(clear().hidden).toBe(true);
  });

  it("恢复草稿值和缩略图，只有用户移除时才派发 input", () => {
    const onInput = vi.fn();
    field().addEventListener("input", onInput);
    const hydrate = (detail: { id: number; name: string; url?: string }) => {
      field().dispatchEvent(new CustomEvent("np:media-field-hydrate", { detail, bubbles: true }));
    };

    hydrate({ id: 7, name: "" });
    expect(hidden().value).toBe("7");
    expect(clear().hidden).toBe(false);
    expect(pick().textContent).toBe("更换");

    hydrate({ id: 7, name: "logo.webp", url: "/media/logo.webp" });
    expect(field().querySelector("img")?.getAttribute("src")).toBe("/media/logo.webp");
    expect(field().querySelector("[data-np-media-name]")?.textContent).toBe("logo.webp");
    expect(onInput).not.toHaveBeenCalled();

    clear().click();
    expect(hidden().value).toBe("");
    expect(onInput).toHaveBeenCalledOnce();
  });

  it("移除清空并把文案改回「选择」", async () => {
    picked.push([
      {
        id: 7,
        url: "/media/cover.webp",
        alt: "",
        title: "cover.webp",
        caption: "",
        mimeType: "image/webp",
        variants: {},
        align: "none",
        link: "none",
        linkUrl: "",
        size: "full",
      },
    ]);
    pick().click();
    await settle();

    clear().click();

    expect(hidden().value).toBe("");
    expect(field().querySelector("img")).toBeNull();
    expect(field().querySelector("svg[data-icon='media']")).not.toBeNull();
    expect(field().querySelector("[data-np-media-name]")?.textContent).toBe("");
    expect(pick().textContent).toBe("选择");
    expect(clear().hidden).toBe(true);
  });
});
