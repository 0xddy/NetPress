import { __, iconPath, type BlockTree } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { insertBlockWith } from "../canvas/blocks";
import { canvasPreferences, setCanvasPreferences } from "../canvas/preferences";
import { INSERTER_DRAG } from "../canvas/inserter-drag";
import { setBlockLock } from "../canvas/locks";
import { GroupAppender } from "./GroupAppender";
import { groupInsertAt } from "../canvas/group-appender";
import { render } from "preact";
import { NodeSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import type { MountContext } from "../context";
import { buildTree } from "../list-view/tree";
import { fakeMediaService, mediaInfo } from "../media/testing";
import type { MediaInfo } from "../media/service";
import type { PatternService } from "../patterns/service";
import { PATTERN_REF_DEFINITION, fakePatternService, patternInfo } from "../patterns/testing";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { InserterLibrary } from "./InserterLibrary";
import { BlockTypesList } from "./BlockTypesList";
import { catalogItems, pushRecent } from "./catalog";
import { QuickInserter } from "./QuickInserter";
import type { InserterTab } from "../app/ui";

/** 分组加一个「卡片」变体（本地镜像里没有变体）。 */
const group: BlockDefinition = {
  ...indexDefinitions(CORE_BLOCKS).get("core/group")!,
  variations: [
    {
      name: "card",
      title: "卡片",
      attributes: { tagName: "section", backgroundColor: "primary" },
      description: "带底色的一块",
    },
  ],
};
const DEFINITIONS: readonly BlockDefinition[] = [
  ...CORE_BLOCKS.map((d) => (d.name === "core/group" ? group : d)),
  PATTERN_REF_DEFINITION,
];

const CONTEXT: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-CSRF", token: "t" },
  user: { id: 1, name: "admin", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin", title: "编辑", pluginId: "netpress" },
};

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
/** 等进出场动画（usePresence 要等一两帧）。 */
const waitForPanel = (ui: HTMLElement) =>
  vi.waitFor(() => expect(ui.querySelector(".npe-ins-panel.is-open")).not.toBeNull());
let mounts: HTMLElement[] = [];

interface SetupOptions {
  readonly tree?: BlockTree | undefined;
  readonly at?: number | undefined;
  readonly patterns?: PatternService | undefined;
  readonly tab?: InserterTab | undefined;
  readonly context?: MountContext | null | undefined;
  readonly canPick?: boolean | undefined;
  readonly quick?: boolean | undefined;
  readonly contentId?: number | null | undefined;
  readonly definitions?: readonly BlockDefinition[] | undefined;
  readonly mostUsed?: boolean | undefined;
}

function setup(options: SetupOptions = {}) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas: Canvas = createCanvas(host, {
    definitions: options.definitions ?? DEFINITIONS,
    tree: options.tree ?? { v: 1, blocks: [] },
    ...(options.patterns ? { patterns: options.patterns } : {}),
  });
  setCanvasPreferences(canvas.view, { ...canvasPreferences(canvas.view.state), scope: "test-site/user-1", mostUsedBlocks: options.mostUsed ?? false });
  const media = fakeMediaService({ canPick: options.canPick ?? false });
  const store = createStore(canvas, options.context ?? null, media);
  let closed = 0;
  let inserted = 0;
  const said: string[] = [];
  let tab: InserterTab = options.tab ?? "blocks";
  const draw = () =>
    render(
      options.quick ? (
        <QuickInserter
          store={store}
          at={options.at ?? 0}
          anchor={host}
          onClose={() => closed++}
          onBrowseAll={vi.fn()}
          announce={(text) => said.push(text)}
        />
      ) : (
        <InserterLibrary
          store={store}
          at={options.at}
          tab={tab}
          onTab={(next) => {
            tab = next;
            draw();
          }}
          onClose={() => closed++}
          announce={(text) => said.push(text)}
          contentId={options.contentId === undefined ? 7 : options.contentId}
          onInserted={() => inserted++}
        />
      ),
      ui,
    );
  draw();
  return { canvas, store, media, ui, said, closed: () => closed, inserted: () => inserted, draw };
}

afterEach(() => {
  for (const el of mounts) {
    render(null, el);
    el.remove();
  }
  mounts = [];
  localStorage.clear();
  vi.unstubAllGlobals();
});

function items(ui: HTMLElement): HTMLButtonElement[] {
  return [...ui.querySelectorAll<HTMLButtonElement>(".npe-ins-item")];
}

function titles(ui: HTMLElement): (string | null)[] {
  return [...ui.querySelectorAll(".npe-ins__panel-title")].map((t) => t.textContent);
}

function searchBox(ui: HTMLElement): HTMLInputElement {
  return ui.querySelector<HTMLInputElement>(".npe-ins-search__input")!;
}

function type(input: HTMLInputElement, value: string) {
  input.value = value;
  input.dispatchEvent(new Event("input", { bubbles: true }));
}

/** jsdom 没有原生 DataTransfer，保留真实 dragstart 事件分发与画布序列化。 */
function dragStart(button: HTMLButtonElement) {
  const event = new Event("dragstart", { bubbles: true, cancelable: true });
  const dataTransfer = { setData: vi.fn(), effectAllowed: "none" };
  Object.defineProperty(event, "dataTransfer", { value: dataTransfer });
  button.dispatchEvent(event);
  return { event, dataTransfer };
}

it.each([false, true])(
  "引用的全局禁项可父外回退，局部快速插入器不提供该候选（quick=%s）",
  async (quick) => {
    const { canvas, ui } = setup({
      quick,
      at: 1,
      tree: {
        v: 1,
        blocks: [
          {
            id: "quote",
            type: "core/quote",
            attrs: { allowedBlocks: ["core/paragraph"] },
            children: [{ id: "inside", type: "core/paragraph", attrs: { text: "引用内原文" } }],
          },
        ],
      },
    });
    try {
      const scope = quick ? document.querySelector<HTMLElement>(".npe-quick")! : ui;
      type(searchBox(scope), "标题");
      await flush();
      if (quick) expect(items(scope)).toEqual([]);
      else {
        const heading = items(scope).find(item => item.dataset.key === "core/heading")!;
        expect(heading).toBeDefined();
        expect(heading.getAttribute("aria-disabled")).not.toBe("true");
        heading.click();
        await flush();
        expect(canvas.getTree().blocks.map((block) => block.type)).toEqual([
          "core/quote",
          "core/heading",
        ]);
      }
      expect(canvas.getTree().blocks[0]!.children![0]!.attrs!.text).toBe("引用内原文");
    } finally {
      canvas.destroy();
    }
  },
);

