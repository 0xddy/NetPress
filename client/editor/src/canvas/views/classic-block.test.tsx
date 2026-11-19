import { afterEach, expect, it, vi } from "vitest";
import { DOMSerializer, Schema } from "prosemirror-model";
import { EditorState, NodeSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { history, undo } from "prosemirror-history";
import { CLASSIC_EDIT_EVENT, classicView } from "./classic-block";
import { nullMediaService } from "../../media/service";
import { parsePreservedHtml, serializeHtml } from "../../classic/html";
import { schema as classicSchema } from "../../classic/schema";
import { __, nullPreviewClient } from "@netpress/editor-sdk";
import { createModuleRegistry } from "../../plugins/modules";
import { htmlView } from "./html-block";
import { HTML_EDIT_EVENT } from "./types";
import { htmlEditingBlocked, parseContent, serializeContent } from "../../media/html-code";
import { sandboxDocument } from "../../media/HtmlSandbox";

const schema = new Schema({
  nodes: {
    doc: { content: "block+" },
    text: { group: "inline" },
    classic: {
      group: "block",
      atom: true,
      attrs: {
        id: { default: "" },
        html: { default: "" },
        metadata: { default: null },
        npBindings: { default: null },
      },
      toDOM: () => ["div"],
    },
    html: {
      group: "block",
      atom: true,
      attrs: {
        id: { default: "" },
        html: { default: "" },
        metadata: { default: null },
        npBindings: { default: null },
        lock: { default: null },
      },
      toDOM: () => ["div"],
    },
    container: {
      group: "block",
      content: "block+",
      attrs: { lock: { default: null }, templateLock: { default: null } },
      toDOM: () => ["div", 0],
    },
  },
});
let view: EditorView | undefined;
afterEach(() => {
  view?.destroy();
  document.body.replaceChildren();
  vi.unstubAllGlobals();
});

it("空经典区块的画布按钮可聚焦，取消后回到入口，绑定后不可编辑", () => {
  vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(JSON.stringify({ colors: [] }))));
  const events = new EventTarget();
  const empty = schema.nodes.classic!.create({ id: "empty" });
  const existing = schema.nodes.classic!.create({ id: "existing", html: "<p>已有正文</p>" });
  view = new EditorView(document.body.appendChild(document.createElement("div")), {
    state: EditorState.create({ doc: schema.nodes.doc!.create(null, [existing, empty]) }),
    nodeViews: { classic: classicView({ events, announce: vi.fn(), media: nullMediaService }) },
  });
  const block = view.dom.querySelector('[data-block-id="empty"]')!;
  const edit = block.querySelector("button")!;
  expect(edit.textContent).toBe(__("ClassicBlock.EditContents"));
  edit.focus();
  expect(document.activeElement).toBe(edit);
  edit.click();
  expect(view.state.selection).toBeInstanceOf(NodeSelection);
  expect(view.state.selection.from).toBe(existing.nodeSize);
  const dialog = document.querySelector('[role="dialog"]')!;
  expect(dialog.contains(document.activeElement)).toBe(true);
  [...dialog.querySelectorAll("button")]
    .find((button) => button.textContent === __("Common.Cancel"))!
    .click();
  expect(document.querySelector('[role="dialog"]')).toBeNull();
  expect(document.activeElement).toBe(edit);
  expect(view.state.doc.lastChild).toBe(empty);
  expect(
    view.dom.querySelector('[data-block-id="existing"] .npe-classic__preview p')?.textContent,
  ).toBe("已有正文");

  view.dispatch(
    view.state.tr.setNodeAttribute(existing.nodeSize, "npBindings", { html: { source: "test" } }),
  );
  expect(edit.disabled).toBe(true);
  events.dispatchEvent(new CustomEvent(CLASSIC_EDIT_EVENT, { detail: { id: "empty" } }));
  expect(document.querySelector('[role="dialog"]')).toBeNull();
});

