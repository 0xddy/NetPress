import { setTranslations, type Block } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo } from "prosemirror-history";
import { afterEach, expect, it, vi } from "vitest";
import { nullPatternService, type PatternInfo } from "../../patterns/service";
import { fakePatternService, patternInfo } from "../../patterns/testing";
import { QueryStarter } from "./QueryStarter";
import { createCanvas } from "../create";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";

const mounts: HTMLElement[] = [];

afterEach(() => {
  for (const mount of mounts.splice(0)) {
    render(null, mount);
    mount.remove();
  }
  setTranslations(undefined);
  vi.restoreAllMocks();
});

it("查询样板导入保留原内容与扩展区块，随后编辑和选择分别撤销重做", async () => {
  const root = document.createElement("div");
  document.body.append(root);
  const definitions: BlockDefinition[] = [
    ...CORE_BLOCKS,
    {
      name: "core/query",
      title: "循环查询",
      category: "theme",
      icon: "loop",
      attributes: {
        perPage: { type: "integer", default: 10 },
        search: { type: "string", default: "" },
        postType: { type: "string", default: "post" },
        inherit: { type: "boolean", default: false },
      },
      content: { kind: "blocks" },
    },
    {
      name: "core/post-template",
      title: "文章模板",
      category: "theme",
      icon: "posts",
      attributes: {},
      content: { kind: "blocks" },
      parent: ["core/query"],
    },
  ];
  const pattern = patternInfo({
    name: "theme/query",
    title: "保留样板",
    blockTypes: ["core/query"],
    content: {
      v: 1,
      blocks: [
        {
          id: "original",
          type: "core/query",
          attrs: { perPage: 6, inherit: true, postType: "post", query: { inherit: true, postType: "post" } },
          children: [
            {
              id: "template",
              type: "core/post-template",
              attrs: { futureLayout: { gap: 19.2 } },
              children: [{ id: "parafirst", type: "core/paragraph", attrs: { text: "样板文章" } }],
            },
            { id: "extraone", type: "plugin/custom", attrs: { future: { keep: true } } },
          ],
        },
        { id: "design-tail", type: "core/paragraph", attrs: { text: "样板同级" } },
      ],
    },
  });
  const original = structuredClone(pattern);
  const canvas = createCanvas(root, {
    definitions,
    tree: {
      v: 1,
      blocks: [
        { id: "queryone", type: "core/query", attrs: { search: "原查询", futureQuery: true, postType: "page", namespace: "audit/page" } },
        { id: "tailtext", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
    patterns: fakePatternService({ items: [pattern] }),
  });
  const { view } = canvas;
  try {
    await act(async () => {
      await Promise.resolve();
    });
    await act(() => button(root, "选择").click());
    const dialog = document.querySelector<HTMLElement>('[role="dialog"]')!;
    await act(() => button(dialog, "保留样板").click());
    const imported = canvas.getTree();
    expect(imported.blocks[0]!.attrs).toMatchObject({
      perPage: 6, postType: "page", inherit: false, namespace: "audit/page",
      query: { postType: "page", inherit: false },
    });
    expect(imported.blocks[0]!.attrs).not.toHaveProperty("futureQuery");
    expect(imported.blocks[0]!.attrs?.search).not.toBe("原查询");
    expect(imported.blocks[0]!.children!.map((child) => child.type)).toEqual([
      "core/post-template",
      "plugin/custom",
    ]);
    expect(imported.blocks[0]!.children![1]!.attrs).toEqual({ future: { keep: true } });
    expect(imported.blocks[0]!.children![0]!.attrs).toEqual({ futureLayout: { gap: 19.2 } });
    expect(imported.blocks[1]!.attrs?.text).toBe("样板同级");
    expect(imported.blocks[2]!.id).toBe("tailtext");
    const copied = allBlocks(imported.blocks.slice(0, 2));
    const sourceIds = allBlocks(pattern.content.blocks).map((block) => block.id);
    expect(copied.every((block) => block.id !== "queryone" && !sourceIds.includes(block.id))).toBe(true);
    expect(new Set(copied.map((block) => block.id)).size).toBe(copied.length);
    expect(pattern).toEqual(original);
    await act(() => {
      const start = view.state.doc.child(0).nodeSize + view.state.doc.child(1).nodeSize;
      view.dispatch(view.state.tr.insertText("继续", start + 1));
    });
    expect(canvas.getTree().blocks[2]!.attrs!.text).toBe("继续后文");
    await act(() => {
      expect(undo(view.state, view.dispatch)).toBe(true);
    });
    expect(canvas.getTree()).toEqual(imported);
    await act(() => {
      expect(undo(view.state, view.dispatch)).toBe(true);
    });
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({ search: "原查询", futureQuery: true, postType: "page", namespace: "audit/page" });
    expect(button(root, "开始空白")).toBeTruthy();
    await act(() => {
      expect(redo(view.state, view.dispatch)).toBe(true);
    });
    expect(canvas.getTree()).toEqual(imported);
    await act(() => {
      expect(redo(view.state, view.dispatch)).toBe(true);
    });
    expect(canvas.getTree().blocks[2]!.attrs!.text).toBe("继续后文");
  } finally {
    canvas.destroy();
    root.remove();
  }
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
  const onChoose = vi.fn<(children: readonly Block[]) => void>();
  const onPattern = vi.fn<(pattern: PatternInfo) => boolean>().mockReturnValue(true);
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
    expect(children.map((child) => child.type)).toEqual([
      "core/post-template",
      "core/query-pagination",
      "core/query-no-results",
    ]);
    expect(children[0]!.children?.map((child) => child.type)).toEqual(types);
    expect(children[1]!.children?.map((child) => child.type)).toEqual([
      "core/query-pagination-previous",
      "core/query-pagination-numbers",
      "core/query-pagination-next",
    ]);
    expect(children[2]!.children).toEqual([
      {
        id: expect.any(String),
        type: "core/paragraph",
        attrs: { placeholder: "添加当查询返回无结果时所要显示的文本或区块。" },
      },
    ]);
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
    blockTypes: ["core/query"],
    content: { v: 1, blocks: [query, { id: "outside", type: "core/paragraph" }] },
  });
  const original = structuredClone(source);
  const photo = patternInfo({ ...source, name: "theme/photo", title: "照片博客", description: "文章网格" });
  const patterns = fakePatternService({
    items: [
      source,
      photo,
      patternInfo({ ...source, name: "user/1", title: "同步查询", synced: true, id: 1 }),
      patternInfo({ ...source, name: "theme/after", title: "非首根查询",
        content: { v: 1, blocks: [...source.content.blocks].reverse() } }),
      patternInfo({ ...source, name: "theme/unregistered", title: "未登记查询", blockTypes: [] }),
      patternInfo({ name: "theme/empty", title: "非查询样板" }),
      patternInfo({
        name: "theme/nested",
        title: "嵌套查询",
        content: { v: 1, blocks: [{ id: "wrapper", type: "core/group", children: [query] }] },
      }),
    ],
  });
  await act(async () => {
    render(<QueryStarter key="pattern" onChoose={onChoose} onPattern={onPattern} patterns={patterns} />, root);
  });
  await act(() => button(root, "选择").click());
  const dialog = document.querySelector<HTMLElement>('[role="dialog"]')!;
  expect(dialog).not.toBeNull();
  expect(dialog.getAttribute("aria-label")).toBe("选择一个样板");
  expect(dialog.querySelectorAll('[role="option"]')).toHaveLength(2);
  const search = dialog.querySelector<HTMLInputElement>('input[type="search"]')!;
  await act(() => {
    search.value = "文章网格";
    search.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(dialog.querySelectorAll('[role="option"]')).toHaveLength(1);
  expect(dialog.querySelector('[role="option"]')?.getAttribute("aria-label")).toBe("文章网格");
  await act(() => button(dialog, "文章网格").click());
  expect(document.querySelector('[role="dialog"]')).toBeNull();
  expect(onPattern).toHaveBeenCalledExactlyOnceWith(source);
  expect(onChoose).not.toHaveBeenCalled();
  expect(source).toEqual(original);
  expect(patterns.calls).toEqual(["list"]);

  const empty = fakePatternService({ items: patterns.loaded()!.items.slice(2) });
  await act(async () => {
    render(<QueryStarter key="empty" onChoose={onChoose} onPattern={onPattern} patterns={empty} />, root);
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
    domains: {
      netpress: {
        messages: {
          "QueryStarter.QueryLoop": "Query Loop",
          "QueryStarter.StartBlank": "Start blank",
          "QueryStarter.TitleDate": "Title and date",
          "QueryStarter.TitleExcerpt": "Title and excerpt",
          "QueryStarter.TitleDateExcerpt": "Title, date and excerpt",
          "QueryStarter.ImageDateTitle": "Image, date and title",
          "QueryStarter.AddTextOrBlocksThatWillDisplayWhenAQuery":
            "Add text or blocks for an empty query.",
        },
      },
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
  onChoose.mockClear();
  await act(() => button(root, "Title and date").click());
  expect(onChoose.mock.calls[0]![0][2]!.children![0]!.attrs!.placeholder).toBe(
    "Add text or blocks for an empty query.",
  );
  setTranslations(undefined);
  await act(() => render(<QueryStarter key="translated" onChoose={onChoose} />, root));
  expect(
    [...root.querySelectorAll("button")].map((item) => item.getAttribute("aria-label")),
  ).toEqual(variations.map(([label]) => label));
});
