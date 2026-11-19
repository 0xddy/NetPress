import {
  InspectorPanel,
  defineBlockEditor,
  type BlockEditorDefinition,
  type BlockEditProps,
  type BlockTree,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { render } from "preact";
import { useState } from "preact/hooks";
import { NodeSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas } from "../canvas/create";
import type { PluginSupport } from "../canvas/views";
import { BlockPanel } from "../inspector/BlockPanel";
import { docToTree } from "../serialize/json";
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

  it("三处插件回调的 hooks 与子组件异常局部隔离，正文保留且重开可以恢复", async () => {
    type Slot = "edit" | "inspector" | "toolbar";
    const calls = new Map<string, number>();
    let broken = true;
    function BrokenChild(): never {
      useState(0);
      throw new Error("子组件预览失败");
    }
    const callback = (slot: Slot) => (props: BlockEditProps<CardAttributes>) => {
      const [label] = useState(slot);
      const key = `${props.id}:${slot}`;
      calls.set(key, (calls.get(key) ?? 0) + 1);
      if (broken && props.id === slot) {
        if (slot === "edit") return <BrokenChild />;
        throw new Error(`${slot} 插槽失败`);
      }
      return (
        <button
          type="button"
          data-slot={label}
          data-id={props.id}
          onClick={() => props.setAttrs({ title: `${props.attrs.title}!` })}
        >
          {props.attrs.title}
        </button>
      );
    };
    const makeModule = () =>
      defineBlockEditor<CardAttributes>({
        edit: callback("edit"),
        inspector: callback("inspector"),
        toolbar: callback("toolbar"),
      });
    const module = makeModule();
    const plugins: PluginSupport = {
      preview,
      modules: createModuleRegistry(() => Promise.resolve({ default: module })),
      host: {
        apiBase: "/api/v1",
        csrf: { header: "X", token: "t" },
        locale: "zh-CN",
        user: { id: 1, name: "a", capabilities: [] },
        contentId: 3,
        contentType: "post",
      },
    };
    const tree: BlockTree = {
      v: 1,
      blocks: [
        ...["edit", "inspector", "toolbar", "healthy"].map((id) => ({
          id,
          type: CARD.name,
          attrs: { title: id, showMap: true },
        })),
        { id: "paragraph", type: "core/paragraph", attrs: { text: "相邻段落" } },
      ],
    };
    function open(support: PluginSupport) {
      const host = document.createElement("div");
      const panel = document.createElement("div");
      const bar = document.createElement("div");
      document.body.append(host, panel, bar);
      mounts.push(host, panel, bar);
      const canvas = createCanvas(host, {
        definitions: [...CORE_BLOCKS, CARD],
        plugins: support,
        tree,
      });
      const store = createStore(canvas, null);
      canvas.view.setProps({
        dispatchTransaction(tr) {
          canvas.view.updateState(canvas.view.state.apply(tr));
          store.notify(tr);
        },
      });
      render(<BlockPanel store={store} announce={() => {}} />, panel);
      render(<BlockToolbar store={store} container={host} announce={() => {}} />, bar);
      return {
        canvas,
        host,
        panel,
        bar,
        async select(index: number) {
          let pos = 0;
          for (let i = 0; i < index; i++) pos += canvas.view.state.doc.child(i).nodeSize;
          canvas.view.dispatch(
            canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, pos)),
          );
          await flush();
          await flush();
        },
        close() {
          render(null, panel);
          render(null, bar);
          canvas.destroy();
        },
      };
    }
    const first = open(plugins);
    try {
      await flush();
      await flush();
      expect(first.host.querySelectorAll(".npe-module-error")).toHaveLength(1);
      await first.select(1);
      expect(calls.get("inspector:inspector")).toBe(1);
      await first.select(2);
      expect(calls.get("toolbar:toolbar")).toBe(1);
      for (let i = 0; i < 3; i++) {
        const block = first.canvas.view.nodeDOM(i) as HTMLElement;
        expect(block.querySelectorAll(".npe-module-error")).toHaveLength(1);
        expect(block.querySelector('[role="alert"]')?.textContent?.trim()).toBe(
          "此区块遇到了一个错误，不能被预览。",
        );
      }
      expect(first.host.querySelectorAll(".npe-module-error")).toHaveLength(3);
      expect(first.host.textContent).not.toContain("子组件预览失败");
      expect(first.host.textContent).not.toContain("插槽失败");
      expect(first.panel.querySelector(".npe-module-error")).toBeNull();
      expect(first.bar.querySelector(".npe-module-error")).toBeNull();
      expect(first.panel.querySelector('input[type="text"]')).not.toBeNull();
      expect(first.bar.querySelectorAll("button").length).toBeGreaterThan(0);
      const frozen = new Map([...calls].filter(([key]) => !key.startsWith("healthy:")));
      const { view } = first.canvas;
      for (const i of [0, 1, 2, 0, 1, 2]) {
        await first.select(4);
        const block = view.nodeDOM(i) as HTMLElement;
        const warning = block.querySelector('[role="alert"]')!;
        const press = new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 0 });
        expect(warning.dispatchEvent(press)).toBe(false);
        expect(view.state.selection.eq(NodeSelection.create(view.state.doc, i))).toBe(true);
        await flush();
      }
      expect(new Map([...calls].filter(([key]) => !key.startsWith("healthy:")))).toEqual(frozen);
      await first.select(4);
      const adjacent = view.state.selection;
      const healthy = (view.nodeDOM(3) as HTMLElement).querySelector(".npe-plugin__edit")!;
      expect(healthy.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }))).toBe(true);
      expect(view.state.selection.eq(adjacent)).toBe(true);
      await first.select(3);
      for (const surface of [first.host, first.panel, first.bar]) {
        const button = surface.querySelector<HTMLButtonElement>('button[data-id="healthy"]');
        expect(button).not.toBeNull();
        button!.click();
        await flush();
      }
      expect(first.canvas.view.state.doc.child(3).attrs.title).toBe("healthy!!!");
      first.canvas.view.dispatch(first.canvas.view.state.tr.insertText("可编辑", 5));
      const saved = docToTree(first.canvas.codec, first.canvas.view.state.doc);
      expect(saved.blocks.slice(0, 3)).toEqual(tree.blocks.slice(0, 3));
      expect(saved.blocks[3]?.attrs?.title).toBe("healthy!!!");
      expect(saved.blocks[4]?.attrs?.text).toBe("可编辑相邻段落");
    } finally {
      first.close();
    }
    // 同一宿主、模块和区块 id 重开也会清理前次故障。
    broken = false;
    const reopened = open(plugins);
    try {
      await reopened.select(1);
      expect(reopened.host.querySelector(".npe-module-error")).toBeNull();
      expect(reopened.host.querySelectorAll("button[data-slot=edit]")).toHaveLength(4);
      expect(reopened.panel.querySelector('button[data-id="inspector"]')).not.toBeNull();
      await reopened.select(2);
      expect(reopened.bar.querySelector('button[data-id="toolbar"]')).not.toBeNull();
    } finally {
      reopened.close();
    }
    // 新编辑器使用新的模块实例，前一个编辑器的错误不串入。
    const fresh = open({
      ...plugins,
      modules: createModuleRegistry(() => Promise.resolve({ default: makeModule() })),
    });
    try {
      await flush();
      await fresh.select(0);
      expect(fresh.host.querySelector(".npe-module-error")).toBeNull();
      expect(fresh.host.querySelectorAll("button[data-slot=edit]")).toHaveLength(4);
      expect(fresh.panel.querySelector('button[data-id="edit"]')).not.toBeNull();
      expect(fresh.bar.querySelector('button[data-id="edit"]')).not.toBeNull();
    } finally {
      fresh.close();
    }
  });
});
