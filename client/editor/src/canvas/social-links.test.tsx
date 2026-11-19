import { GroupAppender } from "../inserter/GroupAppender";
import { __, SOCIAL_LINK_SERVICES, hasWpIcon, WpIcon } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo, redo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { duplicateBlocks, removeBlocks } from "./blocks";
import { BINDINGS_ATTR } from "../schema/schema";

it("社交图标集中场景：真实父子树、品牌、设置、链接、历史、锁与保存重开", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const appenderMount = document.body.appendChild(document.createElement("div"));
  const announce = vi.fn();
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    announce,
    tree: {
      v: 1,
      blocks: [
        {
          id: "social",
          type: "core/social-links",
          children: [
            { id: "wp", type: "core/social-link", attrs: { service: "wordpress" } },
            {
              id: "telegram",
              type: "core/social-link",
              attrs: { service: "telegram", url: "t.me/example" },
            },
            {
              id: "unknown",
              type: "core/social-link",
              attrs: { service: "future", url: "example.org" },
            },
          ],
        },
        { id: "empty", type: "core/social-links" },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
  });
  const view = canvas.view,
    store = createStore(canvas, null);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "social") => findById(view.state.doc, id)!;
  const root = (id = "social") => view.nodeDOM(found(id).pos) as HTMLElement;
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  };
  const select = async (id = "social") => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
    await flush();
  };
  const patch = async (id: string, key: string, value: unknown) => {
    act(() =>
      view.dispatch(
        view.state.tr.setNodeAttribute(found(id).pos, key, value).setMeta("addToHistory", false),
      ),
    );
    await flush();
  };
  const click = async (container: ParentNode, label: string) => {
    const button = [...container.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) => item.getAttribute("aria-label") === label || item.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => button!.click());
    await flush();
  };
  const field = () => root("wp").querySelector<HTMLInputElement>("input")!;
  try {
    act(() => {
      render(
        <GroupAppender store={store} announce={announce} onBrowseAll={vi.fn()} />,
        appenderMount,
      );
      render(<BlockPanel store={store} announce={announce} variant="sidebar" />, sidebar);
      render(<BlockTools store={store} container={mount} announce={announce} />, toolbar);
    });
    await select();
    expect(root().tagName).toBe("UL");
    expect(root().querySelectorAll(":scope > li.wp-social-link")).toHaveLength(3);
    expect(found("empty").node.childCount).toBe(0);
    expect(SOCIAL_LINK_SERVICES).toHaveLength(48);
    expect(SOCIAL_LINK_SERVICES.every((item) => hasWpIcon(item.icon))).toBe(true);
    expect(SOCIAL_LINK_SERVICES.some((item) => item.name === "google")).toBe(true);
    expect(SOCIAL_LINK_SERVICES.some((item) => String(item.name) === "share")).toBe(false);
    expect(root("telegram").querySelector("svg")?.getAttribute("viewBox")).toBe("0 0 128 128");
    const fallback = document.createElement("div");
    render(<WpIcon name="social:chain" />, fallback);
    expect(root("unknown").querySelector("svg")?.outerHTML).toBe(
      fallback.querySelector("svg")?.outerHTML,
    );
    render(null, fallback);
    const toggle = sidebar.querySelector<HTMLInputElement>('[id$="-showLabels"]')!;
    expect(toggle).toBeTruthy();
    act(() => toggle.click());
    await flush();
    expect(found().node.attrs.showLabels).toBe(true);
    expect(root().classList.contains("has-visible-labels")).toBe(true);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.showLabels).toBe(false);
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.showLabels).toBe(true);
    const newTab = sidebar.querySelector<HTMLInputElement>('[id$="-openInNewTab"]')!;
    act(() => newTab.click());
    await flush();
    expect(found().node.attrs.openInNewTab).toBe(true);
    const size = sidebar.querySelector<HTMLSelectElement>('[id$="-size"]')!;
    act(() => {
      size.value = "has-large-icon-size";
      size.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await flush();
    expect(root().classList.contains("has-large-icon-size")).toBe(true);
    const orientation = sidebar.querySelector<HTMLInputElement>(
      'input[name$="-orientation"][value="vertical"]',
    )!;
    act(() => {
      orientation.click();
    });
    await flush();
    expect(root().style.flexDirection).toBe("column");
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(root().style.flexDirection).toBe("row");
    await patch("social", "iconColorValue", "#123456");
    expect(root("wp").style.color).toBe("rgb(18, 52, 86)");
    await patch("social", "iconBackgroundColor", "brand");
    await patch("social", "customIconBackgroundColor", "#abcdef");
    await patch("social", "iconBackgroundColorValue", "#abcdef");
    const background = () =>
      Object.fromEntries(
        ["iconBackgroundColor", "customIconBackgroundColor", "iconBackgroundColorValue"].map(
          (key) => [key, found().node.attrs[key]],
        ),
      );
    const expectedBackground = {
      iconBackgroundColor: "brand",
      customIconBackgroundColor: "#abcdef",
      iconBackgroundColorValue: "#abcdef",
    };
    const clearedBackground = {
      iconBackgroundColor: null,
      customIconBackgroundColor: null,
      iconBackgroundColorValue: null,
    };
    expect(root("wp").style.backgroundColor).toBe("rgb(171, 205, 239)");
    await click(sidebar, __("Cover.Styles"));
    const styleTo = async (value: string) => {
      const radio = sidebar.querySelector<HTMLInputElement>(
        `input[type="radio"][value="${value}"]`,
      )!;
      expect(radio).toBeTruthy();
      act(() => radio.click());
      await flush();
    };
    await styleTo("logos-only");
    expect(root().classList.contains("is-style-logos-only")).toBe(true);
    expect(root("wp").style.backgroundColor).toBe("");
    expect(background()).toEqual(clearedBackground);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.style).not.toBe("logos-only");
    expect(background()).toEqual(expectedBackground);
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.style).toBe("logos-only");
    expect(background()).toEqual(clearedBackground);
    await styleTo("pill-shape");
    expect(background()).toEqual(expectedBackground);
    expect(root("wp").style.backgroundColor).toBe("rgb(171, 205, 239)");
    await styleTo("logos-only");
    const logoTree = canvas.getTree();
    expect(
      logoTree.blocks.find((block) => block.id === "social")?.attrs?.iconBackgroundColorValue,
    ).toBeUndefined();
    canvas.setTree(logoTree);
    store.notify();
    await flush();
    expect(background()).toEqual(clearedBackground);
    await select("social");
    await click(sidebar, __("Cover.Styles"));
    await styleTo("pill-shape");
    expect(background()).toEqual(clearedBackground);
    await patch("social", "style", null);
    await select("wp");
    await click(root("wp"), __("SocialService.wordpress"));
    expect(field()).toBeTruthy();
    act(() => {
      field().value = "editor@example.org";
      field().dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    expect(found("wp").node.attrs.url).toBe("editor@example.org");
    expect(found("wp").node.attrs.service).toBe("wordpress");
    act(() => {
      field().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    await flush();
    expect(root("wp").querySelector("input")).toBeNull();
    expect(document.activeElement).toBe(root("wp").querySelector("button"));
    act(() => root("wp").querySelector<HTMLButtonElement>("button")!.click());
    await flush();
    const old = field();
    await select("after");
    act(() => {
      old.value = "stale";
      old.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found("wp").node.attrs.url).toBe("editor@example.org");
    await select("wp");
    await patch("wp", BINDINGS_ATTR, {
      url: { source: "core/post-meta", args: { key: "social" } },
    });
    await click(root("wp"), __("SocialService.wordpress"));
    expect(root("wp").querySelector("input")).toBeNull();
    await patch("wp", BINDINGS_ATTR, null);
    const labelField = sidebar.querySelector<HTMLInputElement>('[id$="-label"]')!;
    act(() => {
      labelField.value = "个人主页";
      labelField.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    expect(root("wp").textContent).toContain("个人主页");
    const relField = sidebar.querySelector<HTMLInputElement>('[id$="-rel"]')!;
    act(() => {
      relField.value = "me author";
      relField.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    await select("empty");
    const appender = root("empty").querySelector<HTMLElement>(".npe-social-appender")!;
    expect(appender).toBeTruthy();
    await click(appender, __("SocialLinks.AddIcon"));
    const initialSearch = document.querySelector<HTMLInputElement>(".npe-quick input")!;
    expect(initialSearch).toBeTruthy();
    act(() => {
      initialSearch.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    await flush();
    expect(document.querySelector(".npe-quick")).toBeNull();
    expect(document.activeElement).toBe(appender.querySelector("button"));
    await click(appender, __("SocialLinks.AddIcon"));
    const search = document.querySelector<HTMLInputElement>(".npe-quick input")!;
    act(() => {
      search.value = __("SocialService.mail");
      search.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    const mail = document.querySelector<HTMLButtonElement>(
      '.npe-quick [data-key="core/social-link#mail"]',
    );
    expect(mail, document.querySelector(".npe-quick")?.textContent).toBeTruthy();
    act(() => mail!.click());
    await flush();
    expect(found("empty").node.firstChild?.attrs.service).toBe("mail");
    expect(document.querySelector(".npe-quick")).toBeNull();
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found("empty").node.childCount).toBe(0);
    await select("empty");
    expect(toolbar.querySelector(`[aria-label="${__("SocialLinks.AddIcon")}"]`)).toBeNull();
    await click(root("empty"), __("SocialLinks.AddIcon"));
    const googleSearch = document.querySelector<HTMLInputElement>(".npe-quick input")!;
    act(() => {
      googleSearch.value = __("SocialService.google");
      googleSearch.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    await click(document.body, __("SocialService.google"));
    await flush();
    expect(found("empty").node.firstChild?.attrs.service).toBe("google");
    const insertedId = String(found("empty").node.firstChild!.attrs.id);
    await select(insertedId);
    act(() => toolbar.querySelector<HTMLButtonElement>(".npe-wbt__switcher button")!.click());
    await flush();
    const services = [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')];
    expect(services, JSON.stringify({ type: found(insertedId).node.type.name, service: found(insertedId).node.attrs.service, menus: [...document.querySelectorAll('[role="menu"]')].map(item => item.textContent?.slice(0, 200)), buttons: [...toolbar.querySelectorAll("button")].map(item => item.getAttribute("aria-label")) })).toHaveLength(48);
    expect(
      services.filter((item) => item.textContent?.includes(__("SocialService.wordpress"))),
    ).toHaveLength(1);
    const wordpress = services.find(
      (item) => item.textContent?.trim() === __("SocialService.wordpress"),
    )!;
    act(() => wordpress.click());
    await flush();
    expect(found(insertedId).node.attrs.service).toBe("wordpress");
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found(insertedId).node.attrs.service).toBe("google");
    await select("wp");
    act(() => {
      duplicateBlocks(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.childCount).toBe(4);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.childCount).toBe(3);
    const tree = canvas.getTree();
    canvas.setTree(tree);
    await flush();
    expect(found("wp").node.attrs).toMatchObject({
      url: "editor@example.org",
      label: "个人主页",
      rel: "me author",
    });
    expect(found().node.attrs.size).toBe("has-large-icon-size");
    await select("wp");
    await click(root("wp"), "个人主页");
    const readOnlyOld = field();
    view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(root("wp").querySelector("input")).toBeNull();
    act(() => {
      readOnlyOld.value = "readonly-stale";
      readOnlyOld.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found("wp").node.attrs.url).toBe("editor@example.org");
    await click(root("wp"), "个人主页");
    expect(root("wp").querySelector("input")).toBeNull();
    view.setProps({ editable: () => true });
    store.notify();
    await patch("wp", "url", "");
    await select("wp");
    await patch("wp", "lock", { remove: true });
    await click(root("wp"), "个人主页");
    act(() => {
      field().dispatchEvent(new KeyboardEvent("keydown", { key: "Delete", bubbles: true }));
    });
    expect(found("wp")).toBeTruthy();
    await patch("wp", "lock", null);
    const removedOld = field();
    act(() => {
      field().dispatchEvent(new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }));
    });
    await flush();
    expect(findById(view.state.doc, "wp")).toBeNull();
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found("wp")).toBeTruthy();
    await select("wp");
    act(() => {
      removedOld.value = "deleted-stale";
      removedOld.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found("wp").node.attrs.url).toBe("");
    await select("social");
    act(() => {
      removeBlocks(view.state, view.dispatch);
    });
    await flush();
    expect(findById(view.state.doc, "social")).toBeNull();
  } finally {
    act(() => {
      render(null, appenderMount);
      render(null, sidebar);
      render(null, toolbar);
    });
    canvas.destroy();
    appenderMount.remove();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
  }
});
