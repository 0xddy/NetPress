import { render } from "preact";
import { useLayoutEffect } from "preact/hooks";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { CreatePatternDialog, type CreatePatternDialogProps } from "./CreatePatternDialog";
import type { PatternService } from "./service";
import { fakePatternService, PATTERN_REF_DEFINITION } from "./testing";

const TREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/heading", attrs: { text: "二", level: 3 } },
    { id: "c", type: "core/paragraph", attrs: { text: "三" } },
  ],
};
const CATEGORIES = [
  { name: "contact", label: "联系", termId: 5 },
  { name: "footer", label: "页脚", termId: 6 },
];
const cleanups: (() => void)[] = [];

afterEach(() => {
  for (const cleanup of cleanups.splice(0)) cleanup();
  vi.restoreAllMocks();
});

async function setup(
  patterns: PatternService = fakePatternService(), tree = TREE, to = 6,
  focus: Pick<CreatePatternDialogProps, "opener" | "closeMenu" | "onFocusCanvas"> = {},
) {
  const host = document.createElement("div");
  const root = document.createElement("div");
  document.body.append(host, root);
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, PATTERN_REF_DEFINITION],
    tree,
    patterns,
  });
  const store = createStore(canvas, null);
  const announce = vi.fn();
  const onClose = vi.fn(() => render(null, root));
  function Parent() {
    // 模拟父布局抢焦点，名称框须在布局完成后获得焦点。
    useLayoutEffect(() => canvas.view.focus(), []);
    return (
      <CreatePatternDialog store={store} from={0} to={to} onClose={onClose} announce={announce} {...focus} />
    );
  }
  await act(() => render(<Parent />, root));
  cleanups.push(() => {
    render(null, root);
    canvas.view.destroy();
    host.remove();
    root.remove();
  });
  const dialog = document.querySelector<HTMLElement>('[role="dialog"]')!;
  const name = dialog.querySelector<HTMLInputElement>('[placeholder="我的样板"]')!;
  const category = dialog.querySelector<HTMLInputElement>('[role="combobox"]')!;
  const sync = dialog.querySelector<HTMLInputElement>('[role="switch"]')!;
  const submit = dialog.querySelector<HTMLButtonElement>('[type="submit"]')!;
  return { canvas, dialog, name, category, sync, submit, onClose, announce };
}

async function type(input: HTMLInputElement, value: string) {
  await act(() => {
    input.value = value;
    void input.dispatchEvent(new InputEvent("input", { bubbles: true }));
  });
}

async function key(input: HTMLInputElement, value: string, init: KeyboardEventInit = {}) {
  await act(
    () =>
      void input.dispatchEvent(
        new KeyboardEvent("keydown", {
          key: value,
          bubbles: true,
          cancelable: true,
          ...init,
        }),
      ),
  );
}

function tokens(dialog: HTMLElement) {
  return [...dialog.querySelectorAll(".npe-pdlg__token > span")].map((token) => token.textContent);
}

