import {
  InspectorPanel,
  defineBlockEditor,
  type BlockEditorDefinition,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { render } from "preact";
import { NodeSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas } from "../canvas/create";
import type { PluginSupport } from "../canvas/views";
import { BlockPanel } from "../inspector/BlockPanel";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BlockToolbar } from "../toolbar/BlockToolbar";
import { createStore } from "../ui/store";
import { createModuleRegistry } from "./modules";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

afterEach(() => {
  for (const el of mounts) {
    render(null, el);
    el.remove();
  }
  mounts = [];
});

const CARD: BlockDefinition = {
  name: "acme/card",
  title: "活动卡片",
  category: "widgets",
  icon: "calendar",
  attributes: {
    showMap: { type: "boolean", title: "显示地图", default: false },
    title: { type: "string", title: "卡片标题", default: "活动" },
  },
  content: { kind: "none" },
  pluginId: "acme",
  editor: "/_plugins/acme/1.0.0/admin/card.js",
};

const preview: PreviewClient = {
  render: () => Promise.resolve({ html: "<p>预览</p>", cacheTags: [] }),
};

type CardAttributes = { showMap: boolean; title: string };

async function setup(autoInspector: BlockEditorDefinition<CardAttributes>["autoInspector"]) {
  const editor = defineBlockEditor<CardAttributes>({
    edit: ({ preview: p }) => <>{p()}</>,
    inspector: ({ attrs }) => (
      <InspectorPanel title="插件面板">地图：{attrs.showMap ? "开" : "关"}</InspectorPanel>
    ),
    toolbar: ({ setAttrs, attrs }) => (
      <button
        type="button"
        class="np-btn np-btn--sm"
        onClick={() => setAttrs({ showMap: !attrs.showMap })}
      >
        切换地图
      </button>
    ),
    autoInspector,
  });
  const plugins: PluginSupport = {
    preview,
    modules: createModuleRegistry(() => Promise.resolve({ default: editor })),
    host: {
      apiBase: "/api/v1",
      csrf: { header: "X", token: "t" },
      locale: "zh-CN",
      user: { id: 1, name: "a", capabilities: [] },
      contentId: 3,
      contentType: "post",
    },
  };
  const host = document.createElement("div");
  const panel = document.createElement("div");
  const bar = document.createElement("div");
  document.body.append(host, panel, bar);
  mounts.push(host, panel, bar);
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, CARD],
    plugins,
    tree: { v: 1, blocks: [{ id: "x", type: "acme/card" }] },
  });
  const store = createStore(canvas, null);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
  );
  render(<BlockPanel store={store} announce={() => {}} />, panel);
  render(<BlockToolbar store={store} container={host} announce={() => {}} />, bar);
  await flush();
  await flush();
  return { canvas, panel, bar };
}

describe("编辑模块的检查器与工具栏插槽", () => {
  it("模块的 inspector 排在自动生成的那组后面；toolbar 的按钮进工具栏并能改属性", async () => {
    const { panel, bar, canvas } = await setup(true);
    const boxes = [...panel.querySelectorAll("details summary")].map((s) => s.textContent?.trim());
    expect(boxes[0]).toBe("活动卡片");
    expect(boxes).toContain("插件面板");
    expect(panel.querySelector(".npe-insp__module")?.textContent).toContain("地图：关");
    expect(panel.querySelector(".npe-insp__title strong")?.textContent).toBe("活动卡片");

    const button = [...bar.querySelectorAll("button")].find((b) => b.textContent === "切换地图")!;
    expect(button).toBeDefined();
    button.click();
    await flush();
    expect(canvas.view.state.doc.child(0).attrs.showMap).toBe(true);
    expect(panel.querySelector(".npe-insp__module")?.textContent).toContain("地图：开");
  });

  it.each([false, { showMap: false, title: false }] as const)(
    "autoInspector 关闭整组或排除所有属性时只剩模块自己的面板：%j",
    async (autoInspector) => {
      const { panel } = await setup(autoInspector);
      const boxes = [...panel.querySelectorAll("details summary")].map((s) =>
        s.textContent?.trim(),
      );
      expect(boxes).not.toContain("活动卡片");
      expect(boxes).toContain("插件面板");
    },
  );

  it.each([{ showMap: false }, { showMap: false, title: true }] as const)(
    "只隐藏指定属性，未列出或显式开启的属性仍可编辑：%j",
    async (autoInspector) => {
      const { panel, bar, canvas } = await setup(autoInspector);
      const boxes = [...panel.querySelectorAll("details summary")].map((s) =>
        s.textContent?.trim(),
      );
      expect(boxes[0]).toBe("活动卡片");
      expect(boxes).toContain("插件面板");
      expect(panel.textContent).not.toContain("显示地图");
      expect(panel.querySelector('input[type="checkbox"]')).toBeNull();
      const title = panel.querySelector<HTMLInputElement>('input[type="text"]')!;
      expect(title).not.toBeNull();
      expect(title.value).toBe("活动");
      title.value = "新活动";
      title.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(canvas.view.state.doc.child(0).attrs.title).toBe("新活动");
      expect(canvas.view.state.doc.child(0).attrs.showMap).toBe(false);

      const button = [...bar.querySelectorAll("button")].find((b) => b.textContent === "切换地图")!;
      button.click();
      await flush();
      expect(canvas.view.state.doc.child(0).attrs.showMap).toBe(true);
      expect(panel.querySelector(".npe-insp__module")?.textContent).toContain("地图：开");
    },
  );
});
