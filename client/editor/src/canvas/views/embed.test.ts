import { EditorState } from "prosemirror-state";
import type { Node } from "prosemirror-model";
import { EditorView } from "prosemirror-view";
import { history, undo } from "prosemirror-history";
import { afterEach, describe, expect, it, vi } from "vitest";
import { BINDINGS_ATTR, NAME_ATTR, VISIBILITY_ATTR, EXTRA_ATTRS } from "../../schema/schema";
import type { EmbedInfo, MediaService } from "../../media/service";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { buildSchema } from "../../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../../serialize/json";
import { EmbedView } from "./embed";
import { EMBED_EDIT_EVENT, createNodeViews } from "./index";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const BILI = "https://www.bilibili.com/video/BV1xx411c7mD";

const EMBEDS: ReadonlyMap<string, EmbedInfo> = new Map([
  [
    BILI,
    {
      provider: "bilibili",
      title: "一个片子",
      url: BILI,
      html: `<iframe src="https://player.bilibili.com/player.html?bvid=BV1xx411c7mD"></iframe>`,
    },
  ],
]);

interface Fake {
  readonly media: MediaService;
  readonly said: string[];
  readonly events: EventTarget;
  /** 解析时抛错（装网络不通）。 */
  throws: boolean;
}

function fakeMedia(): Fake {
  const fake: Fake = {
    said: [],
    events: new EventTarget(),
    throws: false,
    media: {
      canPick: true,
      canUpload: true,
      get: () => Promise.resolve(null),
      upload: () => Promise.reject(new Error("不支持")),
      resolveEmbed: (url: string) =>
        fake.throws
          ? Promise.reject(new Error("网络不通"))
          : Promise.resolve(EMBEDS.get(url.trim()) ?? null),
      pick: () => Promise.resolve(null),
    },
  };
  return fake;
}

const views: EditorView[] = [];

function open(attrs: Record<string, unknown>, fake: Fake): { view: EditorView; dom: HTMLElement } {
  const doc = treeToDoc(codec, { v: 1, blocks: [{ id: "e1", type: "core/embed", attrs }] });
  return openDoc(doc, fake);
}

function openDoc(doc: Node, fake: Fake): { view: EditorView; dom: HTMLElement } {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const view = new EditorView(element, {
    state: EditorState.create({ doc, plugins: [history()] }),
    nodeViews: createNodeViews({
      media: fake.media,
      announce: (text) => fake.said.push(text),
      events: fake.events,
    }),
  });
  views.push(view);
  const dom = element.querySelector(".npe-embed");
  if (!(dom instanceof HTMLElement)) throw new Error("没有嵌入节点视图");
  return { view, dom };
}

async function flush(times = 4): Promise<void> {
  for (let i = 0; i < times; i++) await Promise.resolve();
}

function attrs(view: EditorView): Record<string, unknown> {
  return docToTree(codec, view.state.doc).blocks[0]?.attrs ?? {};
}

function input(dom: HTMLElement): HTMLInputElement {
  const node = dom.querySelector<HTMLInputElement>("input.np-input");
  if (!node) throw new Error("没有地址输入框");
  return node;
}

function press(node: HTMLInputElement, key: string): void {
  node.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true }));
}

function type(dom: HTMLElement, value: string): HTMLInputElement {
  const node = input(dom);
  node.value = value;
  node.dispatchEvent(new Event("input"));
  return node;
}

function clickButton(dom: HTMLElement, label: string): void {
  const node = [...dom.querySelectorAll<HTMLButtonElement>("button")].find(
    (b) => b.textContent === label,
  );
  if (!node) throw new Error(`没有「${label}」按钮`);
  node.click();
}

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
});

