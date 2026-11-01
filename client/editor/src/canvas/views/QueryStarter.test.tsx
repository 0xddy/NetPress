import { setTranslations, type Block } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, expect, it, vi } from "vitest";
import { nullPatternService } from "../../patterns/service";
import { fakePatternService, patternInfo } from "../../patterns/testing";
import { QueryStarter } from "./QueryStarter";

const mounts: HTMLElement[] = [];

afterEach(() => {
  for (const mount of mounts.splice(0)) {
    render(null, mount);
    mount.remove();
  }
  setTranslations(undefined);
  vi.restoreAllMocks();
});

function button(root: HTMLElement, title: string): HTMLButtonElement {
  const found = [...root.querySelectorAll("button")].find(
    (element) => (element.getAttribute("aria-label") ?? element.textContent) === title,
  );
  if (!found) throw new Error(`没有找到「${title}」按钮`);
  return found;
}

function allBlocks(blocks: readonly Block[]): Block[] {
  return blocks.flatMap((block) => [block, ...allBlocks(block.children ?? [])]);
}

it("首次插入选择四种空白样式或查询样板，保留原属性并更新整棵子树 ID", async () => {
  const root = document.createElement("div");
  document.body.append(root);
  mounts.push(root);
  const onChoose = vi.fn<(children: readonly Block[], attrs?: Block["attrs"]) => void>();
  const ids = new Set<string>();
  const variations = [
    ["标题和日期", ["core/post-title", "core/post-date"]],
    ["标题和摘要", ["core/post-title", "core/post-excerpt"]],
    ["标题、日期和摘要", ["core/post-title", "core/post-date", "core/post-excerpt"]],
    ["图片、日期和标题", ["core/post-featured-image", "core/post-date", "core/post-title"]],
  ] as const;

  for (const [title, types] of variations) {
    await act(() => render(<QueryStarter key={title} onChoose={onChoose} />, root));
    expect(root.querySelector("h2")?.textContent).toBe("循环查询");
    expect(root.querySelector("p")?.textContent).toBe("为查询循环选择一个样板或以空白开始。");
    expect([...root.querySelectorAll("button")].map((item) => item.textContent)).toEqual([
      "开始空白",
    ]);
    await act(() => button(root, "开始空白").click());
    expect(onChoose).not.toHaveBeenCalled();
    expect(root.querySelector("p")?.textContent).toBe("选择样式变化以开始：");
    expect(
      [...root.querySelectorAll("button")].map((item) => item.getAttribute("aria-label")),
    ).toEqual(variations.map(([label]) => label));
    await act(() => button(root, title).click());
    expect(onChoose).toHaveBeenCalledOnce();
    const children = onChoose.mock.calls[0]![0];
    expect(children).toHaveLength(1);
    expect(children[0]!.type).toBe("core/post-template");
    expect(children[0]!.children?.map((child) => child.type)).toEqual(types);
    for (const child of children[0]!.children!) {
      expect(child.attrs).toBeUndefined();
    }
    for (const block of allBlocks(children)) {
      expect(block.id).toMatch(/^[a-z0-9]{8}$/);
      expect(ids.has(block.id)).toBe(false);
      ids.add(block.id);
    }
    onChoose.mockClear();
  }

  const query: Block = {
    id: "query",
    type: "core/query",
    attrs: { perPage: 6 },
    children: [
      {
        id: "template",
        type: "core/post-template",
        v: 2,
        attrs: { layout: { type: "grid", columnCount: 2 }, className: "original" },
        ignoredHookedBlocks: ["plugin/decoration"],
        children: [
          {
            id: "group",
            type: "core/group",
            attrs: { style: { spacing: { padding: "20px" } } },
            children: [
              {
                id: "title",
                type: "core/post-title",
                attrs: { isLink: false, level: 3 },
                bindings: { title: { source: "core/field", args: { key: "custom-title" } } },
              },
            ],
          },
        ],
      },
      { id: "extra", type: "core/paragraph", attrs: { text: "样板附加内容" } },
    ],
  };
  const source = patternInfo({
    name: "theme/query",
    title: "文章网格",
    content: { v: 1, blocks: [{ id: "outside", type: "core/paragraph" }, query] },
  });
  const original = structuredClone(source);
  const patterns = fakePatternService({
    items: [
      source,
      patternInfo({ ...source, name: "user/1", title: "同步查询", synced: true, id: 1 }),
      patternInfo({ name: "theme/empty", title: "非查询样板" }),
      patternInfo({
        name: "theme/nested",
        title: "嵌套查询",
        content: { v: 1, blocks: [{ id: "wrapper", type: "core/group", children: [query] }] },
      }),
    ],
  });
  await act(async () => {
    render(<QueryStarter key="pattern" onChoose={onChoose} patterns={patterns} />, root);
  });
  await act(() => button(root, "选择").click());
  const dialog = document.querySelector<HTMLElement>('[role="dialog"]')!;
  expect(dialog).not.toBeNull();
  expect(dialog.getAttribute("aria-label")).toBe("选择一个样板");
  expect(dialog.querySelectorAll('[role="option"]')).toHaveLength(1);
  await act(() => button(dialog, "文章网格").click());
  expect(document.querySelector('[role="dialog"]')).toBeNull();
  expect(onChoose).toHaveBeenCalledOnce();
  const chosen = onChoose.mock.calls[0]![0];
  expect(onChoose.mock.calls[0]![1]).toEqual({ perPage: 6 });
  const before = allBlocks(query.children!);
  const after = allBlocks(chosen);
  expect(after).toHaveLength(before.length);
  for (const [index, block] of after.entries()) {
    expect(block).toEqual({
      ...before[index],
      id: expect.any(String),
      ...(block.children ? { children: block.children } : {}),
    });
    expect(block.id).toMatch(/^[a-z0-9]{8}$/);
    expect(before.some((item) => item.id === block.id)).toBe(false);
    expect(ids.has(block.id)).toBe(false);
    ids.add(block.id);
  }
  expect(source).toEqual(original);
  expect(chosen[0]!.attrs).not.toBe(query.children![0]!.attrs);
  expect(after.find((block) => block.type === "core/post-title")!.bindings).not.toBe(
    before.find((block) => block.type === "core/post-title")!.bindings,
  );
  expect(patterns.calls).toEqual(["list"]);

  const empty = fakePatternService({ items: patterns.loaded()!.items.slice(1) });
  await act(async () => {
    render(<QueryStarter key="empty" onChoose={onChoose} patterns={empty} />, root);
  });
  expect(empty.calls).toEqual(["list"]);
  expect(root.querySelectorAll("button")).toHaveLength(1);
  expect(button(root, "开始空白")).toBeTruthy();
  const unavailableList = vi.spyOn(nullPatternService, "list");
  await act(() =>
    render(
      <QueryStarter key="unavailable" onChoose={onChoose} patterns={nullPatternService} />,
      root,
    ),
  );
  expect(unavailableList).not.toHaveBeenCalled();
  expect(root.querySelectorAll("button")).toHaveLength(1);

  setTranslations({
    locale: "en-US",
    messages: {
      循环查询: "Query Loop",
      开始空白: "Start blank",
      标题和日期: "Title and date",
      标题和摘要: "Title and excerpt",
      "标题、日期和摘要": "Title, date and excerpt",
      "图片、日期和标题": "Image, date and title",
    },
  });
  await act(() => render(<QueryStarter key="translated" onChoose={onChoose} />, root));
  expect(root.querySelector("h2")?.textContent).toBe("Query Loop");
  await act(() => button(root, "Start blank").click());
  expect(
    [...root.querySelectorAll("button")].map((item) => item.getAttribute("aria-label")),
  ).toEqual([
    "Title and date",
    "Title and excerpt",
    "Title, date and excerpt",
    "Image, date and title",
  ]);
  setTranslations(undefined);
  await act(() => render(<QueryStarter key="translated" onChoose={onChoose} />, root));
  expect(
    [...root.querySelectorAll("button")].map((item) => item.getAttribute("aria-label")),
  ).toEqual(variations.map(([label]) => label));
});
