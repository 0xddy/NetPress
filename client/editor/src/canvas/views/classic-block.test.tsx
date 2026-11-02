import { afterEach, expect, it, vi } from "vitest";
import { DOMSerializer, Schema } from "prosemirror-model";
import { EditorState } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { history, undo } from "prosemirror-history";
import { CLASSIC_EDIT_EVENT, classicView } from "./classic-block";
import { nullMediaService } from "../../media/service";
import { parsePreservedHtml, serializeHtml } from "../../classic/html";
import { schema as classicSchema } from "../../classic/schema";
import { __ } from "@netpress/editor-sdk";

const schema = new Schema({
  nodes: {
    doc: { content: "block+" },
    text: { group: "inline" },
    classic: {
      group: "block",
      atom: true,
      attrs: { id: { default: "" }, html: { default: "" }, metadata: { default: null } },
      toDOM: () => ["div"],
    },
  },
});
let view: EditorView | undefined;
afterEach(() => {
  view?.destroy();
  document.body.replaceChildren();
  vi.unstubAllGlobals();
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
});