it("经典草稿取消、原样保存和并发变更不覆盖画布；保存一次可撤销，预览不激活旧 HTML", async () => {
  const html =
    '<p>旧文</p><p data-keep="yes">其它<!--保留--></p><img src=x onerror="window.bad=true"><a href="javascript:alert(1)">坏链接</a><meta http-equiv="refresh" content="0;url=https://evil.example"><script>window.bad=true</script>';
  const events = new EventTarget();
  vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(JSON.stringify({ colors: [] }))));
  const announce = vi.fn();
  const node = schema.nodes["classic"]!.create({
    id: "classic1",
    html,
    metadata: { name: "旧内容" },
  });
  view = new EditorView(document.body.appendChild(document.createElement("div")), {
    state: EditorState.create({
      doc: schema.nodes["doc"]!.create(null, [
        node,
        schema.nodes["classic"]!.create({ id: "neighbor" }),
      ]),
      plugins: [history()],
    }),
    nodeViews: { classic: classicView({ events, announce, media: nullMediaService }) },
  });
  const open = () =>
    events.dispatchEvent(new CustomEvent(CLASSIC_EDIT_EVENT, { detail: { id: "classic1" } }));
  const click = (text: string) => {
    const button = [...document.querySelectorAll<HTMLButtonElement>("[role=dialog] button")].find(
      (item) => item.textContent === __(text),
    )!;
    button.click();
  };
  const preview = document.querySelector(".npe-classic__preview")!;
  expect(preview.querySelector("img")?.hasAttribute("onerror")).toBe(false);
  expect(preview.querySelector("[data-keep]")).toBeNull();
  expect(preview.querySelector("script, meta, a[href], [onerror]")).toBeNull();
  open();
  expect(document.querySelector("[role=dialog]")?.getAttribute("aria-label")).toBe(
    __("Classic.Editor"),
  );
  click("Common.Cancel");
  expect(view.state.doc.firstChild).toBe(node);
  open();
  click("Common.Save");
  expect(view.state.doc.firstChild).toBe(node);
  expect(undo(view.state)).toBe(false);
  open();
  const content = document.querySelector(".npe-classic-dialog .npc-content p")!;
  content.textContent = "新正文";
  content.dispatchEvent(new Event("input", { bubbles: true }));
  await vi.waitFor(() =>
    expect(document.querySelector<HTMLTextAreaElement>(".npc-area")!.value).toContain("新正文"),
  );
  click("Common.Save");
  expect(view.state.doc.firstChild?.attrs["html"]).toContain("新正文");
  expect(view.state.doc.firstChild?.attrs["html"]).toMatch(/^<p>新正文<\/p>\n/);
  expect(view.state.doc.firstChild?.attrs["metadata"]).toEqual({ name: "旧内容" });
  expect(view.state.doc.nodeAt(view.state.selection.from)?.attrs.id).toBe("classic1");
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(view.state.doc.firstChild?.attrs["html"]).toBe(html);
  open();
  view.dispatch(view.state.tr.setNodeMarkup(0, undefined, { ...node.attrs, html: "并发版本" }));
  click("Common.Save");
  expect(view.state.doc.firstChild?.attrs["html"]).toBe("并发版本");
  expect(announce).toHaveBeenCalledWith(__("Classic.ContentChanged"));
  expect(document.querySelector("[role=dialog]")).not.toBeNull();
  click("Common.Cancel");

  // 自定义 HTML 走独立 srcdoc 与本地代码草稿，取消、切页签和全屏均不写正文。
  view.destroy();
  const customHtml =
    '<style data-wp-block-html="css">p { color: red; }</style><script data-wp-block-html="js">window.bad=true</script><p data-keep="yes">HTML正文</p>';
  const htmlNode = schema.nodes.html!.create({
    id: "html1",
    html: customHtml,
    metadata: { name: "保留" },
  });
  const setupHtml = (unfiltered: boolean) => {
    view?.destroy();
    view = new EditorView(document.body.appendChild(document.createElement("div")), {
      state: EditorState.create({
        doc: schema.nodes.doc!.create(null, [htmlNode]),
        plugins: [history()],
      }),
      nodeViews: {
        html: htmlView({
          events,
          announce,
          media: nullMediaService,
          plugins: {
            preview: {
              ...nullPreviewClient,
              getContext: () => ({ contentId: 1, contentType: "post" }),
            },
            modules: createModuleRegistry(),
            host: {
              apiBase: "/api",
              csrf: { header: "x-csrf", token: "secret" },
              locale: "en",
              user: { id: 1, name: "test", capabilities: unfiltered ? ["html:unfiltered"] : [] },
              contentId: 1,
              contentType: "post",
            },
          },
        }),
      },
    });
  };
  setupHtml(true);
  const openHtml = () =>
    events.dispatchEvent(new CustomEvent(HTML_EDIT_EVENT, { detail: { pos: 0 } }));
  const iframe = document.querySelector<HTMLIFrameElement>(".npe-html iframe")!;
  expect(iframe.getAttribute("sandbox")).toBe("allow-scripts");
  expect(iframe.getAttribute("referrerpolicy")).toBe("no-referrer");
  expect(iframe.srcdoc).toContain('data-keep="yes"');
  window.dispatchEvent(
    new MessageEvent("message", { source: window, data: { type: "npe:html-resize", height: 888 } }),
  );
  expect(iframe.height).toBe("100");
  window.dispatchEvent(
    new MessageEvent("message", {
      source: iframe.contentWindow,
      data: { type: "npe:html-resize", height: -1 },
    }),
  );
  expect(iframe.height).toBe("100");
  window.dispatchEvent(
    new MessageEvent("message", {
      source: iframe.contentWindow,
      data: { type: "npe:html-resize", height: 220 },
    }),
  );
  await vi.waitFor(() => expect(iframe.height).toBe("220"));
  expect(document.querySelector(".npe-html script, .npe-html p[data-keep]")).toBeNull();
  const htmlTrigger = document.querySelector<HTMLButtonElement>(".npe-html button")!;
  htmlTrigger.click();
  expect(document.querySelectorAll('[role="tab"]')).toHaveLength(3);
  document.querySelector<HTMLButtonElement>('[role="tab"][aria-selected="false"]')!.click();
  await vi.waitFor(() =>
    expect(document.querySelector('[role="tab"][aria-selected="true"]')?.textContent).toBe("CSS"),
  );
  document
    .querySelector<HTMLButtonElement>(`[aria-label="${__("Html.ToggleFullscreen")}"]`)
    ?.click();
  expect(undo(view!.state)).toBe(false);
  document
    .querySelector(".npe-c-modal")!
    .dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
  expect(document.querySelector('[role="dialog"]')).not.toBeNull();
  const cssArea = document.querySelector<HTMLTextAreaElement>('.npe-html-dialog textarea[aria-label="CSS"]')!;
  cssArea.value = "p { color: blue; }";
  cssArea.dispatchEvent(new Event("input", { bubbles: true }));
  document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await vi.waitFor(() => expect(document.querySelector('[role="dialog"]')).toBeNull());
  expect(document.activeElement).toBe(htmlTrigger);
  expect(view!.state.doc.firstChild).toBe(htmlNode);
  openHtml();
  const htmlArea = document.querySelector<HTMLTextAreaElement>(
    '.npe-html-dialog textarea[aria-label="HTML"]',
  )!;
  htmlArea.value = '<p data-keep="yes">新HTML</p>';
  htmlArea.dispatchEvent(new Event("input", { bubbles: true }));
  await vi.waitFor(() =>
    expect(document.querySelector<HTMLIFrameElement>(".npe-html-dialog iframe")!.srcdoc).toContain(
      "新HTML",
    ),
  );
  click("Html.Update");
  expect(view!.state.doc.firstChild?.attrs.html).toContain("新HTML");
  expect(view!.state.doc.firstChild?.attrs.metadata).toEqual({ name: "保留" });
  expect(undo(view!.state, view!.dispatch)).toBe(true);
  expect(view!.state.doc.firstChild?.attrs.html).toBe(customHtml);
  expect(undo(view!.state)).toBe(false);
  openHtml();
  view!.dispatch(view!.state.tr.setNodeAttribute(0, "html", "并发HTML"));
  click("Html.Update");
  expect(view!.state.doc.firstChild?.attrs.html).toBe("并发HTML");
  expect(announce).toHaveBeenCalledWith(__("Html.ContentChanged"));
  click("Common.Cancel");
  setupHtml(false);
  openHtml();
  expect(document.querySelectorAll('[role="tab"]')).toHaveLength(1);
  expect(document.querySelector('[role="status"]')?.textContent).toBe(__("Html.RestrictedContent"));
  expect(document.querySelector<HTMLIFrameElement>(".npe-html-dialog iframe")!.srcdoc).toContain(
    "window.bad=true",
  );
  click("Html.Update");
  expect(view!.state.doc.firstChild?.attrs.html).toBe('<p data-keep="yes">HTML正文</p>');
  view!.dispatch(view!.state.tr.setNodeAttribute(0, "npBindings", { html: { source: "test" } }));
  openHtml();
  expect(document.querySelector('[role="dialog"]')).toBeNull();
  expect(htmlEditingBlocked(view!.state.doc, 0)).toBe(true);
  setupHtml(true);
  view!.setProps({ editable: () => false });
  openHtml();
  expect(document.querySelector('[role="dialog"]')).toBeNull();
  view!.setProps({ editable: () => true });
  openHtml();
  view!.destroy();
  expect(document.querySelector('[role="dialog"]')).toBeNull();
});

