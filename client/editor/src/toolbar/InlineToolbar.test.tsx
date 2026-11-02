import { render } from "preact";
import { __ } from "@netpress/editor-sdk";
import { closeHistory, undo } from "prosemirror-history";
import { act } from "preact/test-utils";
import { TextSelection } from "prosemirror-state";
import { NodeSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { createStore, type EditorStore } from "../ui/store";
import { InlineToolbar } from "./InlineToolbar";
import { LanguagePopover } from "./LanguagePopover";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { nullMediaService, type MediaService } from "../media/service";

interface Mounted {
  readonly canvas: Canvas;
  readonly store: EditorStore;
  /** 界面挂在这里（不和画布抢同一个元素）。 */
  readonly ui: HTMLElement;
  readonly host: HTMLElement;
}

const mounted: Mounted[] = [];

/** 起画布 + 界面；text 是第一段的行内 HTML。 */
function open(text: string, media: MediaService = nullMediaService): Mounted {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  const holder: { store?: EditorStore } = {};
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text } }] },
    onTransaction: () => holder.store?.notify(),
  });
  holder.store = createStore(canvas, null, media);
  const item: Mounted = { canvas, store: holder.store, ui, host };
  mounted.push(item);
  return item;
}

/** 选中第一段里的一段文字（段落内容从 1 开始）。 */
function select({ canvas }: Mounted, from: number, to: number): void {
  const { view } = canvas;
  act(() => {
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, from, to)));
  });
}

function draw(item: Mounted, linkRequest: number): void {
  act(() => {
    render(
      <InlineToolbar store={item.store} container={item.host} linkRequest={linkRequest} />,
      item.ui,
    );
  });
}

function find(item: Mounted, selector: string): HTMLElement {
  const element = item.ui.querySelector<HTMLElement>(selector);
  if (!element) throw new Error(`界面上没有 ${selector}`);
  return element;
}

function click(element: HTMLElement): void {
  act(() => {
    element.dispatchEvent(new MouseEvent("click", { bubbles: true }));
  });
}

/** 第一段的行内 HTML。 */
function html({ canvas }: Mounted): string {
  return String(canvas.getTree().blocks[0]?.attrs?.text ?? "");
}

afterEach(() => {
  while (mounted.length > 0) {
    const item = mounted.pop()!;
    render(null, item.ui);
    item.canvas.destroy();
  }
  document.body.innerHTML = "";
});