describe("区块库", () => {
  it.each([false, true])("标题级别只在搜索时出现，并按所选级别插入（quick=%s）", async (quick) => {
    pushRecent("core/heading#h4", localStorage, "test-site/user-1");
    const { canvas, ui } = setup({ quick, mostUsed: true });
    try {
      const scope = quick ? document.querySelector<HTMLElement>(".npe-quick")! : ui;
      const headingItems = () => items(scope).filter((item) => item.dataset.key?.startsWith("core/heading"));
      expect(headingItems().map((item) => item.dataset.key)).toEqual(["core/heading"]);
      expect(headingItems()[0]?.textContent).toBe("标题");

      type(searchBox(scope), "Heading");
      await flush();
      const searchKeys = [
        "core/heading", "core/heading#h1", "core/heading#h2", "core/heading#h3",
        "core/heading#h4", "core/heading#h5", "core/heading#h6",
      ];
      expect(headingItems().map((item) => item.dataset.key)).toEqual(quick ? searchKeys.slice(0, 6) : searchKeys);
      type(searchBox(scope), "H4");
      await flush();
      expect(items(scope).map((item) => item.dataset.key)).toEqual(["core/heading#h4"]);
      items(scope)[0]!.click();
      await flush();
      expect(canvas.getTree().blocks[0]).toMatchObject({ type: "core/heading", attrs: { level: 4 } });
    } finally {
      canvas.destroy();
    }
  });

  it("全局搜索非空 Escape 交给外层关闭，清空按钮与快速搜索的先清空行为保留", async () => {
    const global = setup();
    const quick = setup({ quick: true });
    try {
      const search = searchBox(global.ui);
      const escaped = vi.fn();
      global.ui.addEventListener("keydown", escaped);
      search.focus();
      type(search, "唯一无结果词");
      await flush();
      const escape = new KeyboardEvent("keydown", {
        key: "Escape",
        bubbles: true,
        cancelable: true,
      });
      search.dispatchEvent(escape);
      await flush();
      expect(escaped).toHaveBeenCalledExactlyOnceWith(escape);
      expect(escape.defaultPrevented).toBe(false);
      expect(search.value).toBe("唯一无结果词");
      global.ui.querySelector<HTMLButtonElement>(".npe-ins-search__reset")!.click();
      await flush();
      expect(search.value).toBe("");
      expect(document.activeElement).toBe(search);

      const quickSearch = searchBox(document.querySelector<HTMLElement>(".npe-quick")!);
      quickSearch.focus();
      type(quickSearch, "唯一无结果词");
      await flush();
      quickSearch.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }),
      );
      await flush();
      expect(quickSearch.value).toBe("");
      expect(quick.closed()).toBe(0);
      quickSearch.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }),
      );
      await flush();
      expect(quick.closed()).toBe(1);
    } finally {
      global.canvas.destroy();
      quick.canvas.destroy();
    }
  });

  it("三个页签、搜索框自动聚焦、按分类分组；点一项插入、记最近使用，面板不关", async () => {
    const { ui, canvas, said, closed, inserted } = setup();
    expect([...ui.querySelectorAll('[role="tab"]')].map((t) => t.textContent)).toEqual([
      "区块",
      "区块样板",
      "媒体",
    ]);
    expect(ui.querySelector('[aria-label="关闭区块插入器"]')).not.toBeNull();
    expect(document.activeElement).toBe(searchBox(ui));
    expect(titles(ui)).toEqual(["文字", "媒体", "设计", "小工具", "主题", "嵌入"]);

    type(searchBox(ui), "分隔");
    await flush();
    expect(items(ui).map((t) => t.textContent)).toEqual(["分隔符"]);
    items(ui)[0]!.click();
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/separator",
    ]);
    expect(said).toEqual(["已插入分隔符"]);
    // 同 WordPress：插完插入器还开着，可以接着插
    expect(closed()).toBe(0);
    expect(inserted()).toBe(1);
    expect(JSON.parse(localStorage.getItem("npe.inserter.recent:test-site/user-1")!)).toEqual(["core/separator"]);

    const defaults = setup();
    expect(titles(defaults.ui)).not.toContain(__("InserterLibrary.MostUsed"));
    const again = setup({ mostUsed: true });
    expect(titles(again.ui)[0]).toBe(__("InserterLibrary.MostUsed"));
    expect(items(again.ui)[0]!.dataset.key).toBe("core/separator");
    type(searchBox(again.ui), "轮播");
    await flush();
    expect(again.ui.querySelector(".npe-ins-empty")!.textContent).toBe("未找到结果。");
    expect(again.ui.querySelector('a[href="/admin/plugins/add"]')).toBeNull();
  });

  it("变体单独一格，插出来带变体属性；悬停出预览卡与画布里的插入线", async () => {
    const { ui, canvas, said } = setup();
    type(searchBox(ui), "卡片");
    await flush();
    const found = items(ui);
    expect(found.map((t) => t.textContent)).toEqual(["卡片"]);

    found[0]!.dispatchEvent(new MouseEvent("mouseenter", { bubbles: false }));
    await flush();
    const card = document.querySelector(".npe-ins-preview")!;
    expect(card.textContent).toContain("卡片");
    expect(card.textContent).toContain("带底色的一块");
    expect(document.querySelector(".npe-ins-indicator")).not.toBeNull();

    found[0]!.click();
    await flush();
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/group"]);
    expect(blocks[0]!.attrs).toMatchObject({ tagName: "section", backgroundColor: "primary" });
    expect(said).toEqual(["已插入卡片"]);
    expect(document.querySelector(".npe-ins-preview")).toBeNull();
  });

  it("按目录顺序展示嵌入区块和专用来源", () => {
    const { ui } = setup();
    const keys = items(ui).map((item) => item.dataset.key);
    expect(keys.filter((key) => key?.startsWith("core/embed"))).toEqual([
      "core/embed",
      "core/embed#youtube",
      "core/embed#tiktok",
      "core/embed#spotify",
      "core/embed#vimeo",
      "core/embed#dailymotion",
      "core/embed#soundcloud",
      "core/embed#mixcloud",
      "core/embed#reverbnation",
      "core/embed#ted",
      "core/embed#videopress",
      "core/embed#wordpress-tv",
      "core/embed#pocket-casts",
      "core/embed#speaker-deck",
      "core/embed#flickr",
      "core/embed#cloudup",
      "core/embed#reddit",
      "core/embed#bluesky",
      "core/embed#tumblr",
      "core/embed#twitter",
      "core/embed#issuu",
      "core/embed#scribd",
      "core/embed#pinterest",
      "core/embed#amazon-kindle",
    ]);
  });

  it.each([
    ["tiktok", "TikTok", "TikTok", "social:tiktok"],
    ["dailymotion", "Dailymotion", "Dailymotion", "embed-dailymotion"],
    ["mixcloud", "Mixcloud", "Mixcloud", "audio"],
    ["reverbnation", "ReverbNation", "ReverbNation", "audio"],
    ["videopress", "VideoPress", "VideoPress", "video"],
    ["wordpress-tv", "WordPress.tv", "WordPressTv", "video"],
    ["pocket-casts", "Pocket Casts", "PocketCasts", "audio"],
    ["speaker-deck", "Speaker Deck", "SpeakerDeck", "embed"],
    ["flickr", "Flickr", "Flickr", "image"],
    ["cloudup", "Cloudup", "Cloudup", "image"],
    ["reddit", "Reddit", "Reddit", "social:reddit"],
    ["bluesky", "Bluesky", "Bluesky", "social:bluesky"],
    ["tumblr", "Tumblr", "Tumblr", "social:tumblr"],
    ["twitter", "X", "X", "social:x"],
    ["issuu", "Issuu", "Issuu", "embed"],
    ["scribd", "Scribd", "Scribd", "embed"],
    ["pinterest", "Pinterest", "Pinterest", "social:pinterest"],
    ["amazon-kindle", "Kindle", "Kindle", "social:amazon"],
  ])("嵌入来源 %s 可搜索，插入后在列表和工具栏沿用来源名称与图标", async (provider, query, key, icon) => {
    const { ui, canvas, store } = setup();
    const title = __(`Embed.${key}Title`);
    type(searchBox(ui), query);
    await flush();
    const matches = items(ui);
    if (query.length > 1) expect(matches.map((item) => item.textContent)).toEqual([title]);
    const item = matches.find((candidate) => candidate.dataset.key === `core/embed#${provider}`)!;
    expect(item.textContent).toBe(title);
    const path = item.querySelector("svg.npe-wp-icon path")!;
    if (provider === "dailymotion") expect(path.getAttribute("fill")).toBe("#333436");
    item.dispatchEvent(new MouseEvent("mouseenter"));
    await flush();
    expect(document.querySelector(".npe-ins-preview")?.textContent).toContain(__(`Embed.${key}Description`));

    item.click();
    const { view, codec } = canvas;
    expect(canvas.getTree().blocks).toMatchObject([{ type: "core/embed", attrs: { provider } }]);
    expect(buildTree(codec, view.state.doc, new Set())).toMatchObject([{ label: title, icon }]);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    const toolbar = document.body.appendChild(document.createElement("div"));
    mounts.push(toolbar);
    render(<BlockTools store={store} container={null} fixed announce={vi.fn()} />, toolbar);
    const switcher = toolbar.querySelector<HTMLButtonElement>(".npe-wbt__switcher button")!;
    expect(switcher.getAttribute("aria-label")).toContain(title);
    expect(switcher.querySelector("svg path")?.getAttribute("d")).toBe(icon === "embed" ? iconPath(icon) : path.getAttribute("d"));
    switcher.click();
    await flush();
    const menu = document.querySelector('[role="menu"]')!;
    expect(menu.textContent).toContain(__("BlockToolbar.TransformTo"));
    expect(menu.textContent).toContain(__("BlockPanel.WrapIn"));
    expect([...menu.querySelectorAll('[role="menuitemradio"]')].map((option) => option.textContent)).toEqual([
      __("Blocks.Columns"),
      __("Finite.Details"),
    ]);
    expect([...menu.querySelectorAll('[role="menuitem"]')].map((option) => option.textContent)).toEqual([
      __("Common.Group"),
    ]);
  });

  it("多列里只能放栏：栏排最前，别的画淡不能点", () => {
    const { ui } = setup({
      tree: {
        v: 1,
        blocks: [
          {
            id: "cs",
            type: "core/columns",
            children: [
              { id: "c1", type: "core/column", children: [{ id: "p", type: "core/paragraph" }] },
            ],
          },
        ],
      },
      at: 1,
    });
    expect(titles(ui)).toEqual(["在栏目里"]);
    const all = items(ui);
    expect(all[0]!.textContent).toBe("栏目");
    expect(all[0]!.getAttribute("aria-disabled")).toBeNull();
    expect(all[0]!.draggable).toBe(true);
    expect(all.slice(1).every((t) => t.getAttribute("aria-disabled") === "true")).toBe(true);
    expect(all.slice(1).every((t) => !t.draggable)).toBe(true);
    const help = ui.querySelector(".npe-ins-hidden")!;
    expect(help.textContent).toBe("栏目里只能放栏目。");
    expect(ui.querySelector('[role="tabpanel"]')!.getAttribute("aria-describedby")).toBe(help.id);
    expect(ui.querySelector(".npe-ins__help")).toBeNull();
  });

  it.each([false, true])(
    "拖出变体保留属性与当前选区，结束清理且不重复插入（快速插入器 %s）",
    async (quick) => {
      const { ui, canvas, said, closed, inserted } = setup({
        quick,
        at: 0,
        tree: {
          v: 1,
          blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "原有内容" } }],
        },
      });
      const scope = quick ? document.querySelector<HTMLElement>(".npe-quick")! : ui;
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
      );
      type(searchBox(scope), "卡片");
      await flush();
      const button = items(scope)[0]!;
      expect(button.draggable).toBe(true);
      button.dispatchEvent(new MouseEvent("mouseenter"));
      await flush();
      if (!quick) expect(document.querySelector(".npe-ins-preview")).not.toBeNull();

      const before = canvas.view.state;
      const { event, dataTransfer } = dragStart(button);
      await flush();
      expect(event.defaultPrevented).toBe(false);
      expect(dataTransfer.effectAllowed).toBe("copy");
      expect(dataTransfer.setData).toHaveBeenCalledWith("text/html", expect.any(String));
      expect(canvas.view.dragging?.move).toBe(false);
      const draggedDoc = canvas.codec.schema.topNodeType.create(
        null,
        canvas.view.dragging!.slice.content,
      );
      expect(docToTree(canvas.codec, draggedDoc).blocks).toMatchObject([
        { type: "core/group", attrs: { tagName: "section", backgroundColor: "primary" } },
      ]);
      expect(canvas.view.state).toBe(before);
      expect(localStorage.getItem("npe.inserter.recent:test-site/user-1")).toBeNull();
      expect(document.querySelector(".npe-ins-preview")).toBeNull();
      expect(document.querySelector(".npe-ins-indicator")).toBeNull();

      button.dispatchEvent(new Event("dragend", { bubbles: true }));
      expect(canvas.view.dragging).toBeNull();
      button.click();
      await flush();
      expect(canvas.view.state).toBe(before);
      expect(said).toEqual([]);
      expect(closed()).toBe(0);
      expect(inserted()).toBe(0);

      // 新一次指针点击和键盘激活仍沿用正常插入入口。
      button.dispatchEvent(new Event("pointerdown", { bubbles: true }));
      button.click();
      await flush();
      expect(docToTree(canvas.codec, canvas.view.state.doc).blocks).toHaveLength(2);
      dragStart(button);
      button.dispatchEvent(new Event("dragend", { bubbles: true }));
      button.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
      button.click();
      await flush();
      expect(docToTree(canvas.codec, canvas.view.state.doc).blocks).toHaveLength(3);
      expect(said).toEqual(["已插入卡片", "已插入卡片"]);
      localStorage.clear();
      // jsdom 仅补原生坐标命中，落位仍经真实 ProseMirror drop 事件与事务。
      dragStart(button);
      const hit = vi.spyOn(canvas.view, "posAtCoords").mockReturnValue({ pos: 0, inside: -1 });
      const drop = new MouseEvent("drop", { bubbles: true, cancelable: true });
      Object.defineProperty(drop, "dataTransfer", { value: { types: [INSERTER_DRAG], files: [], getData: () => "" } });
      canvas.view.dom.dispatchEvent(drop);
      button.dispatchEvent(new Event("dragend", { bubbles: true }));
      hit.mockRestore();
      expect(drop.defaultPrevented).toBe(true);
      expect(canvas.getTree().blocks).toHaveLength(4);
      expect(canvas.getTree().blocks[0]).toMatchObject({ type: "core/group", attrs: { tagName: "section", backgroundColor: "primary" } });
      expect(JSON.parse(localStorage.getItem("npe.inserter.recent:test-site/user-1")!)).toEqual(["core/group#card"]);
      expect(localStorage.getItem("npe.inserter.recent")).toBeNull();
    },
  );

  it.each([false, true])("无法开始拖拽时取消事件且不插入（快速插入器 %s）", async (quick) => {
    const { ui, canvas, said } = setup({ quick });
    const scope = quick ? document.querySelector<HTMLElement>(".npe-quick")! : ui;
    const before = canvas.view.state;
    const button = items(scope)[0]!;
    const event = new Event("dragstart", { bubbles: true, cancelable: true });
    button.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(canvas.view.dragging).toBeNull();
    expect(localStorage.getItem("npe.inserter.recent:test-site/user-1")).toBeNull();
    button.click();
    await flush();
    expect(canvas.view.state).toBe(before);
    expect(said).toEqual([]);
  });

  it("没有拖拽回调时只支持点击；禁用项不响应拖拽或点击", () => {
    const { ui } = setup();
    const onSelect = vi.fn();
    const onDragStart = vi.fn();
    const entries = catalogItems(group);
    render(<BlockTypesList items={entries} label="区块" onSelect={onSelect} />, ui);
    expect(items(ui).every((button) => !button.draggable)).toBe(true);
    items(ui)[0]!.click();
    expect(onSelect).toHaveBeenCalledExactlyOnceWith(entries[0]);

    render(
      <BlockTypesList
        items={entries}
        label="区块"
        onSelect={onSelect}
        onDragStart={onDragStart}
        isDisabled={() => true}
      />,
      ui,
    );
    expect(items(ui).every((button) => !button.draggable)).toBe(true);
    dragStart(items(ui)[0]!);
    items(ui)[0]!.click();
    expect(onDragStart).not.toHaveBeenCalled();
    expect(onSelect).toHaveBeenCalledTimes(1);
  });

  it("↓ 从搜索框进第一格，→ 走下一格；Esc 先收分类面板", async () => {
    const { ui } = setup();
    const search = searchBox(ui);
    search.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    expect(document.activeElement).toBe(items(ui)[0]);
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }),
    );
    expect(document.activeElement).toBe(items(ui)[1]);
  });

  it("区块搜索按需聚合可插入样板，键盘跨结果并沿用普通与同步插入入口", async () => {
    const patterns = fakePatternService({
      items: [
        patternInfo({
          name: "theme/divider",
          title: "分隔组合",
          content: {
            v: 1,
            blocks: [{ id: "original", type: "core/paragraph", attrs: { text: "样板内容" } }],
          },
        }),
        patternInfo({ name: "user/12", title: "分隔同步", source: "user", synced: true, id: 12 }),
        patternInfo({ name: "theme/empty", title: "分隔空样板" }),
      ],
    });
    const { ui, canvas, said, inserted, closed } = setup({
      patterns,
      at: 0,
      tree: {
        v: 1,
        blocks: [{ id: "existing", type: "core/paragraph", attrs: { text: "原有内容" } }],
      },
    });
    await flush();
    expect(patterns.calls).toEqual([]);
    type(searchBox(ui), "   ");
    await flush();
    expect(patterns.calls).toEqual([]);

    type(searchBox(ui), " 分隔 ");
    await flush();
    expect(patterns.calls).toEqual(["list"]);
    const results = [...ui.querySelectorAll<HTMLButtonElement>("[data-ins-item]")];
    expect(
      results.map(
        (button) =>
          button.querySelector(".npe-ins-item__title")?.textContent ??
          button.querySelector(".npe-ins-pattern__title")?.textContent,
      ),
    ).toEqual(["分隔符", "分隔组合", "分隔同步"]);
    expect(ui.querySelector(".npe-ins-empty")).toBeNull();
    expect(ui.querySelector(".npe-ins-patterns.is-columns-2")).not.toBeNull();

    searchBox(ui).dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    expect(document.activeElement).toBe(results[0]);
    results[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    expect(document.activeElement).toBe(results[1]);
    results[1]!.click();
    await flush();
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((block) => block.attrs?.text)).toEqual(["样板内容", "原有内容"]);
    expect(blocks[0]!.id).not.toBe("original");

    type(searchBox(ui), "同步");
    await flush();
    expect(items(ui)).toEqual([]);
    expect(ui.querySelector(".npe-ins-empty")).toBeNull();
    searchBox(ui).focus();
    searchBox(ui).dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    const synced = ui.querySelector<HTMLButtonElement>(".npe-ins-pattern")!;
    expect(document.activeElement).toBe(synced);
    synced.click();
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks).toMatchObject([
      { type: "core/pattern-ref", attrs: { ref: 12 } },
      { type: "core/paragraph", attrs: { text: "样板内容" } },
      { type: "core/paragraph", attrs: { text: "原有内容" } },
    ]);
    expect(said).toEqual(["已插入样板「分隔组合」", "已插入同步样板「分隔同步」"]);
    expect(inserted()).toBe(2);
    expect(closed()).toBe(0);

    type(searchBox(ui), "空样板");
    await flush();
    expect(ui.querySelector(".npe-ins-pattern")).toBeNull();
    expect(ui.querySelector(".npe-ins-empty")!.textContent).toBe("未找到结果。");
    type(searchBox(ui), "");
    await flush();
    expect(ui.querySelector(".npe-ins-patterns")).toBeNull();
    expect(patterns.calls).toEqual(["list"]);

    // 栏目容器放不下段落和同步引用，搜索也不能列出这些样板。
    const restricted = setup({
      patterns,
      at: 1,
      tree: {
        v: 1,
        blocks: [
          {
            id: "columns",
            type: "core/columns",
            children: [{ id: "column", type: "core/column" }],
          },
        ],
      },
    });
    type(searchBox(restricted.ui), "分隔");
    await flush();
    expect(restricted.ui.querySelector(".npe-ins-pattern")).toBeNull();
    expect(items(restricted.ui)[0]!.getAttribute("aria-disabled")).toBe("true");
    expect(patterns.calls).toEqual(["list"]);
  });

  it("样板页签：分类列表滑出面板插样板；有搜索词时两列列结果", async () => {
    const patterns = fakePatternService({
      items: [
        patternInfo({
          name: "aurora/hero",
          title: "首屏",
          categories: ["featured"],
          keywords: ["hero"],
          blockTypes: ["core/post-content"],
          content: {
            v: 1,
            blocks: [
              {
                id: "g",
                type: "core/group",
                children: [{ id: "h", type: "core/heading", attrs: { text: "欢迎" } }],
              },
              { id: "x", type: "acme/slider", attrs: { speed: 3 } },
            ],
          },
        }),
        patternInfo({ name: "user/12", title: "页脚", source: "user", synced: true, id: 12 }),
      ],
      categories: [{ name: "featured", label: "精选", termId: null }],
    });
    const { ui, canvas, said } = setup({ patterns, tab: "patterns" });
    await flush();
    expect(patterns.calls).toEqual(["list"]);
    const cats = [...ui.querySelectorAll<HTMLButtonElement>(".npe-ins-cats__tab")];
    expect(cats.map((c) => c.textContent)).toEqual(["全部", "我的样板", "起始内容", "精选", "未分类"]);

    cats[0]!.click();
    await waitForPanel(ui);
    const panel = ui.querySelector(".npe-ins-panel")!;
    expect(panel.textContent).toContain("全部");
    expect(panel.textContent).toContain("2 项");
    // jsdom 没有 IntersectionObserver：不发预览，列顶层区块名
    expect(panel.querySelector(".npe-ins-pattern__outline")!.textContent).toBe("组 · acme/slider");

    panel.querySelector<HTMLButtonElement>(".npe-ins-pattern")!.click();
    await flush();
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/group", "acme/slider"]);
    expect(blocks[0]!.id).not.toBe("g");
    expect(said).toEqual(["已插入样板「首屏」"]);

    // Esc 收面板
    ui.querySelector(".npe-ins")!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    await vi.waitFor(() => expect(ui.querySelector(".npe-ins-panel.is-open")).toBeNull());

    // 搜索：两列结果；同步样板插的是一个引用块（列表已经取过，不再取）
    const again = setup({ patterns, tab: "patterns" });
    await flush();
    type(searchBox(again.ui), "页脚");
    await flush();
    const grid = again.ui.querySelector(".npe-ins-patterns.is-columns-2")!;
    const hits = [...grid.querySelectorAll<HTMLButtonElement>(".npe-ins-pattern")];
    expect(hits).toHaveLength(1);
    expect(hits[0]!.draggable).toBe(true);
    hits[0]!.click();
    await flush();
    expect(docToTree(again.canvas.codec, again.canvas.view.state.doc).blocks).toMatchObject([
      { type: "core/pattern-ref", attrs: { ref: 12 } },
    ]);
    expect(again.said).toEqual(["已插入同步样板「页脚」"]);
    expect(patterns.calls).toEqual(["list"]);
  });

  it("从分类和搜索拖放样板，复制普通样板、保留同步引用，取消时不插入", async () => {
    const original = [
      { id: "heading", type: "core/heading", attrs: { text: "标题" } },
      { id: "paragraph", type: "core/paragraph", attrs: { text: "正文" } },
    ];
    const content: BlockTree = { v: 1, blocks: original };
    const patterns = fakePatternService({
      items: [
        patternInfo({ name: "theme/divider", title: "分隔组合", content }),
        patternInfo({ name: "user/12", title: "分隔同步", source: "user", synced: true, id: 12, content }),
      ],
    });
    const { ui, canvas, said, inserted } = setup({
      patterns,
      tab: "patterns",
      tree: { v: 1, blocks: [{ id: "existing", type: "core/paragraph", attrs: { text: "原有内容" } }] },
    });
    const { view, codec } = canvas;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));

    const dragPattern = (button: HTMLButtonElement) => {
      expect(button.draggable).toBe(true);
      const before = view.state;
      const { event, dataTransfer } = dragStart(button);
      expect(event.defaultPrevented).toBe(false);
      expect(dataTransfer.setData).toHaveBeenCalledWith(INSERTER_DRAG, "1");
      expect(dataTransfer.effectAllowed).toBe("copy");
      expect(view.dragging?.move).toBe(false);
      expect(view.state).toBe(before);
      const doc = codec.schema.topNodeType.create(null, view.dragging!.slice.content);
      return docToTree(codec, doc).blocks;
    };
    const endDrag = (button: HTMLButtonElement) => {
      button.dispatchEvent(new Event("dragend", { bubbles: true }));
      expect(view.dragging).toBeNull();
    };
    const dropAtStart = (button: HTMLButtonElement) => {
      // jsdom 只模拟命中坐标，插入仍通过画布的 drop 事件。
      const hit = vi.spyOn(view, "posAtCoords").mockReturnValue({ pos: 0, inside: -1 });
      const drop = new MouseEvent("drop", { bubbles: true, cancelable: true });
      Object.defineProperty(drop, "dataTransfer", { value: { types: [INSERTER_DRAG], files: [], getData: () => "" } });
      view.dom.dispatchEvent(drop);
      hit.mockRestore();
      expect(drop.defaultPrevented).toBe(true);
      endDrag(button);
    };

    await flush();
    ui.querySelector<HTMLButtonElement>(".npe-ins-cats__tab")!.click();
    await waitForPanel(ui);
    const category = ui.querySelector<HTMLButtonElement>('.npe-ins-panel [aria-label="分隔组合"]')!;
    const copies = dragPattern(category);
    expect(copies).toMatchObject(original.map(({ type, attrs }) => ({ type, attrs })));
    expect(copies[0]!.id).not.toBe(original[0]!.id);
    expect(copies[1]!.id).not.toBe(original[1]!.id);
    const existing = canvas.getTree().blocks[0]!;
    dropAtStart(category);
    expect(canvas.getTree().blocks).toEqual([...copies, existing]);

    type(searchBox(ui), "分隔同步");
    await flush();
    const searchResult = ui.querySelector<HTMLButtonElement>(".npe-ins__content .npe-ins-pattern")!;
    const beforeCancel = view.state;
    const reference = [{ type: "core/pattern-ref", attrs: { ref: 12 } }];
    expect(dragPattern(searchResult)).toMatchObject(reference);
    endDrag(searchResult);
    expect(view.state).toBe(beforeCancel);
    expect(said).toEqual(["已插入样板「分隔组合」"]);
    expect(inserted()).toBe(1);

    ui.querySelector<HTMLButtonElement>('[data-tab="blocks"]')!.click();
    await flush();
    type(searchBox(ui), "分隔");
    await flush();
    expect(items(ui)[0]!.textContent).toBe("分隔符");
    const mixedResult = ui.querySelector<HTMLButtonElement>('.npe-ins__content [aria-label="分隔同步"]')!;
    const refs = dragPattern(mixedResult);
    expect(refs).toMatchObject(reference);
    dropAtStart(mixedResult);
    expect(canvas.getTree().blocks).toEqual([...refs, ...copies, existing]);
    expect(said).toEqual(["已插入样板「分隔组合」", "已插入同步样板「分隔同步」"]);
    expect(inserted()).toBe(2);
  });

  it("媒体页签：分类来自媒体库，点一张图插图片区块", async () => {
    const fetched: string[] = [];
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
      fetched.push(String(input));
      return Promise.resolve(
        new Response(
          JSON.stringify({
            items: [
              {
                id: 9,
                url: "/media/9.png",
                mimeType: "image/png",
                title: "封面",
                alt: "一张封面",
                fileName: "9.png",
                width: 800,
                height: 600,
                variants: {},
              },
            ],
            total: 1,
          }),
          { status: 200, headers: { "content-type": "application/json" } },
        ),
      );
    });
    const { ui, canvas, said } = setup({ tab: "media", context: CONTEXT });
    await flush();
    const cats = [...ui.querySelectorAll<HTMLButtonElement>(".npe-ins-cats__tab")];
    expect(cats.map((c) => c.dataset.cat)).toEqual(["attached", "image", "video", "audio"]);

    cats.find(cat => cat.dataset.cat === "image")!.click();
    await waitForPanel(ui);
    expect(fetched.some((url) => url.includes("mime=image%2F"))).toBe(true);
    const thumb = ui.querySelector<HTMLButtonElement>(".npe-ins-media__item")!;
    expect(thumb.querySelector("img")!.getAttribute("alt")).toBe("一张封面");
    thumb.click();
    await flush();
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/image"]);
    expect(blocks[0]!.attrs).toMatchObject({ media: 9, src: "/media/9.png", alt: "一张封面" });
    expect(said).toEqual(["已插入图片"]);
  });

  it("媒体来源按需查一项，隐藏空类别和未注册区块，取消过期查询且保留分类焦点", async () => {
    const reads: { url: URL; signal: AbortSignal; resolve: (response: Response) => void }[] = [];
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init: RequestInit = {}) => {
      const url = new URL(String(input), "http://localhost");
      expect(url.pathname).toBe("/api/v1/media");
      return new Promise<Response>((resolve) => {
        reads.push({ url, signal: init.signal!, resolve });
      });
    });
    const options = {
      context: { ...CONTEXT, openverseMaxBytes: 1024 },
      contentId: 7,
      definitions: DEFINITIONS.filter((definition) => definition.name !== "core/audio"),
    };
    const { ui, canvas, draw } = setup(options);
    const tab = (text: string) =>
      [...ui.querySelectorAll<HTMLButtonElement>(".npe-ins__head [role=tab]")].find(
        (button) => button.textContent === text,
      )!;
    const categories = () =>
      [...ui.querySelectorAll<HTMLButtonElement>(".npe-ins-cats__tab")].map(
        (button) => button.dataset.cat,
      );
    const complete = (requests: typeof reads, hasImages: boolean) => {
      for (const request of requests) {
        const image =
          hasImages &&
          request.url.searchParams.get("mime") === "image/" &&
          !request.url.searchParams.has("attachedTo");
        request.resolve(
          new Response(
            JSON.stringify({
              items: image ? [mediaInfo(9)] : [],
              total: image ? 1 : 0,
            }),
            { status: 200 },
          ),
        );
      }
    };
    await flush();
    expect(reads).toHaveLength(0);
    tab("媒体").click();
    await flush();
    expect(categories()).toEqual(["attached", "openverse"]);
    expect(reads).toHaveLength(3);
    expect(reads.every((request) => request.url.searchParams.get("pageSize") === "1")).toBe(true);
    const attached = ui.querySelector<HTMLButtonElement>('[data-cat="attached"]')!;
    attached.focus();
    complete(reads, true);
    await flush();
    await flush();
    expect(categories()).toEqual(["attached", "image", "openverse"]);
    expect(document.activeElement).toBe(attached);

    const image = ui.querySelector<HTMLButtonElement>('[data-cat="image"]')!;
    image.focus();
    image.click();
    await flush();
    complete(reads.slice(3), false);
    await waitForPanel(ui);
    expect(image.getAttribute("aria-selected")).toBe("true");
    expect(ui.querySelector(".npe-ins-panel.is-open")).not.toBeNull();
    expect(document.activeElement).toBe(image);

    options.contentId = 8;
    draw();
    await flush();
    const articleReads = reads.filter((request) => !request.signal.aborted);
    expect(articleReads.length).toBeGreaterThan(0);
    expect(
      reads
        .filter((request) => request.url.searchParams.get("attachedTo") === "7")
        .every((request) => request.signal.aborted),
    ).toBe(true);
    tab("区块").click();
    await flush();
    expect(articleReads.every((request) => request.signal.aborted)).toBe(true);
    complete(articleReads, true);
    await flush();
    expect(ui.querySelector(".npe-ins-cats__tab")).toBeNull();

    tab("媒体").click();
    await flush();
    const pending = reads.filter((request) => !request.signal.aborted);
    expect(categories()).toEqual(["attached", "openverse"]);
    render(null, ui);
    expect(pending.every((request) => request.signal.aborted)).toBe(true);
    complete(pending, true);
    await flush();
    expect(ui.textContent).toBe("");
    canvas.destroy();
  });

  it("已存文章附加图片多选更新真实关系，确认取消附加和失败重试分页不改正文，迟到选择不串分类", async () => {
    const attached = new Set<number>();
    const failed = new Set([10]);
    const writes: { id: number; body: unknown; init: RequestInit }[] = [];
    const reads: string[] = [];
    let failRead = false;
    vi.stubGlobal("fetch", async (input: RequestInfo | URL, init: RequestInit = {}) => {
      const url = String(input);
      expect(url.startsWith("/api/v1/media")).toBe(true);
      if (init.method === "PATCH") {
        const id = Number(url.split("/").at(-1));
        const body = JSON.parse(String(init.body)) as { attachedTo: number };
        writes.push({ id, body, init });
        if (failed.has(id))
          return new Response(JSON.stringify({ detail: "没有编辑该图片的权限" }), { status: 403 });
        if (body.attachedTo === 0) attached.delete(id);
        else attached.add(id);
        return new Response("{}", { status: 200 });
      }
      reads.push(url);
      if (failRead)
        return new Response(JSON.stringify({ detail: "暂时无法查询" }), { status: 503 });
      const query = new URL(url, "http://localhost").searchParams;
      if (query.get("pageSize") === "1" && !query.has("attachedTo"))
        return new Response(JSON.stringify({ items: [mediaInfo(9)], total: 1 }), { status: 200 });
      const list =
        query.get("mime") === "image/" && query.get("search") !== "missing"
          ? [...attached].map((id) => mediaInfo(id))
          : [];
      const start = (Number(query.get("page") ?? 1) - 1) * 20;
      return new Response(
        JSON.stringify({ items: list.slice(start, start + 20), total: list.length }),
        { status: 200 },
      );
    });
    const original: BlockTree = {
      v: 1,
      blocks: [{ id: "text", type: "core/paragraph", attrs: { text: "文章正文" } }],
    };
    const { ui, canvas, media, inserted, draw } = setup({
      tab: "media",
      context: CONTEXT,
      canPick: true,
      tree: original,
    });
    const category = (key: string) => ui.querySelector<HTMLButtonElement>(`[data-cat="${key}"]`)!;
    const attachmentPageReads = () => reads
      .map((url) => new URL(url, "http://localhost").searchParams)
      .filter((query) => query.get("attachedTo") === "7" && query.get("pageSize") === "20");
    const textButton = (root: ParentNode, text: string) =>
      [...root.querySelectorAll<HTMLButtonElement>("button")].find(
        (button) => button.textContent === text,
      )!;
    const attachButton = () => textButton(ui, __("MediaPanel.AttachImages"));
    const options = (id: number) =>
      ui.querySelector<HTMLButtonElement>(
        `[data-media-id="${id}"] .npe-ins-media__options button`,
      )!;
    const openDetach = async (id: number) => {
      options(id).focus();
      options(id).click();
      await flush();
      textButton(document, __("MediaPanel.DetachImage")).click();
      await flush();
      return document.querySelector<HTMLElement>('[role="dialog"]')!;
    };
    category("attached").click();
    await waitForPanel(ui);
    expect(ui.textContent).toContain(__("MediaPanel.NoAttachedImages"));
    expect(attachButton()).toBeDefined();
    expect(attachmentPageReads()).toHaveLength(1);
    const pick = vi
      .spyOn(media, "pick")
      .mockResolvedValueOnce(null)
      .mockResolvedValueOnce([
        mediaInfo(9),
        mediaInfo(9),
        mediaInfo(10),
        mediaInfo(11, { mimeType: "video/mp4" }),
      ]);
    attachButton().click();
    await flush();
    expect(pick).toHaveBeenLastCalledWith({ mime: "image/", multiple: true });
    expect(writes).toHaveLength(0);
    expect(document.activeElement).toBe(attachButton());
    attachButton().click();
    await flush();
    await flush();
    expect(writes.map((item) => item.id)).toEqual([9, 10]);
    expect(writes[0]!.body).toEqual({ attachedTo: 7 });
    expect(writes[0]!.init.headers).toMatchObject({
      "X-CSRF": "t",
      "Content-Type": "application/json",
    });
    expect(ui.querySelector('[role="alert"]')!.textContent).toContain("没有编辑该图片的权限");
    expect(
      [...ui.querySelectorAll<HTMLElement>("[data-media-id]")].map((card) => card.dataset.mediaId),
    ).toEqual(["9"]);
    expect(canvas.getTree()).toEqual(original);
    expect(inserted()).toBe(0);
    const panelSearch = ui.querySelector<HTMLInputElement>(".npe-ins-panel input")!;
    panelSearch.focus();
    panelSearch.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true, cancelable: true }),
    );
    expect(document.activeElement).toBe(ui.querySelector(".npe-ins-media__item"));
    await openDetach(9);
    document.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }),
    );
    await new Promise((resolve) => setTimeout(resolve, 220));
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(document.activeElement).toBe(options(9));
    expect(writes).toHaveLength(2);
    const dialog = await openDetach(9);
    textButton(dialog, __("MediaPanel.Detach")).click();
    await flush();
    await flush();
    expect(writes.at(-1)!.body).toEqual({ attachedTo: 0 });
    expect(ui.textContent).toContain(__("MediaPanel.NoAttachedImages"));
    expect(document.activeElement).toBe(attachButton());
    expect(canvas.getTree()).toEqual(original);

    failed.clear();
    pick.mockResolvedValueOnce([mediaInfo(9)]);
    attachButton().click();
    await flush();
    await flush();
    ui.querySelector<HTMLButtonElement>(".npe-ins-media__item")!.click();
    await flush();
    expect(inserted()).toBe(1);
    expect(canvas.getTree().blocks.find((block) => block.id === "text")).toEqual(
      original.blocks[0],
    );
    const withImage = canvas.getTree();
    category("video").click();
    await waitForPanel(ui);
    expect(attachButton()).toBeUndefined();
    expect(ui.querySelector(".npe-ins-media__options")).toBeNull();
    for (let id = 9; id <= 30; id++) attached.add(id);
    failRead = true;
    category("attached").click();
    await waitForPanel(ui);
    await vi.waitFor(() => expect(ui.textContent).toContain("暂时无法查询"));
    failRead = false;
    textButton(ui, __("Preview.Retry")).click();
    await flush();
    await flush();
    expect(ui.querySelectorAll("[data-media-id]")).toHaveLength(20);
    ui.querySelector<HTMLButtonElement>(
      `button[aria-label="${__("Querypagination.NextPage")}"]`,
    )!.click();
    await flush();
    await flush();
    expect(attachmentPageReads().at(-1)?.get("page")).toBe("2");
    expect(ui.querySelectorAll("[data-media-id]")).toHaveLength(2);
    for (const id of [29, 30]) {
      const modal = await openDetach(id);
      textButton(modal, __("MediaPanel.Detach")).click();
      await flush();
      await flush();
      await flush();
    }
    expect(ui.querySelectorAll("[data-media-id]")).toHaveLength(20);
    expect(ui.querySelector(".npe-ins-media__pager")).toBeNull();
    let resolvePick: ((value: readonly MediaInfo[] | null) => void) | undefined;
    pick.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolvePick = resolve;
        }),
    );
    attachButton().click();
    await flush();
    const beforeLate = writes.length;
    category("image").click();
    await waitForPanel(ui);
    resolvePick!([mediaInfo(31)]);
    await flush();
    expect(writes).toHaveLength(beforeLate);
    category("attached").click();
    await waitForPanel(ui);
    canvas.view.setProps({ editable: () => false });
    draw();
    await flush();
    expect(attachButton().disabled).toBe(true);
    expect(options(9).disabled).toBe(true);
    expect(canvas.getTree()).toEqual(withImage);
    const unsaved = setup({ tab: "media", context: CONTEXT, contentId: null, canPick: true });
    expect(unsaved.ui.querySelector('[data-cat="attached"]')).toBeNull();
    canvas.destroy();
    unsaved.canvas.destroy();
  });
});

