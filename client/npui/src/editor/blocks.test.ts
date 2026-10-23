// 编辑器 DOM 行为的测试（jsdom）：挂载、插入、移动、删除、改字、选图、与 textarea 的同步。
// 测不了的（jsdom 没有真正的排版与剪贴板）：光标位置、Shift+Enter 插 br 之后的落点、粘贴（jsdom 构造不出带
// clipboardData 的 ClipboardEvent）——清洗本身在 sanitize.test.ts 里测。
import { beforeEach, describe, expect, it, vi } from "vitest";

import type { NpUi } from "../index";
import { init } from "./blocks";

interface Tree {
  v: number;
  blocks: { type: string; attrs?: Record<string, unknown> }[];
}

function need<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) {
    throw new Error("没找到要用的元素");
  }

  return value;
}

/** 搭一页：一个藏起来的 textarea + 一个编辑器容器。 */
function setup(json: string): { container: HTMLElement; textarea: HTMLTextAreaElement; inputs: number } {
  document.body.innerHTML = `<form><textarea id="np-body" hidden></textarea><div data-np-blocks="#np-body" data-np-media="image/"></div></form>`;
  const textarea = need(document.querySelector<HTMLTextAreaElement>("#np-body"));
  textarea.value = json;
  const container = need(document.querySelector<HTMLElement>("[data-np-blocks]"));
  const counter = { inputs: 0 };
  textarea.addEventListener("input", () => {
    counter.inputs += 1;
  });
  init();
  return {
    container,
    textarea,
    get inputs() {
      return counter.inputs;
    },
  };
}

function tree(textarea: HTMLTextAreaElement): Tree {
  return JSON.parse(textarea.value) as Tree;
}

function types(textarea: HTMLTextAreaElement): string[] {
  return tree(textarea).blocks.map((block) => block.type);
}

function rows(container: HTMLElement): HTMLElement[] {
  return [...container.querySelectorAll<HTMLElement>(".np-block")];
}

/** 把焦点落在某个区块上（插入位置按它算）。jsdom 里直接派发 focusin 比 focus() 可靠。 */
function focusRow(container: HTMLElement, index: number): void {
  need(rows(container)[index]).dispatchEvent(new FocusEvent("focusin", { bubbles: true }));
}

function clickIn(root: HTMLElement, selector: string): void {
  need(root.querySelector<HTMLElement>(selector)).click();
}

const twoParagraphs =
  '{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"一"}},{"type":"core/paragraph","attrs":{"text":"二"}}]}';

beforeEach(() => {
  document.body.innerHTML = "";
  delete window.npui;
});

