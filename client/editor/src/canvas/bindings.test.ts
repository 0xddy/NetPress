import { h, render } from "preact";
import { act } from "preact/test-utils";
import { splitListItem } from "prosemirror-schema-list";
import {
  __,
  createPreviewClient,
  type BindingEditor,
  type Block,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { loadBindingSources, setBinding } from "../bindings/service";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { createCanvas, type Canvas } from "./create";
import { blockTarget, duplicateBlocks, removeBlocks, transformBlock } from "./blocks";
import { createStore } from "../ui/store";
import { findById } from "../serialize/ids";
import { BindingsPanel } from "../inspector/bindings/BindingsPanel";

const mounted: Canvas[] = [];
afterEach(() => {
  vi.restoreAllMocks();
  for (const canvas of mounted.splice(0)) canvas.destroy();
  document.body.replaceChildren();
});
const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

function mount(
  blocks: readonly Block[],
  preview: PreviewClient,
  definitions: readonly BlockDefinition[] = CORE_BLOCKS,
  bindingForm?: HTMLFormElement,
  bindingModules?: { load(name: string): Promise<BindingEditor | null> | undefined },
): Canvas {
  const element = document.createElement("div");
  document.body.append(element);
  const canvas = createCanvas(element, {
    definitions,
    bindingForm,
    tree: { v: 1, blocks },
    plugins: {
      ...(bindingModules ? { bindingModules } : {}),
      preview,
      modules: createModuleRegistry(),
      host: {
        apiBase: "/api/v1",
        csrf: { header: "X-CSRF", token: "t" },
        locale: "zh-CN",
        user: { id: 1, name: "admin", capabilities: [] },
        contentId: 1,
        contentType: "post",
      },
    },
  });
  mounted.push(canvas);
  return canvas;
}

function run(canvas: Canvas, command: Command): void {
  expect(command(canvas.view.state, canvas.view.dispatch, canvas.view)).toBe(true);
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
}

/** 模拟 Chrome 尚未发出 selectionchange 时，从绑定节点快速点击普通文字。 */
function leaveBindingForText(canvas: Canvas, boundId: string, textId: string, selectSource = true) {
  const { view } = canvas;
  const source = findById(view.state.doc, boundId)!;
  const target = findById(view.state.doc, textId)!;
  const end = target.pos + 1 + target.node.content.size;
  if (selectSource)
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, source.pos)));
  const hit = vi.spyOn(view, "posAtCoords").mockReturnValue({ pos: end, inside: target.pos });
  const click = new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 0 });
  (view.nodeDOM(target.pos) as HTMLElement).dispatchEvent(click);
  hit.mockRestore();
  expect(click.defaultPrevented).toBe(false);
  expect(view.state.selection).toBeInstanceOf(TextSelection);
  expect(view.state.selection.from).toBe(end);
  expect(
    view.someProp("handleTextInput", (handler) =>
      handler(view, end, end, " ", () => view.state.tr.insertText(" ")),
    ),
  ).toBeUndefined();
  view.dispatch(closeHistory(view.state.tr).insertText(" changed"));
  expect(findById(view.state.doc, textId)!.node.textContent).toBe(
    target.node.textContent + " changed",
  );
  run(canvas, undo);
  expect(findById(view.state.doc, textId)!.node.eq(target.node)).toBe(true);
}

