import { EditorState } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it } from "vitest";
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
  const element = document.createElement("div");
  document.body.appendChild(element);
  const doc = treeToDoc(codec, { v: 1, blocks: [{ id: "e1", type: "core/embed", attrs }] });
  const view = new EditorView(element, {
    state: EditorState.create({ doc }),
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
  it("空态：地址表单 + 提示支持哪三家", () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "", provider: "" }, fake);
    expect(dom.dataset.state).toBe("empty");
    const box = input(dom);
    expect(box.placeholder).toBe("粘贴视频地址…");
    expect(box.getAttribute("aria-label")).toBe("嵌入地址");
    expect(dom.querySelector(".np-help")?.textContent).toBe("支持哔哩哔哩、YouTube、Vimeo。");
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
    expect(dom.dataset.state).toBe("empty");
    const error = dom.querySelector(".np-field-error");
    expect(error?.textContent).toBe("不支持这个地址：只认哔哩哔哩、YouTube、Vimeo 的视频地址");
    expect(box.getAttribute("aria-invalid")).toBe("true");
    expect(box.getAttribute("aria-describedby")).toContain(error?.id ?? "");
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
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("解析不了，稍后再试");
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

  it("地址不再支持：提示条 + 更换地址", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "https://example.com/old", provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("unsupported");
    expect(dom.querySelector(".npe-notice__text")?.textContent).toBe("这个地址现在不支持了。");
    clickButton(dom, "更换地址");
    expect(dom.dataset.state).toBe("editing");
    expect(input(dom).value).toBe("https://example.com/old");
  });

  it("解析出错（网络）：提示加载不出来", async () => {
    const fake = fakeMedia();
    fake.throws = true;
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("error");
    expect(dom.querySelector(".npe-notice__text")?.textContent).toBe("预览加载不出来，稍后再试。");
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