describe("挂载", () => {
  it("画出工具条与区块", () => {
    const { container, textarea } = setup(twoParagraphs);
    expect(container.classList.contains("np-editor")).toBe(true);
    const toolbar = need(container.querySelector(".np-editor__toolbar"));
    expect(toolbar.getAttribute("role")).toBe("toolbar");
    expect(toolbar.querySelectorAll("[data-np-insert]")).toHaveLength(6);
    expect(rows(container)).toHaveLength(2);
    expect(need(rows(container)[0]).querySelector("[data-np-text]")?.getAttribute("aria-label")).toBe("段落");
    // 只是挂载，不动 textarea
    expect(textarea.value).toBe(twoParagraphs);
  });

  it("六种区块各画出自己的样子", () => {
    const { container } = setup(
      '{"v":1,"blocks":[{"type":"core/paragraph"},{"type":"core/heading","attrs":{"level":3,"text":"题"}},{"type":"core/list","attrs":{"ordered":true,"items":["一","二"]}},{"type":"core/quote","attrs":{"text":"引","citation":"某人"}},{"type":"core/image","attrs":{"url":"/a.jpg","alt":"图","width":800}},{"type":"core/separator"}]}',
    );
    const all = rows(container);
    expect(need(all[1]).querySelector("h3.np-block__text")?.getAttribute("aria-label")).toBe("标题 3");
    expect(need(all[1]).querySelectorAll("[data-np-level]")).toHaveLength(2);
    expect(need(all[2]).querySelector("ol.np-block__list")?.children).toHaveLength(2);
    expect(need(all[2]).querySelector("[data-np-ordered]")?.getAttribute("aria-pressed")).toBe("true");
    expect(need(all[3]).querySelector("[data-np-attr='citation']")).not.toBeNull();
    const image = need(need(all[4]).querySelector<HTMLImageElement>("img.np-block__img"));
    expect([image.getAttribute("src"), image.alt, image.width]).toEqual(["/a.jpg", "图", 800]);
    expect(need(all[5]).querySelector("hr.np-block__rule")).not.toBeNull();
    // 每个区块都有上移 / 下移 / 删除，头尾的按钮禁用
    expect(need(all[0]).querySelectorAll(".np-block__tools button")).toHaveLength(3);
    expect(need(all[0]).querySelector<HTMLButtonElement>("[data-np-move-up]")?.disabled).toBe(true);
    expect(need(all[5]).querySelector<HTMLButtonElement>("[data-np-move-down]")?.disabled).toBe(true);
  });

  it("不认识的区块只提示，但也能移动能删", () => {
    const { container } = setup('{"v":1,"blocks":[{"type":"acme/card","attrs":{"x":1}}]}');
    const row = need(rows(container)[0]);
    expect(row.querySelector(".np-block__unknown")?.textContent).toContain("保存时原样保留");
    expect(row.querySelector("code")?.textContent).toBe("acme/card");
    expect(row.querySelector("[data-np-text]")).toBeNull();
    expect(row.querySelector("[data-np-remove]")).not.toBeNull();
  });

  it("空正文给一句话", () => {
    const { container } = setup("");
    expect(rows(container)).toHaveLength(0);
    expect(container.querySelector(".np-block__empty")?.textContent).toContain("还没有内容");
  });

  it("再调一次 init() 不重复挂、不冲掉改到一半的内容", () => {
    const { container, textarea } = setup(twoParagraphs);
    const field = need(need(rows(container)[0]).querySelector<HTMLElement>("[data-np-text]"));
    field.textContent = "改过了";
    field.dispatchEvent(new Event("input", { bubbles: true }));
    init();
    expect(container.querySelectorAll(".np-editor__toolbar")).toHaveLength(1);
    expect(rows(container)).toHaveLength(2);
    expect(tree(textarea).blocks[0]?.attrs?.["text"]).toBe("改过了");
  });

  it("textarea 找不到就不挂", () => {
    document.body.innerHTML = `<div data-np-blocks="#nope"></div>`;
    init();
    expect(need(document.querySelector<HTMLElement>("[data-np-blocks]")).children).toHaveLength(0);
  });
});

describe("插入", () => {
  it("插在当前焦点区块之后", () => {
    const page = setup(twoParagraphs);
    focusRow(page.container, 0);
    clickIn(page.container, "[data-np-insert='heading']");
    expect(types(page.textarea)).toEqual(["core/paragraph", "core/heading", "core/paragraph"]);
    expect(page.inputs).toBe(1);
  });

  it("没有焦点就追加到末尾", () => {
    const page = setup(twoParagraphs);
    clickIn(page.container, "[data-np-insert='separator']");
    expect(types(page.textarea)).toEqual(["core/paragraph", "core/paragraph", "core/separator"]);
  });

  it("六个按钮各插自己的区块", () => {
    const page = setup("");
    for (const kind of ["paragraph", "heading", "list", "quote", "image", "separator"]) {
      clickIn(page.container, `[data-np-insert='${kind}']`);
    }

    expect(types(page.textarea)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/list",
      "core/quote",
      "core/image",
      "core/separator",
    ]);
  });

  it("Enter 在段落里新建下一个段落", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"一"}}]}');
    focusRow(page.container, 0);
    need(page.container.querySelector<HTMLElement>("[data-np-text]")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Enter", bubbles: true }),
    );
    expect(types(page.textarea)).toEqual(["core/paragraph", "core/paragraph"]);
  });

  it("Enter 在列表项里新建一项", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/list","attrs":{"items":["一","二"]}}]}');
    focusRow(page.container, 0);
    need(page.container.querySelector<HTMLElement>("[data-np-item='0']")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Enter", bubbles: true }),
    );
    expect(tree(page.textarea).blocks[0]?.attrs?.["items"]).toEqual(["一", "", "二"]);
  });
});