it("同一字段的两块原文经输入与输入法同步，工具栏和快捷键共享撤销，解绑和只读不污染表单或正文", async () => {
  const form = document.createElement("form");
  form.innerHTML = `
    <label>备注<input name="field.note" data-np-binding-text="true" value="字段初值"></label>
    <input name="field.locked" data-np-binding-text="true" value="禁用字段" disabled>
    <input name="field.readonly" data-np-binding-text="true" value="只读字段" readonly>`;
  document.body.append(form);
  const input = form.elements.namedItem("field.note") as HTMLInputElement;
  const events = vi.fn();
  form.addEventListener("input", events);
  const definitions: BlockDefinition[] = [
    ...CORE_BLOCKS,
    {
      name: "core/query",
      title: "查询",
      category: "theme",
      icon: "list",
      attributes: {},
      content: { kind: "blocks" },
    },
    {
      name: "core/post-template",
      title: "模板",
      category: "theme",
      icon: "posts",
      attributes: {},
      content: { kind: "blocks" },
      parent: ["core/query"],
    },
  ];
  const bound = (id: string, text: string, key = "note"): Block => ({
    id,
    type: "core/paragraph",
    attrs: { text },
    bindings: { text: { source: "core/field", args: { key } } },
  });
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X", token: "t" },
    fetcher: async (_url, init) => {
      const { block } = JSON.parse(String(init?.body)) as { block: Block };
      return new Response(
        JSON.stringify({
          html:
            block.type === "core/query"
              ? '<ul class="np-post-template"><li><p>查询结果字段</p></li></ul>'
              : `<p>${block.bindings?.text?.args?.key === "locked" ? "禁用预览" : "字段预览"}</p>`,
          cacheTags: [],
          styles: [],
        }),
      );
    },
  });
  const canvas = mount(
    [
      bound("first", "第一块 <strong>原文</strong>"),
      bound("second", "第二块原文"),
      bound("disabled", "禁用原文", "locked"),
      bound("readonly", "只读原文", "readonly"),
      {
        id: "query",
        type: "core/query",
        children: [
          {
            id: "template",
            type: "core/post-template",
            children: [bound("query-note", "查询原文")],
          },
        ],
      },
    ],
    preview,
    definitions,
    form,
  );
  const { view } = canvas;
  const tree = canvas.getTree();
  const editors = () => [...view.dom.querySelectorAll<HTMLElement>('[data-np-bound-field="note"]')];
  const values = () => editors().map((editor) => editor.textContent);
  const write = (editor: HTMLElement, value: string) => {
    editor.textContent = value;
    editor.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText" }));
  };
  const shortcut = (editor: HTMLElement, key: string, shiftKey = false) => {
    const event = new KeyboardEvent("keydown", {
      key,
      ctrlKey: true,
      shiftKey,
      bubbles: true,
      cancelable: true,
    });
    editor.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
  };
  await flush();
  expect(editors()).toHaveLength(2);
  expect(values()).toEqual(["字段初值", "字段初值"]);
  expect(view.dom.querySelector('[data-np-bound-field="locked"]')).toBeNull();
  expect(view.dom.querySelector('[data-np-bound-field="readonly"]')).toBeNull();
  expect(view.dom.querySelector(".npe-query-template [data-np-bound-field]")).toBeNull();
  await vi.waitFor(() =>
    expect(view.dom.querySelector(".npe-query-template__active")?.textContent).toBe("查询结果字段"),
  );
  let disabledPosition = 0;
  view.state.doc.descendants((node, position) => {
    if (node.attrs.id === "disabled") disabledPosition = position;
  });
  view.dispatch(
    view.state.tr.setSelection(TextSelection.create(view.state.doc, disabledPosition + 1)),
  );
  expect(view.state.selection).toBeInstanceOf(NodeSelection);
  view.dispatch(view.state.tr.insertText("不能写入", disabledPosition + 1, disabledPosition + 2));
  expect(canvas.getTree()).toEqual(tree);
  editors()[0]!.dispatchEvent(new FocusEvent("focus"));
  expect(view.state.selection).toBeInstanceOf(NodeSelection);
  write(editors()[0]!, "第一次编辑");
  expect(input.value).toBe("第一次编辑");
  expect(values()).toEqual(["第一次编辑", "第一次编辑"]);
  expect(new FormData(form).get("field.note")).toBe("第一次编辑");
  expect(events).toHaveBeenCalledTimes(1);
  expect(canvas.getTree()).toEqual(tree);

  // Header 工具栏实际调用同一 undo/redo 命令，字段步骤必须进入正文共用历史。
  run(canvas, undo);
  expect(input.value).toBe("字段初值");
  expect(values()).toEqual(["字段初值", "字段初值"]);
  run(canvas, redo);
  expect(values()).toEqual(["第一次编辑", "第一次编辑"]);
  shortcut(editors()[0]!, "z");
  expect(input.value).toBe("字段初值");
  shortcut(editors()[0]!, "z", true);
  expect(input.value).toBe("第一次编辑");

  const composing = editors()[1]!;
  composing.dispatchEvent(new FocusEvent("focus"));
  composing.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
  write(composing, "拼音候选");
  expect(input.value).toBe("第一次编辑");
  expect(editors()[0]!.textContent).toBe("第一次编辑");
  expect(composing.textContent).toBe("拼音候选");
  composing.textContent = "输入法完成";
  composing.dispatchEvent(
    new CompositionEvent("compositionend", { bubbles: true, data: "输入法完成" }),
  );
  expect(input.value).toBe("输入法完成");
  expect(values()).toEqual(["输入法完成", "输入法完成"]);
  shortcut(composing, "z");
  expect(input.value).toBe("第一次编辑");
  shortcut(editors()[1]!, "y");
  expect(values()).toEqual(["输入法完成", "输入法完成"]);
  expect(canvas.getTree()).toEqual(tree);

  // 元框里的外部改动也同步显示，不会把陈旧历史值重新覆盖回去。
  input.value = "元框外部编辑";
  input.dispatchEvent(new Event("input", { bubbles: true }));
  expect(values()).toEqual(["元框外部编辑", "元框外部编辑"]);
  run(canvas, undo);
  expect(input.value).toBe("元框外部编辑");
  expect(canvas.getTree()).toEqual(tree);
  run(canvas, setBinding("first", "text", null));
  expect(editors()).toHaveLength(1);
  expect(view.dom.querySelector("strong")?.textContent).toBe("原文");
  expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("第一块 <strong>原文</strong>");
  expect(canvas.getTree().blocks[1]).toEqual(tree.blocks[1]);
  expect(new FormData(form).get("field.note")).toBe("元框外部编辑");
  expect(form.querySelector<HTMLInputElement>('[name="field.locked"]')!.value).toBe("禁用字段");
  expect(form.querySelector<HTMLInputElement>('[name="field.readonly"]')!.value).toBe("只读字段");
  leaveBindingForText(canvas, "second", "first");
  expect(input.value).toBe("元框外部编辑");
});