describe("行内格式工具栏", () => {
  it("脚注菜单保留所选正文并聚焦新注释，只读与绑定时入口禁用", async () => {
    const item = open("甲乙丙");
    select(item, 1, 3);
    draw(item, 0);
    const choose = async () => {
      click(find(item, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
      const entry = [...item.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find(
        (button) => button.textContent === __("Footnotes.Title"),
      )!;
      expect(entry).toBeDefined();
      click(entry);
      await act(async () => {
        await Promise.resolve();
      });
      return entry;
    };
    await choose();
    const reference = item.host.querySelector<HTMLElement>("sup[data-fn]")!;
    expect(reference).not.toBeNull();
    expect(item.canvas.getTree().blocks[0]!.attrs!.text).toContain("甲乙<sup");
    expect(item.canvas.view.state.doc.firstChild!.textContent).toBe("甲乙1丙");
    const note = document.getElementById(reference.dataset.fn!)!;
    expect(document.activeElement).toBe(note);
    act(() =>
      item.canvas.view.dispatch(
        item.canvas.view.state.tr.setSelection(NodeSelection.create(item.canvas.view.state.doc, 3)),
      ),
    );
    draw(item, 0);
    const existing = await choose();
    expect(existing.getAttribute("aria-checked")).toBe("true");
    expect(item.canvas.getTree().blocks.at(-1)!.attrs!.notes).toHaveLength(1);
    expect(document.activeElement).toBe(note);
    act(() => {
      undo(item.canvas.view.state, item.canvas.view.dispatch);
    });
    expect(item.canvas.getTree().blocks[0]).toEqual({
      id: "a",
      type: "core/paragraph",
      attrs: { text: "甲乙丙" },
    });
    expect(item.canvas.getTree().blocks).toHaveLength(2);
    expect(item.canvas.getTree().blocks[1]!.type).toBe("core/footnotes");
    expect(item.canvas.view.state.doc.lastChild!.attrs.notes).toEqual([]);
    select(item, 1, 3);
    act(() => {
      item.canvas.view.setProps({ editable: () => false });
      item.store.notify();
    });
    draw(item, 0);
    const entry = await choose();
    expect(
      entry.getAttribute("aria-disabled") === "true" || (entry as HTMLButtonElement).disabled,
    ).toBe(true);
    expect(item.host.querySelector("sup[data-fn]")).toBeNull();
    click(find(item, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
    act(() => {
      item.canvas.view.setProps({ editable: () => true });
      item.canvas.view.dispatch(
        item.canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
          text: { source: "test/text" },
        }),
      );
    });
    draw(item, 0);
    const bound = await choose();
    expect(
      bound.getAttribute("aria-disabled") === "true" || (bound as HTMLButtonElement).disabled,
    ).toBe(true);
    expect(item.host.querySelector("sup[data-fn]")).toBeNull();
  });
  it("内联图片替换选区、编辑宽度与替代文字，并支持删除撤销和取消过期选择", async () => {
    const media = fakeMediaService({ picks: [[mediaInfo(15, { alt: "湖", width: 800 })], null] });
    const item = open("一二三四", media);
    select(item, 1, 3);
    draw(item, 0);
    const choose = async () => {
      click(find(item, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
      const entry = [...item.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find(
        (entry) => entry.textContent === __("BlockFormats.InlineImage"),
      )!;
      await act(async () => {
        entry.click();
        await Promise.resolve();
      });
    };
    await choose();
    expect(media.calls).toContain("pick:image/");
    expect(html(item)).toContain('style="width: 150px;"');
    expect(item.canvas.view.state.doc.textContent).toBe("三四");
    const form = document.querySelector<HTMLFormElement>(".npe-inline-image")!;
    expect(form).not.toBeNull();
    act(() => {
      form.querySelector("input")!.value = "60.5";
      form.querySelector("input")!.dispatchEvent(new Event("input", { bubbles: true }));
      form.querySelector("textarea")!.value = "湖 <景>";
      form.querySelector("textarea")!.dispatchEvent(new Event("input", { bubbles: true }));
    });
    act(() => {
      form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    });
    expect(html(item)).toContain("width: 60.5px;");
    expect(item.canvas.view.state.doc.firstChild!.firstChild!.attrs.alt).toBe("湖 <景>");
    // 外部更新了同位置、同 URL 的节点，旧表单也不能覆盖较新的替代文字。
    act(() => {
      const view = item.canvas.view;
      const tr = view.state.tr.setNodeMarkup(1, undefined, {
        ...view.state.doc.nodeAt(1)!.attrs,
        alt: "外部更新",
      });
      view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 1)));
    });
    act(() => {
      form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    });
    expect(item.canvas.view.state.doc.nodeAt(1)!.attrs.alt).toBe("外部更新");
    act(() => {
      item.canvas.view.dispatch(closeHistory(item.canvas.view.state.tr).deleteSelection());
    });
    expect(html(item)).toBe("三四");
    act(() => {
      undo(item.canvas.view.state, item.canvas.view.dispatch);
    });
    expect(html(item)).toContain("<img");
    select(item, 2, 3);
    await choose();
    expect(item.canvas.view.state.selection.from).toBe(2);
    expect(document.activeElement).toBe(item.canvas.view.dom);

    let resolve!: (value: readonly ReturnType<typeof mediaInfo>[] | null) => void;
    const delayed = open("原选区", {
      ...fakeMediaService(),
      pick: () =>
        new Promise((done) => {
          resolve = done;
        }),
    });
    select(delayed, 1, 3);
    draw(delayed, 0);
    click(find(delayed, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
    click(
      [...delayed.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find(
        (entry) => entry.textContent === __("BlockFormats.InlineImage"),
      )!,
    );
    select(delayed, 2, 3);
    select(delayed, 1, 3);
    await act(async () => {
      resolve([mediaInfo(16, { width: 80 })]);
      await Promise.resolve();
    });
    expect(html(delayed)).toBe("原选区");
    delayed.canvas.view.setProps({ editable: () => false });
    draw(delayed, 0);
    click(find(delayed, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
    const disabledImage = [...delayed.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find(
      (entry) => entry.textContent === __("BlockFormats.InlineImage"),
    )!;
    expect(disabledImage.getAttribute("aria-disabled")).toBe("true");
    // 宿主媒体窗口会使工具栏随焦点重排，原编辑视图未变时结果仍应写回。
    let finish!: (value: readonly ReturnType<typeof mediaInfo>[] | null) => void;
    const remounted = open("原文目标", {
      ...fakeMediaService(),
      pick: () =>
        new Promise((done) => {
          finish = done;
        }),
    });
    select(remounted, 1, 3);
    draw(remounted, 0);
    click(find(remounted, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
    click(
      [...remounted.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find(
        (entry) => entry.textContent === __("BlockFormats.InlineImage"),
      )!,
    );
    act(() => {
      render(null, remounted.ui);
    });
    await act(async () => {
      finish(null);
      await Promise.resolve();
    });
    expect(html(remounted)).toBe("原文目标");
    expect(remounted.canvas.view.state.selection.from).toBe(1);
    expect(remounted.canvas.view.state.selection.to).toBe(3);
    expect(document.activeElement).toBe(remounted.canvas.view.dom);
    draw(remounted, 0);
    click(find(remounted, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
    click(
      [...remounted.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find(
        (entry) => entry.textContent === __("BlockFormats.InlineImage"),
      )!,
    );
    act(() => {
      render(null, remounted.ui);
    });
    await act(async () => {
      finish([mediaInfo(17)]);
      await Promise.resolve();
    });
    expect(html(remounted)).toContain('class="wp-image-17"');
    expect(remounted.canvas.view.state.doc.textContent).toBe("目标");
    draw(remounted, 0);
    const nextTarget = document.createElement("button");
    document.body.append(nextTarget);
    const oldFocus = vi.spyOn(remounted.canvas.view, "focus");
    nextTarget.focus();
    act(() => {
      nextTarget.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    });
    expect(oldFocus).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(nextTarget);
    delayed.canvas.view.setProps({ editable: () => true });
    act(() => {
      const view = delayed.canvas.view;
      view.dispatch(
        view.state.tr.setNodeMarkup(0, undefined, {
          ...view.state.doc.firstChild!.attrs,
          npBindings: { text: { source: "netpress/post-data", args: { field: "title" } } },
        }),
      );
    });
    draw(delayed, 0);
    expect(disabledImage.getAttribute("aria-disabled")).toBe("true");
  });
  it("语言按原文字选区定位，取消与重开保留选区，过期文档不应用旧位置", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    let top = 100;
    vi.spyOn(item.canvas.view, "coordsAtPos").mockImplementation((pos) => ({
      left: pos === 1 ? 210 : 270,
      right: pos === 1 ? 210 : 270,
      top,
      bottom: top + 25,
    }));
    const anchor = document.createElement("button");
    document.body.append(anchor);
    vi.spyOn(anchor, "getBoundingClientRect").mockReturnValue(new DOMRect(700, 500, 30, 30));
    const close = () => render(null, item.ui);
    const show = () =>
      act(() =>
        render(
          <LanguagePopover view={item.canvas.view} anchor={anchor} onClose={close} />,
          item.ui,
        ),
      );
    show();
    const dialog = () => document.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog().style.left).toBe("210px");
    expect(dialog().style.top).toBe("133px");
    expect(dialog().querySelector<HTMLElement>(".npe-c-popover__content")!.style.width).toBe(
      "240px",
    );
    expect(document.activeElement).toBe(dialog().querySelector("input"));
    top = 75;
    act(() => {
      window.dispatchEvent(new Event("scroll"));
    });
    expect(dialog().style.top).toBe("108px");
    select(item, 3, 3);
    act(() => {
      dialog().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    expect(document.activeElement).toBe(anchor);
    expect(item.canvas.view.state.selection.from).toBe(1);
    expect(item.canvas.view.state.selection.to).toBe(3);
    expect(html(item)).toBe("一二三四");
    show();
    expect(dialog().querySelector<HTMLSelectElement>("select")!.value).toBe("ltr");
    act(() => {
      document.body.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    });
    expect(dialog()).toBeNull();
    expect(item.canvas.view.state.selection.to).toBe(3);
    show();
    act(() => {
      item.canvas.view.dispatch(item.canvas.view.state.tr.insertText("新", 1));
    });
    act(() => {
      document
        .querySelector(".npe-language")!
        .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    });
    expect(html(item)).toBe("新一二三四");
    expect(
      item.canvas.view.state.doc.rangeHasMark(1, 4, item.canvas.view.state.schema.marks.language!),
    ).toBe(false);
    expect(dialog()).toBeNull();
  });
  it("更多格式保留选区，语言可应用、撤销和直接去除，键盘输入可切换", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    const menu = () => click(find(item, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
    const choose = (label: string) => {
      const entry = [...item.ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find((entry) =>
        entry.textContent?.includes(label),
      );
      expect(entry).toBeDefined();
      if (label === __("Common.Language")) {
        act(() => {
          entry!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
        });
      } else click(entry!);
    };
    menu();
    choose(__("BlockFormats.KeyboardInput"));
    expect(html(item)).toBe("<kbd>一二</kbd>三四");
    menu();
    choose(__("BlockFormats.KeyboardInput"));
    expect(html(item)).toBe("一二三四");
    item.canvas.view.dispatch(closeHistory(item.canvas.view.state.tr));
    menu();
    choose(__("Common.Language"));
    const form = document.querySelector<HTMLFormElement>(".npe-language")!;
    expect(form).not.toBeNull();
    expect(form.querySelector("select")!.value).toBe("ltr");
    act(() => {
      const input = form.querySelector("input")!;
      input.value = "fr";
      input.dispatchEvent(new Event("input", { bubbles: true }));
      const select = form.querySelector("select")!;
      select.value = "rtl";
      select.dispatchEvent(new Event("change", { bubbles: true }));
    });
    act(() => {
      form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    });
    expect(html(item)).toContain('<bdo lang="fr" dir="rtl">一二</bdo>');
    expect(document.querySelector(".npe-language")).toBeNull();
    act(() => {
      undo(item.canvas.view.state, item.canvas.view.dispatch);
    });
    expect(html(item)).toBe("一二三四");
    menu();
    choose(__("Common.Language"));
    act(() => {
      document
        .querySelector(".npe-language")!
        .dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    expect(document.querySelector(".npe-language")).toBeNull();
    expect(html(item)).toBe("一二三四");
    menu();
    choose(__("Common.Language"));
    act(() => {
      document
        .querySelector(".npe-language")!
        .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    });
    expect(
      item.canvas.view.state.doc.rangeHasMark(1, 3, item.canvas.view.state.schema.marks.language!),
    ).toBe(true);
    menu();
    choose(__("Common.Language"));
    expect(document.querySelector(".npe-language")).toBeNull();
    expect(html(item)).toBe("一二三四");
  });
  it("没选中文字时不画", () => {
    const item = open("一二三四");
    draw(item, 0);
    expect(item.ui.querySelector("[role=toolbar]")).toBeNull();
  });

  it("选中文字后出现，点加粗就加粗", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    const toolbar = find(item, "[role=toolbar]");
    expect(toolbar.getAttribute("aria-label")).toBe("格式");
    const bold = find(item, '[aria-label="粗体"]');
    expect(bold.getAttribute("aria-pressed")).toBe("false");
    click(bold);
    expect(html(item)).toBe("<strong>一二</strong>三四");
    expect(find(item, '[aria-label="粗体"]').getAttribute("aria-pressed")).toBe("true");
  });

  it("Ctrl K（linkRequest 加一）开链接浮层，应用后加上链接", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).toBeNull();
    draw(item, 1);
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).not.toBeNull();
    const input = find(item, "input.np-input") as HTMLInputElement;
    act(() => {
      input.value = "a.test/x";
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    click(find(item, ".np-btn--primary"));
    expect(html(item)).toBe('<a href="https://a.test/x">一二</a>三四');
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).toBeNull();
  });

  it("地址不对时留着浮层、挂一条错误", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    draw(item, 1);
    const input = find(item, "input.np-input") as HTMLInputElement;
    act(() => {
      input.value = "javascript:alert(1)";
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    click(find(item, ".np-btn--primary"));
    expect(find(item, ".np-field-error").textContent).toBe("地址不对");
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).not.toBeNull();
    expect(html(item)).toBe("一二三四");
  });

  it("光标在链接里：按钮按下态，浮层预填地址、可以去掉链接", () => {
    const item = open('前<a href="https://a.test">链接</a>后');
    select(item, 3, 3);
    draw(item, 0);
    draw(item, 1);
    expect(find(item, '[aria-label="链接"]').getAttribute("aria-pressed")).toBe("true");
    const input = find(item, "input.np-input") as HTMLInputElement;
    expect(input.value).toBe("https://a.test");
    click(find(item, ".np-btn--link-danger"));
    expect(html(item)).toBe("前链接后");
  });

  it("标题列表和代码选字均可使用键盘输入与语言菜单", () => {
    for (const type of ["core/heading", "core/list", "core/code"]) {
      const host = document.createElement("div");
      const ui = document.createElement("div");
      document.body.append(host, ui);
      const holder: { store?: EditorStore } = {};
      const canvas = createCanvas(host, {
        definitions: CORE_BLOCKS,
        tree: {
          v: 1,
          blocks: [
            type === "core/list"
              ? {
                  id: "a",
                  type,
                  children: [{ id: "li", type: "core/list-item", attrs: { text: "测试文字" } }],
                }
              : { id: "a", type, attrs: { text: "测试文字" } },
          ],
        },
        onTransaction: () => holder.store?.notify(),
      });
      holder.store = createStore(canvas, null);
      const item: Mounted = { canvas, store: holder.store, ui, host };
      mounted.push(item);
      let from = 0;
      canvas.view.state.doc.descendants((node, pos) => {
        if (!from && node.inlineContent) from = pos + 1;
      });
      select(item, from, from + 2);
      draw(item, 0);
      const choose = (label: string) => {
        click(find(item, `[aria-label="${__("InlineToolbar.MoreFormatting")}"]`));
        click(
          [...ui.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find((entry) =>
            entry.textContent?.includes(label),
          )!,
        );
      };
      choose(__("BlockFormats.KeyboardInput"));
      expect(
        canvas.view.state.doc.rangeHasMark(from, from + 2, canvas.view.state.schema.marks.kbd!),
      ).toBe(true);
      choose(__("Common.Language"));
      const form = document.querySelector<HTMLFormElement>(".npe-language")!;
      act(() => {
        form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
      });
      expect(
        canvas.view.state.doc.rangeHasMark(
          from,
          from + 2,
          canvas.view.state.schema.marks.language!,
        ),
      ).toBe(true);
    }
  });
});