describe("移动与删除", () => {
  it("上移 / 下移换位置", () => {
    const page = setup(
      '{"v":1,"blocks":[{"type":"core/paragraph"},{"type":"core/heading"},{"type":"core/separator"}]}',
    );
    clickIn(need(rows(page.container)[1]), "[data-np-move-up]");
    expect(types(page.textarea)).toEqual(["core/heading", "core/paragraph", "core/separator"]);
    clickIn(need(rows(page.container)[0]), "[data-np-move-down]");
    expect(types(page.textarea)).toEqual(["core/paragraph", "core/heading", "core/separator"]);
  });

  it("删除区块", () => {
    const page = setup(twoParagraphs);
    clickIn(need(rows(page.container)[0]), "[data-np-remove]");
    expect(tree(page.textarea).blocks).toHaveLength(1);
    expect(tree(page.textarea).blocks[0]?.attrs?.["text"]).toBe("二");
  });

  it("删到一个不剩也行", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/separator"}]}');
    clickIn(need(rows(page.container)[0]), "[data-np-remove]");
    expect(tree(page.textarea).blocks).toHaveLength(0);
    expect(page.container.querySelector(".np-block__empty")).not.toBeNull();
  });

  it("空段落按 Backspace 删掉它", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"一"}},{"type":"core/paragraph"}]}');
    focusRow(page.container, 1);
    need(need(rows(page.container)[1]).querySelector<HTMLElement>("[data-np-text]")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }),
    );
    expect(tree(page.textarea).blocks).toHaveLength(1);
  });

  it("有字的段落按 Backspace 不动它", () => {
    const page = setup(twoParagraphs);
    need(need(rows(page.container)[1]).querySelector<HTMLElement>("[data-np-text]")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }),
    );
    expect(page.textarea.value).toBe(twoParagraphs);
  });

  it("空列表项按 Backspace 删这一项，删到空就删整块", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/list","attrs":{"items":["一",""]}}]}');
    need(page.container.querySelector<HTMLElement>("[data-np-item='1']")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }),
    );
    expect(tree(page.textarea).blocks[0]?.attrs?.["items"]).toEqual(["一"]);
  });

  it("只剩一个空列表项时 Backspace 删整块", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/list","attrs":{"items":[""]}}]}');
    need(page.container.querySelector<HTMLElement>("[data-np-item='0']")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }),
    );
    expect(tree(page.textarea).blocks).toHaveLength(0);
  });

  it("移动与删除都不碰未知区块的内容", () => {
    const original = { id: "x", type: "acme/card", attrs: { a: [1, { b: null }] }, children: [{ type: "core/paragraph" }] };
    const page = setup(JSON.stringify({ v: 1, blocks: [{ type: "core/paragraph" }, original] }));
    clickIn(need(rows(page.container)[1]), "[data-np-move-up]");
    clickIn(need(rows(page.container)[1]), "[data-np-remove]");
    expect(tree(page.textarea).blocks).toEqual([original]);
  });
});