it("只在文章形式绑定没有值时显示画布占位，保存树保留原文和绑定", async () => {
  const bound = (id: string, key: string, text = ""): Block => ({
    id,
    type: "core/paragraph",
    attrs: { text },
    bindings: { text: { source: "core/content", args: { key } } },
  });
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "t" },
    fetcher: async (_input, init) => {
      const { block, context } = JSON.parse(String(init?.body)) as {
        block: Block;
        context: { contentId?: number };
      };
      const text = block.id === "empty-format" && context.contentId === 2 ? "音频" : block.attrs?.text ?? "";
      return Response.json({ html: `<p>${text}</p>`, cacheTags: [], styles: [] });
    },
  });
  const canvas = mount([
    bound("empty-format", "format"),
    bound("empty-title", "title"),
    bound("stored-format", "format", "原样保留"),
  ], preview);
  const saved = canvas.getTree();
  const lookup = (id: string) => canvas.view.nodeDOM(findById(canvas.view.state.doc, id)!.pos) as HTMLElement;
  const placeholder = ".npe-bound-block__format-placeholder";
  await vi.waitFor(() =>
    expect(lookup("empty-format").querySelector(placeholder)?.textContent).toBe(__("BlockBindingRegistry.PostFormatName")),
  );
  expect(lookup("empty-title").textContent).toBe("");
  expect(lookup("stored-format").textContent).toBe("原样保留");
  expect(canvas.getTree()).toEqual(saved);

  preview.setContext?.({ contentId: 2, contentType: "post" });
  await vi.waitFor(() => expect(lookup("empty-format").textContent).toBe("音频"));
  expect(lookup("empty-format").querySelector(placeholder)).toBeNull();
  expect(canvas.getTree()).toEqual(saved);
});

it("绑定的渲染与原始文字分离，编辑中上下文刷新、转换、复制、撤销、解除后保存都不丢数据", async () => {
  const requests: { block: Block; context: { draft?: { title: string } } }[] = [];
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "t" },
    fetcher: async (_input, init) => {
      const request = JSON.parse(String(init?.body)) as (typeof requests)[number];
      requests.push(request);
      const tag = request.block.type === "core/heading" ? "h2" : "p";
      return new Response(
        JSON.stringify({
          html: `<${tag}>${request.context.draft?.title ?? "站点标题"}</${tag}>`,
          cacheTags: [],
          styles: [`p{--title:"${request.context.draft?.title ?? "site"}"}`],
        }),
      );
    },
  });
  const initial: Block = {
    id: "bound",
    type: "core/paragraph",
    attrs: { text: "<strong>原始文字</strong>", future: "保留" },
  };
  const canvas = mount([initial], preview);
  const { view } = canvas;
  view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
  run(canvas, setBinding("bound", "text", { source: "core/content", args: { key: "title" } }));
  await flush();
  expect(view.dom.querySelector(".npe-bound-block p")?.textContent).toBe("站点标题");
  expect(canvas.getTree().blocks[0]?.attrs).toMatchObject(initial.attrs!);
  const styles = () => view.dom.querySelector(".npe-bound-block > style");
  expect(styles()?.textContent).toBe('p{--title:"site"}');

  // 原生光标进入绑定文字时回到整块选择，不能把预览或键盘输入写进 fallback。
  view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2)));
  expect(view.state.selection).toBeInstanceOf(NodeSelection);
  view.dispatch(view.state.tr.insertText("错误改写", 1, 3));
  expect(canvas.getTree().blocks[0]?.attrs?.text).toBe(initial.attrs?.text);

  expect(transformBlock(canvas.codec, "core/list")(view.state)).toBe(false);
  preview.setContext!({
    contentId: 1,
    contentType: "post",
    draft: { title: "未保存标题", excerpt: null, fields: {} },
  });
  await flush();
  expect(view.dom.querySelector(".npe-bound-block p")?.textContent).toBe("未保存标题");
  expect(canvas.getTree().blocks[0]?.attrs?.text).toBe(initial.attrs?.text);

  expect(styles()?.textContent).toContain("未保存标题");
  expect(view.dom.querySelectorAll(".npe-bound-block > style")).toHaveLength(1);
  expect(JSON.stringify(canvas.getTree())).not.toContain("--title");
  run(canvas, transformBlock(canvas.codec, "core/heading"));
  await flush();
  expect(view.dom.querySelector(".npe-bound-block h2")?.textContent).toBe("未保存标题");
  expect(canvas.getTree().blocks[0]?.bindings).toEqual({
    text: { source: "core/content", args: { key: "title" } },
  });
  expect(canvas.getTree().blocks[0]?.attrs?.future).toBe("保留");
  run(canvas, duplicateBlocks);
  await flush();
  expect(canvas.getTree().blocks).toHaveLength(2);
  expect(canvas.getTree().blocks[1]?.bindings).toEqual(canvas.getTree().blocks[0]?.bindings);
  run(canvas, undo);
  const mountedStyle = styles()!;
  run(canvas, setBinding("bound", "text", null));
  expect(mountedStyle.isConnected).toBe(false);
  expect(styles()).toBeNull();
  expect(view.dom.querySelector(".npe-bound-block")).toBeNull();
  expect(view.dom.querySelector("h2 strong")?.textContent).toBe("原始文字");
  run(canvas, undo);
  await flush();
  expect(view.dom.querySelector(".npe-bound-block h2")?.textContent).toBe("未保存标题");
  run(canvas, redo);
  expect(canvas.getTree().blocks[0]?.bindings).toBeUndefined();
  expect(canvas.getTree().blocks[0]?.attrs?.text).toBe(initial.attrs?.text);
  expect(requests.every((request) => request.block.attrs?.text === initial.attrs?.text)).toBe(true);
  run(canvas, removeBlocks);
  expect(canvas.getTree().blocks.some((block) => block.id === "bound")).toBe(false);
});

