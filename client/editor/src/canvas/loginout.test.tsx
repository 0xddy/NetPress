import { __, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { buildCatalog } from "../inserter/catalog";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("登录区块整场景：固定只读登出预览、两项设置复位、样式保留与绑定只读约束", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const offlineMount = document.body.appendChild(document.createElement("div"));
  const host = { apiBase: "/api/loginout", csrf: { header: "X", token: "t" }, locale: "zh-CN", contentId: 3, contentType: "post", user: { id: 0, name: "", capabilities: [] } };
  const preview = vi.fn(async (_block: Block): Promise<PreviewResult> => ({
    html: `<div class="np-block-loginout logged-in"><a href="#login-pseudo-link">${__("PostCommentsForm.LogOut")}</a></div>`, styles: [], cacheTags: [],
  }));
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "login", type: "core/loginout", attrs: { future: { kept: true }, elements: { link: { color: { text: "#123456" } } }, backgroundColor: "red", lock: { move: true, remove: true } } },
    { id: "bound", type: "core/loginout", bindings: { displayLoginAsForm: { source: "test", args: {} } } },
  ] }, plugins: { host, preview: { render: preview, getContext: () => host }, modules: createModuleRegistry() } });
  const offline = createCanvas(offlineMount, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "offline", type: "core/loginout", attrs: { displayLoginAsForm: true, redirectToCurrent: false, className: '"><script>bad()</script>' } },
  ] } });
  const store = createStore(canvas, { ...host, page: { url: "/", title: "编辑", pluginId: "core" } });
  const view = canvas.view;
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const flush = async (ms = 0) => { await act(() => new Promise(resolve => setTimeout(resolve, ms))); };
  const found = (id = "login") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const select = async (id = "login") => {
    await act(() => {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
      render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar);
    });
    await flush();
  };
  const click = async (element: HTMLElement | undefined | null) => { expect(element).toBeTruthy(); await act(() => element!.click()); await flush(); };
  const toggle = (key: string) => sidebar.querySelector<HTMLInputElement>(`[id$="-${key}"]`);
  const menu = async (label: string) => {
    await click(sidebar.querySelector<HTMLButtonElement>(".npe-query__heading button"));
    await click(Array.from(document.querySelectorAll<HTMLElement>('[role="menuitem"], [role="menuitemcheckbox"]')).find(item => item.textContent?.includes(label)));
  };
  const assertPreview = (container: HTMLElement) => {
    expect(container.querySelector(".np-block-loginout.logged-in")?.tagName).toBe("DIV");
    expect(container.querySelector('a[href="#login-pseudo-link"]')?.textContent).toBe(__("PostCommentsForm.LogOut"));
    expect(container.querySelector('form, input, textarea, [contenteditable="true"], script')).toBeNull();
  };
  try {
    const definition = CORE_BLOCKS.find(item => item.name === "core/loginout")!;
    expect(definition.supports).toMatchObject({ textColor: false, anchor: true, backgroundColor: true, fontFamily: true });
    expect(definition.attributes).not.toHaveProperty("textAlign");
    expect(definition.supports?.align).toBeUndefined();
    expect(definition.variations).toBeUndefined();
    expect(buildCatalog(CORE_BLOCKS).filter(item => item.definition === definition)).toHaveLength(1);
    await select();
    assertPreview(root()); assertPreview(offlineMount.querySelector<HTMLElement>('[data-block="core/loginout"]')!);
    expect(root().querySelector("a")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
    expect(sidebar.querySelectorAll('[role="tab"]')).toHaveLength(2);
    expect(sidebar.querySelectorAll('input[type="checkbox"]')).toHaveLength(2);
    expect(toggle("displayLoginAsForm")?.checked).toBe(false);
    expect(toggle("redirectToCurrent")?.checked).toBe(true);
    expect(toolbar.querySelector('[aria-label="Text alignment"]')).toBeNull();
    await click(toggle("displayLoginAsForm"));
    await click(toggle("redirectToCurrent"));
    await flush(330);
    expect(found().node.attrs).toMatchObject({ displayLoginAsForm: true, redirectToCurrent: false });
    assertPreview(root());
    expect(preview.mock.calls.some(([block]) => block.attrs?.displayLoginAsForm === true && block.attrs.redirectToCurrent === false)).toBe(true);
    await menu(__("Loginout.DisplayAsForm"));
    expect(found().node.attrs.displayLoginAsForm).toBe(false);
    expect(toggle("displayLoginAsForm")).toBeNull();
    await menu(__("Loginout.DisplayAsForm"));
    await click(toggle("displayLoginAsForm"));
    await menu(__("GallerySettings.ResetAll"));
    expect(found().node.attrs).toMatchObject({ displayLoginAsForm: false, redirectToCurrent: true });
    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
    expect(found().node.attrs).toMatchObject({ displayLoginAsForm: true, redirectToCurrent: false });
    await click(sidebar.querySelector<HTMLElement>('[role="tab"][id$="-styles"]'));
    expect(toggle("displayLoginAsForm")).toBeNull();
    expect(sidebar.querySelector('[role="tabpanel"]')?.textContent).toContain(__("BlockPanel.Typography"));
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({ future: { kept: true }, elements: { link: { color: { text: "#123456" } } }, backgroundColor: "red", lock: { move: true, remove: true } });
    await select("bound");
    expect(toggle("displayLoginAsForm")?.disabled).toBe(true);
    expect(toggle("redirectToCurrent")?.disabled).toBe(false);
    view.setProps({ editable: () => false });
    await select();
    expect(toggle("displayLoginAsForm")?.disabled).toBe(true);
    expect(toggle("redirectToCurrent")?.disabled).toBe(true);
    expect(canvas.getTree().blocks[1]!.bindings?.displayLoginAsForm?.source).toBe("test");
  } finally {
    render(null, sidebar); render(null, toolbar); canvas.destroy(); offline.destroy();
    mount.remove(); sidebar.remove(); toolbar.remove(); offlineMount.remove();
  }
});