describe("改内容", () => {
  it("改段落文字写回 textarea 并派发 input", () => {
    const page = setup(twoParagraphs);
    const field = need(need(rows(page.container)[0]).querySelector<HTMLElement>("[data-np-text]"));
    field.innerHTML = '新的<span class="x">文字</span><script>x()</script>';
    field.dispatchEvent(new Event("input", { bubbles: true }));
    expect(tree(page.textarea).blocks[0]?.attrs?.["text"]).toBe("新的文字");
    expect(page.inputs).toBe(1);
  });

  it("改列表的某一项只改那一项", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/list","attrs":{"items":["一","二"]}}]}');
    const item = need(page.container.querySelector<HTMLElement>("[data-np-item='1']"));
    item.textContent = "改了";
    item.dispatchEvent(new Event("input", { bubbles: true }));
    expect(tree(page.textarea).blocks[0]?.attrs?.["items"]).toEqual(["一", "改了"]);
  });

  it("标题 2 / 3 切换", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/heading","attrs":{"level":2,"text":"题"}}]}');
    clickIn(page.container, "[data-np-level='3']");
    expect(tree(page.textarea).blocks[0]?.attrs).toEqual({ level: 3, text: "题" });
    expect(page.container.querySelector("h3.np-block__text")).not.toBeNull();
  });

  it("列表编号切换", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/list","attrs":{"items":["一"]}}]}');
    clickIn(page.container, "[data-np-ordered]");
    expect(tree(page.textarea).blocks[0]?.attrs?.["ordered"]).toBe(true);
    expect(page.container.querySelector("ol.np-block__list")).not.toBeNull();
  });

  it("替代文本、说明、出处改了就存", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/image","attrs":{"url":"/a.jpg"}},{"type":"core/quote"}]}');
    const alt = need(page.container.querySelector<HTMLInputElement>("[data-np-attr='alt']"));
    alt.value = "一张图";
    alt.dispatchEvent(new Event("input", { bubbles: true }));
    const citation = need(page.container.querySelector<HTMLInputElement>("[data-np-attr='citation']"));
    citation.value = "某人";
    citation.dispatchEvent(new Event("input", { bubbles: true }));
    expect(tree(page.textarea).blocks[0]?.attrs).toMatchObject({ alt: "一张图" });
    expect(tree(page.textarea).blocks[1]?.attrs).toMatchObject({ citation: "某人" });
  });

  it("页面改了 textarea（纯文本模式切回来）就重新读", () => {
    const page = setup(twoParagraphs);
    page.textarea.value = '{"v":1,"blocks":[{"type":"core/separator"}]}';
    page.textarea.dispatchEvent(new Event("change", { bubbles: true }));
    expect(rows(page.container)).toHaveLength(1);
    expect(page.container.querySelector("hr.np-block__rule")).not.toBeNull();
  });
});

describe("选图", () => {
  it("没有媒体选择器就禁用按钮并说一句", () => {
    const page = setup('{"v":1,"blocks":[{"type":"core/image"}]}');
    expect(need(page.container.querySelector<HTMLButtonElement>("[data-np-pick]")).disabled).toBe(true);
    expect(page.container.querySelector(".np-help")?.textContent).toBe("媒体选择器不可用");
  });

  it("选中之后写 url / alt / 尺寸 / mediaId", async () => {
    const pickMedia = vi.fn().mockResolvedValue([
      { id: 12, url: "/media/qinling.jpg", alt: "秋天的秦岭", title: "秦岭", width: 1600, height: 900, mimeType: "image/jpeg" },
    ]);
    window.npui = { toast: vi.fn(), pickMedia } as unknown as NpUi;
    const page = setup('{"v":1,"blocks":[{"type":"core/image"}]}');
    const button = need(page.container.querySelector<HTMLButtonElement>("[data-np-pick]"));
    expect(button.disabled).toBe(false);
    expect(button.textContent).toBe("选择图片");
    button.click();
    await vi.waitFor(() => {
      expect(tree(page.textarea).blocks[0]?.attrs).toEqual({
        url: "/media/qinling.jpg",
        alt: "秋天的秦岭",
        width: 1600,
        height: 900,
        mediaId: 12,
      });
    });
    expect(pickMedia).toHaveBeenCalledWith({ mime: "image/", multiple: false });
    expect(need(page.container.querySelector<HTMLButtonElement>("[data-np-pick]")).textContent).toBe("更换");
  });

  it("取消了什么都不改", async () => {
    window.npui = { toast: vi.fn(), pickMedia: vi.fn().mockResolvedValue(null) } as unknown as NpUi;
    const page = setup('{"v":1,"blocks":[{"type":"core/image","attrs":{"url":"/a.jpg","alt":"图"}}]}');
    need(page.container.querySelector<HTMLButtonElement>("[data-np-pick]")).click();
    await Promise.resolve();
    expect(tree(page.textarea).blocks[0]?.attrs).toEqual({ url: "/a.jpg", alt: "图" });
  });
});