it("查询模板里的绑定随所选文章更新，不借用编辑页标题，解除后各结果保留同一原文", async () => {
  const definitions: BlockDefinition[] = [
    ...CORE_BLOCKS,
    {
      name: "core/query",
      title: "循环查询",
      category: "theme",
      icon: "list",
      attributes: { postType: { type: "string", default: "post" } },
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
  const requests: Block[] = [];
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X", token: "t" },
    fetcher: async (_input, init) => {
      const { block } = JSON.parse(String(init?.body)) as { block: Block };
      requests.push(block);
      const paragraph = block.children?.[0]?.children?.[0];
      return new Response(
        JSON.stringify({
          html: `<ul class="np-post-template">${["第一篇文章", "第二篇文章"].map((title) => `<li><p>${paragraph?.bindings?.text ? title : paragraph?.attrs?.text}</p></li>`).join("")}</ul>`,
          cacheTags: [],
          styles: ["p{display:grid}"],
        }),
      );
    },
  });
  preview.setContext!({
    contentId: 99,
    contentType: "page",
    draft: { title: "编辑页标题", excerpt: null, fields: {} },
  });
  const canvas = mount(
    [
      {
        id: "query",
        type: "core/query",
        children: [
          {
            id: "template",
            type: "core/post-template",
            children: [
              {
                id: "bound-title",
                type: "core/paragraph",
                attrs: { text: "模板原文" },
                bindings: { text: { source: "core/content", args: { key: "title" } } },
              },
            ],
          },
        ],
      },
    ],
    preview,
    definitions,
  );
  const active = () =>
    canvas.view.dom.querySelector(".npe-query-template__active .npe-bound-block p")?.textContent;
  await vi.waitFor(() => expect(active()).toBe("第一篇文章"));
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 2)),
  );
  const metadata = vi.spyOn(globalThis, "fetch").mockResolvedValue(
    new Response(
      JSON.stringify({
        items: [
          {
            name: "core/content",
            label: "文章数据",
            fields: [{ name: "title", label: "标题", type: "string", value: "错误的编辑页标题" }],
          },
        ],
      }),
    ),
  );
  const store = createStore(canvas, {
    apiBase: "/api/v1",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "作者", capabilities: [] },
    page: { url: "/admin/content/page/99", title: "编辑", pluginId: "netpress" },
  });
  const fields = await loadBindingSources(store, blockTarget(canvas.view.state)!);
  expect(JSON.parse(String(metadata.mock.calls[0]?.[1]?.body)).context).toEqual({
    contentType: "post",
  });
  expect(fields[0]?.fields[0]?.value).toBeUndefined();
  const tree = canvas.getTree();
  canvas.view.dom.querySelector<HTMLElement>(".npe-query-template__preview")!.click();
  await vi.waitFor(() => expect(active()).toBe("第二篇文章"));
  expect(canvas.view.dom.querySelector(".npe-bound-block > style")?.textContent).toBe(
    "p{display:grid}",
  );
  expect(canvas.view.dom.querySelector(".npe-query-template > style")?.textContent).toBe(
    "p{display:grid}",
  );
  expect(canvas.getTree()).toEqual(tree);
  expect(requests.every((block) => block.type === "core/query")).toBe(true);
  run(canvas, setBinding("bound-title", "text", null));
  await vi.waitFor(() =>
    expect(canvas.view.dom.querySelector(".npe-query-template__preview")?.textContent).toBe(
      "模板原文",
    ),
  );
  expect(canvas.view.dom.querySelector(".npe-query-template__active")?.textContent).toBe(
    "模板原文",
  );
});

