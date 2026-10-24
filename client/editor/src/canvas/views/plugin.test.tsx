import {
  InspectorPanel,
  ToggleControl,
  defineBlockEditor,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { NodeSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createModuleRegistry } from "../../plugins/modules";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createCanvas } from "../create";
import type { PluginSupport } from "./types";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let hosts: HTMLElement[] = [];

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

const CARD: BlockDefinition = {
  name: "acme/card",
  title: "活动卡片",
  category: "widgets",
  icon: "calendar",
  attributes: {
    event: { type: "ref", title: "活动", to: "content:event" },
    showMap: { type: "boolean", title: "显示地图", default: false },
  },
  content: { kind: "none" },
  pluginId: "acme",
};

function support(options: {
  readonly html?: (attrs: Record<string, unknown>) => string;
  readonly importer?: (url: string) => Promise<unknown>;
}): PluginSupport {
  const preview: PreviewClient = {
    render: (block) =>
      Promise.resolve({
        html: (options.html ?? (() => "<p>预览</p>"))(block.attrs ?? {}),
        cacheTags: [],
      }),
  };
  return {
    preview,
    modules: createModuleRegistry(options.importer ?? (() => Promise.reject(new Error("no")))),
    host: {
      apiBase: "/api/v1",
      csrf: { header: "X", token: "t" },
      locale: "zh-CN",
      user: { id: 1, name: "a", capabilities: [] },
      contentId: null,
      contentType: "post",
    },
  };
}

function setup(
  definition: BlockDefinition,
  plugins: PluginSupport | undefined,
  attrs: Record<string, unknown> = {},
) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, definition],
    plugins,
    tree: {
      v: 1,
      blocks: [
        { id: "x", type: definition.name, attrs },
        { id: "p", type: "core/paragraph", attrs: { text: "后" } },
      ],
    },
  });
  return { canvas, view: canvas.view, block: host.querySelector<HTMLElement>(".npe-plugin")! };
}

describe("插件区块的节点视图", () => {
  it("没有宿主：静态占位", () => {
    const { block } = setup(CARD, undefined);
    expect(block.dataset.state).toBe("static");
    expect(block.textContent).toContain("活动卡片");
    expect(block.querySelector(".npe-plugin__tag")?.textContent).toBe("活动卡片 · 插件");
  });

  it("没有编辑模块：服务端预览；改属性重渲染；点预览选中整块", async () => {
    const plugins = support({
      html: (attrs) => (attrs.event ? `<b>活动 ${String(attrs.event)}</b>` : ""),
    });
    const { block, view } = setup(CARD, plugins);
    expect(block.dataset.state).toBe("preview");
    await flush();
    expect(block.textContent).toContain("活动卡片还没有内容");
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.child(0).attrs, event: 5 }),
    );
    // 改属性后的重渲染要等防抖（300 ms）
    await new Promise((resolve) => setTimeout(resolve, 350));
    expect(view.dom.querySelector(".npe-plugin b")?.textContent).toBe("活动 5");
    view.dom
      .querySelector(".npe-plugin__body")!
      .dispatchEvent(new MouseEvent("mousedown", { bubbles: true, button: 0 }));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(view.state.selection.from).toBe(0);
  });

  it("有编辑模块：动态取回后画模块的 edit，setAttrs 改节点属性，选中态传给模块", async () => {
    const editor = defineBlockEditor<{ showMap: boolean }>({
      edit: ({ attrs, setAttrs, selected }) => (
        <div class="card">
          <span class="sel">{selected ? "选中" : "没选"}</span>
          <ToggleControl
            id="m"
            label="显示地图"
            value={attrs.showMap}
            onChange={(v) => setAttrs({ showMap: v })}
          />
        </div>
      ),
      inspector: () => <InspectorPanel title="插件">x</InspectorPanel>,
    });
    const plugins = support({ importer: () => Promise.resolve({ default: editor }) });
    const withModule = { ...CARD, editor: "/_plugins/acme/1.0.0/admin/card.js" };
    const { block, view } = setup(withModule, plugins);
    expect(block.dataset.state).toBe("loading");
    await flush();
    expect(block.dataset.state).toBe("module");
    expect(block.querySelector(".sel")?.textContent).toBe("没选");
    const toggle = block.querySelector<HTMLInputElement>("input[type=checkbox]")!;
    toggle.checked = true;
    toggle.dispatchEvent(new Event("change", { bubbles: true }));
    expect(view.state.doc.child(0).attrs.showMap).toBe(true);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    await flush();
    expect(view.dom.querySelector(".npe-plugin .sel")?.textContent).toBe("选中");
    expect(
      view.dom.querySelector(".npe-plugin")?.classList.contains("ProseMirror-selectednode"),
    ).toBe(true);
  });
});