describe("添加样板", () => {
  it("默认文案、顺序、小尺寸与焦点一致，空白名称禁用添加，取消返回画布", async () => {
    const patterns = fakePatternService();
    const { canvas, dialog, name, category, sync, submit, onClose } = await setup(patterns);
    expect(dialog.getAttribute("aria-label")).toBe("添加样板");
    expect(dialog.classList.contains("has-size-small")).toBe(true);
    expect(dialog.textContent).toBe(
      "添加样板显示名称分类用逗号或回车分隔。已同步在多个位置同步此图案。取消添加",
    );
    expect([...dialog.querySelectorAll("label")].map((label) => label.textContent)).toEqual([
      "显示名称",
      "分类",
      "已同步",
    ]);
    expect(document.activeElement).toBe(name);
    expect(name.value).toBe("");
    expect(category.getAttribute("aria-expanded")).toBe("false");
    expect(sync.checked).toBe(true);
    expect(submit.disabled).toBe(true);
    await type(name, "  ");
    await act(
      () =>
        void dialog.querySelector("form")!.dispatchEvent(new Event("submit", { cancelable: true })),
    );
    expect(submit.disabled).toBe(true);
    expect(patterns.created).toEqual([]);
    expect(patterns.calls).toEqual(["list"]);
    await type(name, "页脚");
    expect(submit.disabled).toBe(false);
    const cancel = [...dialog.querySelectorAll("button")].find(
      (button) => button.textContent === "取消",
    )!;
    await act(() => cancel.click());
    expect(onClose).toHaveBeenCalledOnce();
    expect(canvas.view.hasFocus()).toBe(true);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });

  it("分类建议支持键盘与鼠标，回车、逗号、粘贴成标记，输入法确认不提交", async () => {
    const patterns = fakePatternService({ categories: CATEGORIES });
    const { dialog, name, category } = await setup(patterns);
    await type(name, "页脚");
    await type(category, "联");
    expect(dialog.querySelector('[role="option"]')!.textContent).toBe("联系");
    await key(category, "ArrowDown");
    expect(dialog.querySelector('[role="option"]')!.getAttribute("aria-selected")).toBe("true");
    await key(category, "Enter");
    expect(tokens(dialog)).toEqual(["联系"]);
    await type(category, "contact");
    await key(category, ",");
    expect(tokens(dialog)).toEqual(["联系"]);
    await type(category, "页");
    await act(() => dialog.querySelector<HTMLButtonElement>('[role="option"]')!.click());
    expect(tokens(dialog)).toEqual(["联系", "页脚"]);
    expect(document.activeElement).toBe(category);
    await act(
      () =>
        void category.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true })),
    );
    await type(category, "新分类");
    await key(category, "Enter", { isComposing: true });
    await key(category, ",", { keyCode: 229 });
    expect(tokens(dialog)).toEqual(["联系", "页脚"]);
    expect(category.value).toBe("新分类");
    expect(patterns.created).toEqual([]);
    await act(
      () => void category.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true })),
    );
    await key(category, "Enter");
    await type(category, " 活动, 展示，待输入");
    expect(tokens(dialog)).toEqual(["联系", "页脚", "新分类", "活动", "展示"]);
    expect(category.value).toBe("待输入");
    await act(() => dialog.querySelector<HTMLButtonElement>('[aria-label="移除 联系"]')!.click());
    await type(category, "");
    await key(category, "Backspace");
    expect(tokens(dialog)).toEqual(["页脚", "新分类", "活动"]);
  });

  it("取消回到菜单项；重新打开并创建后关闭菜单，交给列表的画布回焦", async () => {
    const opener = document.createElement("button");
    document.body.append(opener);
    cleanups.push(() => opener.remove());
    const closeMenu = vi.fn(() => opener.remove());
    const onFocusCanvas = vi.fn();
    const focus = { opener, closeMenu, onFocusCanvas };
    const patterns = fakePatternService();
    const { dialog } = await setup(patterns, TREE, 6, focus);
    const cancel = [...dialog.querySelectorAll("button")].find(button => button.textContent === "取消")!;
    await act(() => cancel.click());
    expect(document.activeElement).toBe(opener);
    expect(closeMenu).not.toHaveBeenCalled();
    expect(onFocusCanvas).not.toHaveBeenCalled();

    const { name, submit } = await setup(patterns, TREE, 6, focus);
    await type(name, "同步样板");
    await act(async () => submit.click());
    expect(closeMenu).toHaveBeenCalledOnce();
    expect(onFocusCanvas).toHaveBeenCalledOnce();
    expect(opener.isConnected).toBe(false);
  });

  it("同步提交既有 slug 与新名称，仅替换打开时所选范围", async () => {
    const patterns = fakePatternService({ categories: CATEGORIES, nextId: 12 });
    const { canvas, name, category, submit, onClose, announce } = await setup(patterns);
    await type(name, " 页脚 ");
    await type(category, "联系");
    await key(category, "Enter");
    await type(category, "新分类");
    await act(async () => submit.click());
    expect(patterns.created).toEqual([
      {
        title: "页脚",
        synced: true,
        categories: ["contact", "新分类"],
        blocks: TREE.blocks.slice(0, 2),
      },
    ]);
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((block) => block.type)).toEqual(["core/pattern-ref", "core/paragraph"]);
    expect(blocks[0]!.attrs).toEqual({ ref: 12 });
    expect(blocks[1]).toEqual(TREE.blocks[2]);
    expect(announce).toHaveBeenCalledWith("已创建同步样板「页脚」");
    expect(onClose).toHaveBeenCalledOnce();
  });

  it("关闭同步后保存副本，文档保持原样", async () => {
    const patterns = fakePatternService();
    const { canvas, name, sync, submit, announce } = await setup(patterns);
    const opened = canvas.view.state.doc;
    await type(name, "副本");
    await act(() => sync.click());
    await act(async () => submit.click());
    expect(patterns.created).toEqual([
      { title: "副本", synced: false, categories: [], blocks: TREE.blocks.slice(0, 2) },
    ]);
    expect(canvas.view.state.doc).toBe(opened);
    expect(announce).toHaveBeenCalledWith("已创建样板「副本」");
  });

  it("单个禁止移除的区块创建非同步副本，保留区块身份、锁和既有元数据", async () => {
    const patterns = fakePatternService({ nextId: 12 });
    const first = { ...TREE.blocks[0]!, attrs: { text: "一", lock: { remove: true }, metadata: { custom: "保留" } } };
    const { canvas, name, sync, submit } = await setup(patterns, { ...TREE, blocks: [first, ...TREE.blocks.slice(1)] }, 3);
    expect(sync.disabled).toBe(true);
    expect(sync.checked).toBe(false);
    await type(name, "独立副本");
    await act(async () => submit.click());
    expect(patterns.created).toEqual([{ title: "独立副本", synced: false, categories: [], blocks: [first] }]);
    expect(canvas.getTree().blocks[0]).toEqual({
      ...first,
      name: "独立副本",
      attrs: { ...first.attrs, metadata: { custom: "保留", patternName: "user/12", name: "独立副本" } },
    });
  });

  it("分类创建失败保留名称、标记、待输入分类和开关，重试使用相同输入", async () => {
    const patterns = fakePatternService({ categories: CATEGORIES });
    const create = vi.spyOn(patterns, "create").mockRejectedValueOnce(new Error("分类创建失败"));
    const { canvas, dialog, name, category, sync, submit, onClose } = await setup(patterns);
    const opened = canvas.view.state.doc;
    await type(name, "失败后重试");
    await type(category, "联系");
    await key(category, "Enter");
    await type(category, "新分类");
    await act(() => sync.click());
    await act(async () => submit.click());
    expect(dialog.querySelector('[role="alert"]')!.textContent).toBe("创建失败：分类创建失败");
    expect(name.value).toBe("失败后重试");
    expect(tokens(dialog)).toEqual(["联系"]);
    expect(category.value).toBe("新分类");
    expect(sync.checked).toBe(false);
    expect(submit.disabled).toBe(false);
    expect(canvas.view.state.doc).toBe(opened);
    expect(onClose).not.toHaveBeenCalled();
    await act(async () => submit.click());
    expect(create).toHaveBeenCalledTimes(2);
    expect(create.mock.calls[1]).toEqual(create.mock.calls[0]);
    expect(onClose).toHaveBeenCalledOnce();
  });

  it("保存途中禁用重复提交，文档变化后保留新内容并提示未替换", async () => {
    const patterns = fakePatternService();
    const originalCreate = patterns.create;
    let complete!: () => void;
    const pending = new Promise<void>((resolve) => {
      complete = resolve;
    });
    const create = vi.spyOn(patterns, "create").mockImplementation(async (pattern) => {
      await pending;
      return originalCreate(pattern);
    });
    const { canvas, dialog, name, submit, announce, onClose } = await setup(patterns);
    await type(name, "保存中");
    await act(async () => submit.click());
    expect(submit.disabled).toBe(true);
    const cancel = [...dialog.querySelectorAll("button")].find(button => button.textContent === "取消")!;
    expect(cancel.disabled).toBe(true);
    await key(name, "Escape");
    expect(onClose).not.toHaveBeenCalled();
    await act(
      () =>
        void dialog.querySelector("form")!.dispatchEvent(new Event("submit", { cancelable: true })),
    );
    expect(patterns.create).toHaveBeenCalledOnce();
    canvas.view.dispatch(canvas.view.state.tr.insertText("新", 1));
    const edited = canvas.view.state.doc;
    await act(async () => {
      complete();
      await create.mock.results[0]!.value;
    });
    expect(canvas.view.state.doc).toBe(edited);
    expect(patterns.created[0]!.blocks).toEqual(TREE.blocks.slice(0, 2));
    expect(announce).toHaveBeenCalledWith("已创建同步样板「保存中」，原来的区块没有换掉");
  });
});