it("仅绑定图片属性时说明仍可编辑，只有绑定说明后才只读，服务端刷新保留同一 contentDOM", async () => {
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "t" },
    fetcher: async (_input, init) => {
      const request = JSON.parse(String(init?.body)) as { block: Block };
      const caption = request.block.bindings?.caption ? "动态说明" : request.block.attrs?.caption;
      return new Response(
        JSON.stringify({
          html: `<figure><img src="/dynamic.png" alt="动态图片"><figcaption>${caption}</figcaption></figure>`,
          cacheTags: [],
          styles: request.block.attrs?.caption === "原说明" ? ["figure{display:grid}"] : [],
        }),
      );
    },
  });
  const canvas = mount(
    [
      {
        id: "picture",
        type: "core/image",
        attrs: { src: "/fallback.png", alt: "原图", caption: "原说明" },
        bindings: { src: { source: "core/field", args: { key: "cover" } } },
      },
    ],
    preview,
  );
  const { view } = canvas;
  await flush();
  const caption = view.dom.querySelector("figcaption");
  expect(view.dom.querySelector("img")?.getAttribute("src")).toBe("/dynamic.png");
  expect(caption?.textContent).toBe("原说明");
  const style = view.dom.querySelector(".npe-bound-block > style")!;
  expect(style.textContent).toBe("figure{display:grid}");
  expect(caption?.contains(style)).toBe(false);
  view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
  const hit = vi.spyOn(view, "posAtCoords").mockReturnValue({ pos: 2, inside: 0 });
  const pointer = new MouseEvent("mousedown", { bubbles: true, cancelable: true });
  caption!.dispatchEvent(pointer);
  hit.mockRestore();
  expect(pointer.defaultPrevented).toBe(false);
  expect(view.state.selection.from).toBe(2);
  expect(view.state.selection).toBeInstanceOf(TextSelection);
  view.dispatch(view.state.tr.insertText("新"));
  expect(canvas.getTree().blocks[0]?.attrs?.caption).toBe("原新说明");
  view.focus();
  const selection = document.getSelection()!;
  const caret = { node: selection.anchorNode, offset: selection.anchorOffset };
  preview.setContext!({ contentId: 1, contentType: "post" });
  await flush();
  expect(view.dom.querySelector("figcaption")).toBe(caption);
  expect(view.dom.querySelector(".npe-bound-block > style")).toBeNull();
  expect(style.isConnected).toBe(false);
  expect(caption?.textContent).toBe("原新说明");
  expect(selection.anchorNode).toBe(caret.node);
  expect(selection.anchorOffset).toBe(caret.offset);
  run(canvas, setBinding("picture", "caption", { source: "core/field", args: { key: "caption" } }));
  await flush();
  expect(view.dom.querySelector("figcaption")?.textContent).toBe("动态说明");
  expect(canvas.getTree().blocks[0]?.attrs).toMatchObject({
    src: "/fallback.png",
    alt: "原图",
    caption: "原新说明",
  });
  run(canvas, setBinding("picture", null, null));
  expect(view.dom.querySelector("figcaption")?.textContent).toBe("原新说明");
  expect(view.dom.querySelector("img")?.getAttribute("src")).toBe("/fallback.png");
});