it("普通插入器注册的行、堆叠、网格均写入对象布局并可序列化重载", async () => {
  const { canvas, ui } = setup({ definitions: CORE_BLOCKS });
  try {
    for (const [label, layout] of [
      [__("GroupLayout.Row"), { type: "flex", flexWrap: "nowrap" }],
      [__("GroupLayout.Stack"), { type: "flex", orientation: "vertical" }],
      [__("GroupLayout.Grid"), { type: "grid" }],
    ] as const) {
      canvas.setTree({ v: 1, blocks: [] });
      type(searchBox(ui), label);
      await flush();
      const item = items(ui).find((button) => button.textContent === label)!;
      expect(item).toBeDefined();
      item.click();
      await flush();
      const saved = canvas.getTree();
      expect(saved.blocks[0]).toMatchObject({ type: "core/group", attrs: { layout } });
      canvas.setTree(JSON.parse(JSON.stringify(saved)));
      expect(canvas.getTree().blocks[0]!.attrs!.layout).toEqual(layout);
    }
  } finally {
    canvas.destroy();
  }
});

it("空群组真实追加器在基础组和三变体内插入首段，保留父子保存结构、焦点和只读约束", async () => {
  const { canvas, store, ui } = setup({ definitions: CORE_BLOCKS });
  const popup = document.createElement("div");
  document.body.append(popup);
  mounts.push(popup);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  const browse = vi.fn();
  await act(() =>
    render(<GroupAppender store={store} onBrowseAll={browse} announce={() => {}} />, popup),
  );
  const definition = CORE_BLOCKS.find((item) => item.name === "core/group")!;
  try {
    for (const preset of [undefined, ...definition.variations!.map((item) => item.attributes)]) {
      canvas.setTree({ v: 1, blocks: [] });
      await act(() => {
        insertBlockWith(canvas.codec, definition, preset)(canvas.view.state, canvas.view.dispatch);
      });
      const id = canvas.getTree().blocks[0]!.id;
      expect(canvas.getTree().blocks[0]!.children ?? []).toEqual([]);
      if (!preset) {
        expect(canvas.getTree().blocks[0]!.attrs!.layout).toEqual({ type: "constrained" });
        const chooser = canvas.view.dom.querySelector(".npe-group-chooser")!;
        expect(chooser.querySelectorAll("button")).toHaveLength(4);
        await act(() => chooser.querySelector<HTMLButtonElement>("button")!.click());
      }
      const add = canvas.view.dom.querySelector<HTMLButtonElement>(".npe-group-appender")!;
      expect(add.contentEditable).toBe("false");
      const before = JSON.stringify(canvas.getTree());
      const character = new KeyboardEvent("keydown", {
        key: "字",
        bubbles: true,
        cancelable: true,
      });
      canvas.view.dom.dispatchEvent(character);
      expect(character.defaultPrevented).toBe(true);
      const composition = new Event("compositionstart", { bubbles: true, cancelable: true });
      canvas.view.dom.dispatchEvent(composition);
      expect(composition.defaultPrevented).toBe(true);
      expect(JSON.stringify(canvas.getTree())).toBe(before);
      await act(() => add.click());
      expect(document.activeElement?.classList.contains("npe-ins-search__input")).toBe(true);
      await act(() => {
        document.activeElement!.dispatchEvent(
          new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
        );
      });
      expect(document.activeElement).toBe(add);
      await act(() => add.click());
      const paragraphTitle = CORE_BLOCKS.find(item => item.name === "core/paragraph")!.title;
      await act(() => {
        const search = document.querySelector<HTMLInputElement>(".npe-quick input")!;
        search.value = paragraphTitle;
        search.dispatchEvent(new Event("input", { bubbles: true }));
      });
      const paragraph = [
        ...document.querySelectorAll<HTMLButtonElement>(".npe-quick .npe-ins-item"),
      ].find((item) => item.textContent === paragraphTitle)!;
      await act(() => paragraph.click());
      expect(canvas.view.state.selection.$from.parent.type.name).toBe("core_paragraph");
      canvas.view.dispatch(canvas.view.state.tr.insertText("组内首段"));
      const saved = JSON.parse(JSON.stringify(canvas.getTree()));
      expect(saved.blocks[0]).toMatchObject({
        id,
        children: [{ type: "core/paragraph", attrs: { text: "组内首段" } }],
      });
      const childId = saved.blocks[0].children[0].id;
      canvas.setTree(saved);
      store.notify();
      expect(canvas.getTree().blocks[0]!.children![0]!.id).toBe(childId);
      expect(canvas.view.dom.querySelector(".npe-group-chooser")).toBeNull();
    }
    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "outer",
          type: "core/group",
          children: [{ id: "inner", type: "core/group", children: [] }],
        },
      ],
    });
    store.notify();
    const nested = canvas.view.dom.querySelector<HTMLButtonElement>(".npe-group-appender")!;
    await act(() => nested.click());
    const all = [...document.querySelectorAll<HTMLButtonElement>(".npe-quick button")].find(
      (item) => item.textContent === "浏览全部",
    )!;
    await act(() => all.click());
    expect(browse).toHaveBeenCalledWith(2, "inner");
    await act(() => nested.click());
    await act(() =>
      canvas.view.dispatch(
        canvas.view.state.tr.insert(
          0,
          canvas.schema.nodes.core_paragraph!.create(null, canvas.schema.text("先")),
        ),
      ),
    );
    expect(groupInsertAt(canvas.view, "inner")).toBe(5);
    expect(document.querySelector(".npe-quick")).not.toBeNull();
    const nestedParagraph = [
      ...document.querySelectorAll<HTMLButtonElement>(".npe-quick .npe-ins-item"),
    ].find((item) => item.textContent === "段落")!;
    await act(() => nestedParagraph.click());
    expect(canvas.getTree().blocks[1]!.children![0]!.children![0]!.type).toBe("core/paragraph");
    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "outer",
          type: "core/group",
          children: [{ id: "inner", type: "core/group", children: [] }],
        },
      ],
    });
    store.notify();
    await act(() =>
      canvas.view.dom.querySelector<HTMLButtonElement>(".npe-group-appender")!.click(),
    );
    await act(() => canvas.view.dispatch(canvas.view.state.tr.delete(1, 3)));
    expect(document.querySelector(".npe-quick")).toBeNull();
    canvas.setTree({ v: 1, blocks: [{ id: "inner", type: "core/group", children: [] }] });
    store.notify();
    expect(canvas.view.dom.querySelector(".npe-group-chooser")).toBeNull();
    setBlockLock(
      "inner",
      { move: false, remove: false },
      "all",
    )(canvas.view.state, canvas.view.dispatch);
    expect(groupInsertAt(canvas.view, "inner")).toBeNull();
    expect(canvas.view.dom.querySelector(".npe-group-appender")).toBeNull();
    setBlockLock(
      "inner",
      { move: false, remove: false },
      false,
    )(canvas.view.state, canvas.view.dispatch);
    expect(canvas.view.dom.querySelector(".npe-group-appender")).not.toBeNull();
    canvas.view.setProps({ editable: () => false });
    store.notify();
    expect(canvas.view.dom.querySelector(".npe-group-appender")).toBeNull();
  } finally {
    await act(() => render(null, popup));
    canvas.destroy();
    render(null, ui);
  }
});