describe("嵌入节点视图", () => {
  it("空态：标签、说明、地址表单和真实帮助链接与参考站一致", () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "", provider: "" }, fake);
    expect(dom.dataset.state).toBe("empty");
    const box = input(dom);
    expect(box.placeholder).toBe("键入要在此嵌入的 URL…");
    expect(box.getAttribute("aria-label")).toBe("嵌入URL");
    expect(dom.querySelector(".npe-embed__description")?.textContent).toBe(
      "粘贴至您希望显示的站点内容的链接。",
    );
    const help = dom.querySelector<HTMLAnchorElement>(".npe-embed__help")!;
    expect(help.href).toBe("https://wordpress.org/documentation/article/embeds/");
    expect(help.target).toBe("_blank");
    expect(help.rel).toBe("noopener");
    expect([...dom.querySelectorAll("button")].map((b) => b.textContent)).toEqual(["嵌入"]);
  });

  it("填地址点嵌入：url 与 provider 写进属性，出预览", async () => {
    const fake = fakeMedia();
    const { view, dom } = open({ url: "", provider: "" }, fake);
    type(dom, BILI);
    clickButton(dom, "嵌入");
    await flush();
    expect(attrs(view).url).toBe(BILI);
    expect(attrs(view).provider).toBe("bilibili");
    expect(dom.dataset.state).toBe("ready");
    expect(dom.dataset.provider).toBe("bilibili");
    expect(dom.querySelector(".npe-embed__provider")?.textContent).toBe("哔哩哔哩");
    expect(dom.querySelector(".npe-embed__title")?.textContent).toBe("一个片子");
    expect(dom.querySelector(".npe-embed__url")?.textContent).toBe(BILI);
    expect(dom.querySelector(".npe-embed__frame iframe")).not.toBeNull();
    expect(fake.said).toContain("已嵌入 哔哩哔哩");
  });

  it("回车也能嵌入", async () => {
    const fake = fakeMedia();
    const { view, dom } = open({ url: "", provider: "" }, fake);
    press(type(dom, BILI), "Enter");
    await flush();
    expect(attrs(view).url).toBe(BILI);
  });

  it("不支持的地址：输入框下出错误，表单不关", async () => {
    const fake = fakeMedia();
    const { view, dom } = open({ url: "", provider: "" }, fake);
    const box = type(dom, "https://example.com/x");
    clickButton(dom, "嵌入");
    await flush();
    expect(attrs(view).url ?? "").toBe("");
    expect(dom.dataset.state).toBe("unsupported");
    const error = dom.querySelector(".np-field-error");
    expect(error?.textContent).toBe("抱歉，此内容不能被嵌入。");
    expect(box.getAttribute("aria-invalid")).toBe("true");
    expect(box.getAttribute("aria-describedby")).toContain(
      dom.querySelector(".npe-embed__error")?.id ?? "",
    );
    expect(box.value).toBe("https://example.com/x");
  });

  it("空地址点嵌入：提示先填一个", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "", provider: "" }, fake);
    clickButton(dom, "嵌入");
    await flush();
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("先填一个地址");
  });

  it("解析抛错：提示稍后再试", async () => {
    const fake = fakeMedia();
    fake.throws = true;
    const { dom } = open({ url: "", provider: "" }, fake);
    type(dom, BILI);
    clickButton(dom, "嵌入");
    await flush();
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("抱歉，此内容不能被嵌入。");
  });

  it("已有地址：先「正在加载预览…」，解析回来换成 iframe", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    expect(dom.dataset.state).toBe("loading");
    expect(dom.querySelector(".npe-embed__loading")?.textContent).toBe("正在加载预览…");
    await flush();
    expect(dom.dataset.state).toBe("ready");
    expect(dom.querySelector(".npe-embed__frame iframe")).not.toBeNull();
  });

  it("地址不再支持：保留原地址表单、重试与转换为链接", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "https://example.com/old", provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("unsupported");
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("抱歉，此内容不能被嵌入。");
    expect([...dom.querySelectorAll("button")].map((b) => b.textContent)).toEqual([
      "嵌入",
      "重试",
      "转换为链接",
    ]);
    expect(input(dom).value).toBe("https://example.com/old");
  });

  it("解析出错（网络）：提示加载不出来", async () => {
    const fake = fakeMedia();
    fake.throws = true;
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("error");
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("抱歉，此内容不能被嵌入。");
  });

  it("失败后重试重新请求解析；转换使用当前输入并可撤销，保留身份和元数据", async () => {
    const fake = fakeMedia();
    const resolver = vi.spyOn(fake.media, "resolveEmbed");
    const { view, dom } = open({ url: "https://example.com/watch" }, fake);
    await flush();
    clickButton(dom, "重试");
    await flush();
    expect(resolver).toHaveBeenCalledTimes(2);
    const metadata = {
      [NAME_ATTR]: "我的嵌入",
      [VISIBILITY_ATTR]: { hidden: true },
      [EXTRA_ATTRS]: { future: "保留" },
      lock: { move: true, remove: false },
    };
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        ...metadata,
      }),
    );
    type(dom, "https://example.com/new?a=1&b=2");
    clickButton(dom, "嵌入");
    await flush();
    clickButton(dom, "转换为链接");
    const paragraph = view.state.doc.firstChild!;
    expect(paragraph.type.name).toBe("core_paragraph");
    expect(paragraph.attrs).toMatchObject({ id: "e1", ...metadata });
    expect(paragraph.textContent).toBe("https://example.com/new?a=1&b=2");
    expect(paragraph.firstChild!.marks[0]?.attrs.href).toBe(paragraph.textContent);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.firstChild!.type.name).toBe("core_embed");
  });

  it("锁定、绑定和危险地址不能通过失败面板改写正文", async () => {
    const fake = fakeMedia();
    const resolver = vi.spyOn(fake.media, "resolveEmbed");
    const { view, dom } = open({ url: "https://example.com/watch", lock: { remove: true } }, fake);
    await flush();
    const convert = () =>
      [...dom.querySelectorAll<HTMLButtonElement>("button")].find(
        (b) => b.textContent === "转换为链接",
      )!;
    expect(convert().disabled).toBe(true);
    convert().click();
    expect(view.state.doc.firstChild!.type.name).toBe("core_embed");
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        lock: null,
        [BINDINGS_ATTR]: { url: { source: "test", args: {} } },
      }),
    );
    type(dom, BILI);
    clickButton(dom, "嵌入");
    await flush();
    expect(resolver).toHaveBeenCalledTimes(1);
    expect(attrs(view).url).toBe("https://example.com/watch");
    type(dom, "javascript:alert(1)");
    clickButton(dom, "嵌入");
    await flush();
    expect(resolver).toHaveBeenCalledTimes(1);
    expect(convert().disabled).toBe(true);
    expect(input(dom).value).toBe("javascript:alert(1)");
  });

  it("并发解析与外部改址不覆盖最新输入；移动区块后结果仍写原 ID", async () => {
    const fake = fakeMedia();
    const waiting: ((info: EmbedInfo | null) => void)[] = [];
    vi.spyOn(fake.media, "resolveEmbed").mockImplementation(
      () => new Promise((resolve) => waiting.push(resolve)),
    );
    const { view, dom } = open({ url: "" }, fake);
    type(dom, BILI);
    clickButton(dom, "嵌入");
    type(dom, "https://example.com/new");
    clickButton(dom, "嵌入");
    waiting[0]!(EMBEDS.get(BILI)!);
    await flush();
    expect(input(dom).value).toBe("https://example.com/new");
    expect(attrs(view).url ?? "").toBe("");
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.firstChild!.attrs, url: BILI }),
    );
    waiting[1]!(null);
    await flush();
    expect(dom.dataset.state).toBe("loading");
    waiting[2]!(EMBEDS.get(BILI)!);
    await flush();
    expect(dom.dataset.state).toBe("ready");
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    type(dom, BILI);
    clickButton(dom, "嵌入");
    const paragraph = schema.nodes.core_paragraph!.create({ id: "before" });
    view.dispatch(view.state.tr.insert(0, paragraph));
    waiting[3]!(EMBEDS.get(BILI)!);
    await flush();
    expect(view.state.doc.child(0).attrs.id).toBe("before");
    expect(view.state.doc.child(1).attrs.id).toBe("e1");
    expect(view.state.doc.child(1).attrs.url).toBe(BILI);
    expect(dom.dataset.state).toBe("ready");
  });

  it("父槽不接受段落或继承模板锁时，不允许转换链接", async () => {
    const group = CORE_BLOCKS.find((definition) => definition.name === "core/group")!;
    const definitions = [
      ...CORE_BLOCKS,
      {
        ...group,
        name: "test/embed-slot",
        content: { kind: "blocks" as const, allowed: ["core/embed"] },
      },
    ];
    const localSchema = buildSchema(definitions);
    const localCodec = createCodec(localSchema, indexDefinitions(definitions));
    for (const [type, attributes] of [
      ["test/embed-slot", {}],
      ["core/group", { templateLock: "insert" }],
    ] as const) {
      const doc = treeToDoc(localCodec, {
        v: 1,
        blocks: [
          {
            id: "parent",
            type,
            attrs: attributes,
            children: [
              { id: "e1", type: "core/embed", attrs: { url: "https://example.com/watch" } },
            ],
          },
        ],
      });
      const { view, dom } = openDoc(doc, fakeMedia());
      await flush();
      const convert = [...dom.querySelectorAll<HTMLButtonElement>("button")].find(
        (b) => b.textContent === "转换为链接",
      )!;
      expect(convert.disabled).toBe(true);
      convert.click();
      expect(view.state.doc.firstChild!.firstChild!.type.name).toBe("core_embed");
    }
  });

  it("工具栏的「更换地址」事件：打开表单并预填当前地址", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("ready");
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    expect(dom.dataset.state).toBe("editing");
    expect(input(dom).value).toBe(BILI);
    expect([...dom.querySelectorAll("button")].map((b) => b.textContent)).toEqual(["嵌入", "取消"]);
  });

  it("别的位置的事件不理", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 99 } }));
    expect(dom.dataset.state).toBe("ready");
  });

  it("编辑态：取消 / Esc 回到预览", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    clickButton(dom, "取消");
    expect(dom.dataset.state).toBe("ready");
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    press(input(dom), "Escape");
    expect(dom.dataset.state).toBe("ready");
  });

  it("表单里的按键归表单，不交给 ProseMirror", () => {
    const fake = fakeMedia();
    const { view } = open({ url: "", provider: "" }, fake);
    const node = view.state.doc.firstChild;
    if (!node) throw new Error("文档是空的");
    const nodeView = new EmbedView(node, view, () => 0, {
      media: fake.media,
      announce: (text) => fake.said.push(text),
      events: fake.events,
    });
    const box = nodeView.dom.querySelector("input.np-input");
    if (!box) throw new Error("没有地址输入框");
    const event = new KeyboardEvent("keydown", { key: "a" });
    Object.defineProperty(event, "target", { value: box });
    expect(nodeView.stopEvent(event)).toBe(true);
    // 画布上别处的事件不拦
    const outside = new KeyboardEvent("keydown", { key: "a" });
    Object.defineProperty(outside, "target", { value: document.body });
    expect(nodeView.stopEvent(outside)).toBe(false);
    nodeView.destroy();
  });
});