it("绑定列表项只接管父首段，内层点击、文字和结构编辑可撤销，字段读写与查询不改 fallback", async () => {
  const form = document.createElement("form");
  form.innerHTML =
    '<label>备注<input name="field.note" data-np-binding-text="true" value="字段父项"></label><input name="field.locked" data-np-binding-text="true" value="禁用字段" disabled>';
  document.body.append(form);
  const definitions: BlockDefinition[] = [
    ...CORE_BLOCKS,
    {
      name: "core/query",
      title: "查询",
      category: "theme",
      icon: "list",
      attributes: {},
      content: { kind: "blocks" },
    },
    {
      name: "core/post-template",
      title: "模板",
      category: "theme",
      icon: "posts",
      attributes: {},
      content: { kind: "blocks" },
      parent: ["core/query"],
    },
  ];
  const item = (id: string, source: string, key: string): Block => ({
    id,
    type: "core/list-item",
    attrs: { text: "作者 <em>原文</em>" },
    bindings: { text: { source, args: { key } } },
    children: [
      {
        id: `${id}-nested`,
        type: "core/list",
        children: [{ id: `${id}-child`, type: "core/list-item", attrs: { text: "内层子项" } }],
      },
    ],
  });
  const blocks: Block[] = [
    {
      id: "list",
      type: "core/list",
      children: [
        item("read", "core/content", "title"),
        item("write", "core/field", "note"),
        item("disabled", "core/field", "locked"),
      ],
    },
    {
      id: "query",
      type: "core/query",
      children: [
        {
          id: "template",
          type: "core/post-template",
          children: [
            {
              id: "query-list",
              type: "core/list",
              children: [item("query-item", "core/field", "note")],
            },
          ],
        },
      ],
    },
  ];
  const requests: Block[] = [];
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X", token: "t" },
    fetcher: async (_url, init) => {
      const { block } = JSON.parse(String(init?.body)) as { block: Block };
      requests.push(block);
      return new Response(
        JSON.stringify({
          html:
            block.type === "core/query"
              ? '<ul class="np-post-template"><li><ul><li>查询字段父项<ul><li>内层子项</li></ul></li></ul></li></ul>'
              : "<li>动态父项</li>",
          cacheTags: [],
          styles: [],
        }),
      );
    },
  });
  const canvas = mount(blocks, preview, definitions, form);
  const { view } = canvas;
  const original = canvas.getTree();
  const position = (id: string) => findById(view.state.doc, id)!;
  const parentDom = (id: string) => view.nodeDOM(position(id).pos) as HTMLElement;
  const selectText = (id: string) =>
    view.dispatch(
      view.state.tr.setSelection(TextSelection.create(view.state.doc, position(id).pos + 2)),
    );
  await vi.waitFor(() =>
    expect(parentDom("read").querySelector(".npe-bound-list-text")?.textContent).toBe("动态父项"),
  );
  await vi.waitFor(() =>
    expect(
      view.dom.querySelector(".npe-query-template__active .npe-bound-list-text")?.textContent,
    ).toBe("查询字段父项"),
  );
  expect(parentDom("read").tagName).toBe("LI");
  expect(parentDom("read").querySelector(".npe-bound-list-children ul")?.textContent).toBe(
    "内层子项",
  );
  expect(parentDom("write").querySelector('[data-np-bound-field="note"]')?.textContent).toBe(
    "字段父项",
  );
  expect(parentDom("disabled").querySelector("[data-np-bound-field]")).toBeNull();
  expect(view.dom.querySelector(".npe-query-template [data-np-bound-field]")).toBeNull();
  expect(
    requests
      .filter((block) => block.type === "core/list-item")
      .every((block) => block.attrs?.text === "作者 <em>原文</em>" && !block.children?.length),
  ).toBe(true);

  const input = form.elements.namedItem("field.note") as HTMLInputElement;
  const editor = parentDom("write").querySelector<HTMLElement>('[data-np-bound-field="note"]')!;
  editor.dispatchEvent(new FocusEvent("focus"));
  editor.textContent = "父字段新值";
  editor.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText" }));
  expect(input.value).toBe("父字段新值");
  expect(canvas.getTree()).toEqual(original);
  run(canvas, undo);
  expect(input.value).toBe("字段父项");

  // 原生父预览可以整项选择，内层事件不能被父项的绑定视图截走。
  for (const id of ["read", "write", "disabled", "query-item"]) {
    const dom = parentDom(id);
    const stop = (event: Event) => event.stopPropagation();
    dom.addEventListener("mousedown", stop);
    const parentClick = new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 0 });
    dom.querySelector(".npe-bound-list-text")!.dispatchEvent(parentClick);
    expect(parentClick.defaultPrevented).toBe(true);
    // jsdom 不实现 plaintext-only 的原生聚焦，补发浏览器应产生的 focus 事件。
    dom.querySelector("[data-np-bound-field]")?.dispatchEvent(new FocusEvent("focus"));
    expect(blockTarget(view.state)?.node.attrs.id).toBe(id);
    const childDom = view.nodeDOM(position(`${id}-child`).pos) as HTMLElement;
    const childClick = new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 0 });
    childDom.querySelector("p")!.dispatchEvent(childClick);
    expect(childClick.defaultPrevented).toBe(false);
    dom.removeEventListener("mousedown", stop);
    selectText(`${id}-child`);
    expect(view.state.selection).toBeInstanceOf(TextSelection);
    expect(blockTarget(view.state)?.node.attrs.id).toBe(`${id}-child`);
    const before = canvas.getTree();
    view.dispatch(closeHistory(view.state.tr).insertText("新"));
    view.dispatch(closeHistory(view.state.tr));
    expect(position(`${id}-child`).node.firstChild?.textContent).toBe("新内层子项");
    expect(position(id).node.firstChild?.textContent).toBe("作者 原文");
    run(canvas, undo);
    expect(canvas.getTree()).toEqual(before);
    selectText(`${id}-child`);
    run(canvas, splitListItem(position(`${id}-child`).node.type));
    expect(position(`${id}-nested`).node.childCount).toBe(2);
    run(canvas, removeBlocks);
    expect(position(`${id}-nested`).node.childCount).toBe(1);
    run(canvas, undo);
    expect(position(`${id}-nested`).node.childCount).toBe(2);
    run(canvas, undo);
    expect(canvas.getTree()).toEqual(before);
    selectText(id);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(blockTarget(view.state)?.node.attrs.id).toBe(id);
    view.dispatch(view.state.tr.insertText("禁止", position(id).pos + 2, position(id).pos + 3));
    expect(canvas.getTree()).toEqual(before);
  }

  // 来源发现读完整原文，面板展示 WP 的 content 名称和读/写来源标签。
  const fetcher = vi.spyOn(globalThis, "fetch").mockImplementation(
    async () =>
      new Response(
        JSON.stringify({
          items: [
            {
              name: "core/content",
              label: "文章数据",
              fields: [
                { name: "title", label: "只读标题", type: "string", args: { key: "title" } },
              ],
            },
            {
              name: "core/field",
              label: "文章元数据",
              fields: [{ name: "note", label: "可写备注", type: "string", args: { key: "note" } }],
            },
          ],
        }),
      ),
  );
  const store = createStore(canvas, {
    apiBase: "/api/v1",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "作者", capabilities: [] },
    page: { url: "/admin/content/post/1", title: "编辑", pluginId: "netpress" },
  });
  const selected = position("read");
  view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, selected.pos)));
  const panel = document.createElement("div");
  document.body.append(panel);
  const definition = definitions.find((entry) => entry.name === "core/list-item")!;
  await act(async () => {
    render(h(BindingsPanel, { store, target: blockTarget(view.state)!, definition }), panel);
    await flush();
  });
  expect(panel.querySelector(".npe-bindings__row")?.textContent).toBe("content只读标题");
  const discovery = JSON.parse(String(fetcher.mock.calls[0]?.[1]?.body)) as { block: Block };
  expect(discovery.block).toEqual(original.blocks[0]!.children![0]);
  const click = (element: HTMLElement) =>
    act(() => {
      element.click();
    });
  click(panel.querySelector<HTMLButtonElement>(".npe-bindings__row")!);
  expect(document.querySelector(".npe-bindings__sources")?.textContent).toContain("文章数据");
  const source = [...document.querySelectorAll<HTMLButtonElement>(".npe-bindings__source")].find(
    (button) => button.textContent === "文章元数据",
  )!;
  click(source);
  expect(document.querySelector(".npe-bindings__submenu")?.textContent).toContain("可写备注");
  act(() => render(null, panel));

  const children = canvas.getTree().blocks[0]!.children!;
  for (const id of ["read", "write", "disabled"]) run(canvas, setBinding(id, "text", null));
  const after = canvas.getTree();
  expect(after.blocks[0]!.children).toEqual(
    children.map(({ bindings: _bindings, ...block }) => block),
  );
  expect(after.blocks[1]).toEqual(original.blocks[1]);
  expect(parentDom("read").querySelector("em")?.textContent).toBe("原文");
  expect(parentDom("read").querySelectorAll("p")).toHaveLength(2);
  expect(
    after.blocks[0]!.children!.every(
      (block) =>
        block.children?.[0]?.type === "core/list" && block.children[0].children?.length === 1,
    ),
  ).toBe(true);
});