it("编辑支持的文字仍保留相邻 HTML 属性、未知元素和注释，序列化不会挂载原始脚本", () => {
  const source =
    '<p>可编辑</p><p data-extra="keep">其它<!--注释--><custom-tag title="保留">未知</custom-tag></p><script>window.bad=true</script>';
  const doc = parsePreservedHtml(source);
  const state = EditorState.create({ doc });
  const edited = state.apply(state.tr.insertText("新", 1)).doc;
  const serialized = serializeHtml(edited);
  expect(edited.firstChild?.type).toBe(classicSchema.nodes["paragraph"]);
  expect(serialized).toContain("新可编辑");
  expect(serialized).toContain(
    '<p data-extra="keep">其它<!--注释--><custom-tag title="保留">未知</custom-tag></p>',
  );
  expect(serialized).toContain("<script>window.bad=true</script>");
  expect(document.querySelector("custom-tag, script")).toBeNull();
  const standalone = document.createElement("div");
  standalone.append(DOMSerializer.fromSchema(classicSchema).serializeFragment(doc.content));
  expect(standalone.querySelector("script, [onerror], [onclick], meta, a[href]")).toBeNull();
  expect(serializeHtml(doc)).toContain("<script>window.bad=true</script>");
  const custom = parseContent(
    '<style data-wp-block-html="css"> a{} </style><style data-wp-block-html="css">b{}</style><script data-wp-block-html="js"> go(); </script><p data-extra="yes"><!--保留-->内容</p>',
  );
  expect(custom).toEqual({
    css: "a{}",
    js: "go();",
    html: '<style data-wp-block-html="css">b{}</style><p data-extra="yes"><!--保留-->内容</p>',
  });
  expect(serializeContent(custom)).toBe(
    '<style data-wp-block-html="css">\na{}\n</style>\n\n<script data-wp-block-html="js">\ngo();\n</script>\n\n<style data-wp-block-html="css">b{}</style><p data-extra="yes"><!--保留-->内容</p>',
  );
  const nonceSource = document.createElement("script");
  nonceSource.nonce = "preview-only";
  document.head.append(nonceSource);
  const sandbox = sandboxDocument(
    "<style>p{color:red}</style><script>window.bad=true</script><p>隔离</p>",
  );
  expect(sandbox).toContain('nonce="preview-only"');
  expect(document.querySelector("p")?.textContent).not.toBe("隔离");
  nonceSource.remove();
  const htmlNode = schema.nodes.html!.create({ id: "nested", html: "<p>正文</p>" });
  const nested = (attrs: Record<string, unknown>) =>
    schema.nodes.doc!.create(null, schema.nodes.container!.create(attrs, htmlNode));
  expect(htmlEditingBlocked(nested({ lock: { editing: true } }), 1)).toBe(true);
  expect(htmlEditingBlocked(nested({ templateLock: "contentOnly" }), 1)).toBe(true);
  expect(
    htmlEditingBlocked(nested({ templateLock: "all", lock: { move: true, remove: true } }), 1),
  ).toBe(false);
});