function customBindingFixture(value = "初值") {
  const form = document.createElement("form");
  form.innerHTML =
    '<input name="field.note" data-np-binding-text="true" value="初值"><textarea name="field.extra" data-np-binding-text="true">副值</textarea><input name="field.locked" data-np-binding-text="true" readonly value="锁定">';
  document.body.append(form);
  const field = (name: string) => form.elements.namedItem("field." + name) as HTMLInputElement;
  field("note").value = value;
  const bound = (id: string, source = "events/text", type = "core/paragraph"): Block => ({
    id,
    type,
    attrs: { text: "作者 <strong>原文</strong>" },
    bindings: { text: { source } },
  });
  return { form, field, bound };
}

function writeBoundText(editor: HTMLElement, value: string) {
  editor.textContent = value;
  editor.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText" }));
}

it("自定义文本绑定两段与只读镜像同步，批量校验、输入法和一次撤销不改原文且迟到模块不复活", async () => {
  const { form, field, bound } = customBindingFixture();
  const observed: string[][] = [];
  form.addEventListener("input", () => observed.push([field("note").value, field("extra").value]));
  let allowed = true;
  let invalid: string | undefined;
  let throws = false;
  const setValues = vi.fn((_context, value: string) => {
    if (throws) throw new Error("source failed");
    return invalid ? { note: value, [invalid]: "不应改写" } : { note: value, extra: value + "副" };
  });
  const module: BindingEditor = {
    getValues: (context) => context.getField("note"),
    canUserEditValue: () => allowed,
    setValues,
  };
  let late!: (value: BindingEditor) => void;
  const modules = {
    load: (name: string) =>
      name === "events/late"
        ? new Promise<BindingEditor>((resolve) => {
            late = resolve;
          })
        : name === "events/fail"
          ? Promise.reject(new Error("403"))
          : Promise.resolve(name === "events/mirror" ? { getValues: module.getValues } : module),
  };
  const preview: PreviewClient = {
    render: async (block) => ({
      html: block.type === "core/list-item" ? "<li>服务端</li>" : "<p>服务端</p>",
      cacheTags: [],
    }),
  };
  const canvas = mount(
    [
      bound("first"),
      bound("second", "events/text", "core/heading"),
      bound("mirror", "events/mirror"),
      bound("late", "events/late"),
      bound("failed", "events/fail"),
      { id: "list", type: "core/list", children: [bound("item", "events/text", "core/list-item")] },
      { id: "ordinary", type: "core/paragraph", attrs: { text: "Article original" } },
    ],
    preview,
    CORE_BLOCKS,
    form,
    modules,
  );
  const tree = canvas.getTree();
  const editors = () => [
    ...canvas.view.dom.querySelectorAll<HTMLElement>('[data-np-bound-source="events/text"]'),
  ];
  const mirror = () =>
    canvas.view.dom.querySelector<HTMLElement>('[data-np-bound-source="events/mirror"]')!;
  const write = writeBoundText;
  await vi.waitFor(() => expect(editors()).toHaveLength(3));
  expect(editors().map((editor) => editor.textContent)).toEqual(["初值", "初值", "初值"]);
  expect(mirror().textContent).toBe("初值");
  expect(mirror().getAttribute("aria-readonly")).toBe("true");
  leaveBindingForText(canvas, "first", "ordinary", false);
  write(editors()[0]!, "批量新值");
  expect(field("note").value).toBe("批量新值");
  expect(field("extra").value).toBe("批量新值副");
  expect(observed).toEqual([
    ["批量新值", "批量新值副"],
    ["批量新值", "批量新值副"],
  ]);
  expect(mirror().textContent).toBe("批量新值");
  expect(editors().every((editor) => editor.textContent === "批量新值")).toBe(true);
  expect(new FormData(form).get("field.note")).toBe("批量新值");
  expect(canvas.getTree()).toEqual(tree);
  run(canvas, undo);
  expect([field("note").value, field("extra").value]).toEqual(["初值", "副值"]);
  expect(mirror().textContent).toBe("初值");
  run(canvas, redo);
  expect([field("note").value, field("extra").value]).toEqual(["批量新值", "批量新值副"]);
  // 外部改过其中一个键后，整组撤销都应跳过，不能只回滚另一字段。
  field("note").value = "手动编辑";
  field("note").dispatchEvent(new Event("input", { bubbles: true }));
  run(canvas, undo);
  expect([field("note").value, field("extra").value]).toEqual(["手动编辑", "批量新值副"]);
  run(canvas, redo);
  expect([field("note").value, field("extra").value]).toEqual(["手动编辑", "批量新值副"]);
  field("note").value = "批量新值";
  field("note").dispatchEvent(new Event("input", { bubbles: true }));
  invalid = "locked";
  write(editors()[1]!, "非法批次");
  expect(field("note").value).toBe("批量新值");
  expect(editors()[1]!.textContent).toBe("批量新值");
  invalid = "missing";
  write(editors()[1]!, "不存在的字段批次");
  expect(field("note").value).toBe("批量新值");
  invalid = undefined;
  throws = true;
  write(editors()[0]!, "异常批次");
  expect(field("note").value).toBe("批量新值");
  throws = false;
  allowed = false;
  form.dispatchEvent(new Event("change"));
  expect(editors().every((editor) => editor.getAttribute("aria-readonly") === "true")).toBe(true);
  write(editors()[0]!, "越权");
  expect(field("note").value).toBe("批量新值");
  allowed = true;
  form.dispatchEvent(new Event("input"));
  const composing = editors()[0]!;
  composing.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
  write(composing, "候选");
  expect(field("note").value).toBe("批量新值");
  expect(mirror().textContent).toBe("批量新值");
  composing.textContent = "输入完成";
  composing.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
  expect(field("note").value).toBe("输入完成");
  expect(mirror().textContent).toBe("输入完成");
  field("note").value = "表单变更";
  field("note").dispatchEvent(new Event("change", { bubbles: true }));
  expect(mirror().textContent).toBe("表单变更");
  run(canvas, setBinding("late", "text", null));
  late(module);
  await flush();
  expect(canvas.view.dom.querySelector('[data-np-bound-source="events/late"]')).toBeNull();
  expect(canvas.view.dom.querySelector('[data-np-bound-source="events/fail"]')).toBeNull();
  expect(canvas.getTree().blocks[0]).toEqual(tree.blocks[0]);
  expect(canvas.getTree().blocks[3]?.bindings).toBeUndefined();
  leaveBindingForText(canvas, "first", "ordinary");
  expect(field("note").value).toBe("表单变更");
});

it("自定义模块在查询或其它文章上下文不读暂存字段，只读画布不调用写入且销毁后忽略异步结果", async () => {
  const { form, bound } = customBindingFixture("本文私有暂存");
  const definitions: BlockDefinition[] = [
    ...CORE_BLOCKS,
    {
      name: "core/query",
      title: "查询",
      category: "theme",
      icon: "list",
      attributes: {},
      content: { kind: "blocks" },
    },
    {
      name: "core/post-template",
      title: "模板",
      category: "theme",
      icon: "posts",
      attributes: {},
      content: { kind: "blocks" },
      parent: ["core/query"],
    },
  ];
  const read = vi.fn((context: Parameters<BindingEditor["getValues"]>[0]) =>
    context.getField("note"),
  );
  const write = vi.fn(() => ({ note: "禁止" }));
  const module: BindingEditor = { getValues: read, canUserEditValue: () => true, setValues: write };
  const load = vi.fn(() => Promise.resolve(module));
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X", token: "t" },
    contentId: 2,
    contentType: "post",
    fetcher: async () =>
      new Response(
        JSON.stringify({
          html: '<ul class="np-post-template"><li><p>其它文章</p></li></ul>',
          cacheTags: [],
        }),
      ),
  });
  const foreign = mount([bound("foreign")], preview, definitions, form, { load });
  let contentId = 1;
  const queryPreview: PreviewClient = {
    getContext: () => ({ contentId, contentType: "post" }),
    render: async () => ({
      html: '<ul class="np-post-template"><li><p>查询结果</p></li></ul>',
      cacheTags: [],
    }),
  };
  const query = mount(
    [
      {
        id: "query",
        type: "core/query",
        children: [
          { id: "template", type: "core/post-template", children: [bound("query-child")] },
        ],
      },
    ],
    queryPreview,
    definitions,
    form,
    { load },
  );
  await flush();
  expect(load).not.toHaveBeenCalled();
  expect(read).not.toHaveBeenCalled();
  expect(foreign.view.dom.textContent).not.toContain("本文私有暂存");
  expect(query.view.dom.textContent).not.toContain("本文私有暂存");
  const readonly = mount([bound("readonly")], queryPreview, definitions, form, { load });
  readonly.view.setProps({ editable: () => false });
  await vi.waitFor(() =>
    expect(readonly.view.dom.querySelector("[data-np-bound-source]")).not.toBeNull(),
  );
  const mirror = readonly.view.dom.querySelector<HTMLElement>("[data-np-bound-source]")!;
  expect(mirror.getAttribute("aria-readonly")).toBe("true");
  writeBoundText(mirror, "越权");
  expect(write).not.toHaveBeenCalled();
  expect(mirror.textContent).toBe("本文私有暂存");
  const savedContext = read.mock.calls.at(-1)![0];
  contentId = 2;
  expect(savedContext.getField("note")).toBeUndefined();
  contentId = 1;
  expect(savedContext.getField("note")).toBe("本文私有暂存");
  readonly.destroy();
  mounted.splice(mounted.indexOf(readonly), 1);
  expect(savedContext.getField("note")).toBeUndefined();
  let resolve!: (editor: BindingEditor) => void;
  const pending = mount([bound("removed")], queryPreview, definitions, form, {
    load: () =>
      new Promise((done) => {
        resolve = done;
      }),
  });
  const dom = pending.view.dom;
  const tree = pending.getTree();
  await flush();
  pending.destroy();
  mounted.splice(mounted.indexOf(pending), 1);
  resolve(module);
  await flush();
  expect(dom.querySelector("[data-np-bound-source]")).toBeNull();
  expect(tree.blocks[0]?.attrs?.text).toBe("作者 <strong>原文</strong>");
});
