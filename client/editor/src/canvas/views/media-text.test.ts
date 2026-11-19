import { __ } from "@netpress/editor-sdk";
import { history, undo } from "prosemirror-history";
import { EditorState, NodeSelection, TextSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { expect, it } from "vitest";
import type { MediaInfo, MediaService } from "../../media/service";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { BINDINGS_ATTR, buildSchema } from "../../schema/schema";
import { createCodec, treeToDoc } from "../../serialize/json";
import { setMediaTextAttrs, setMediaTextMedia, toggleMediaTextFeatured } from "../media-text";
import { MediaTextView } from "./media-text";

it("媒体与文字完整场景：空态、异步选择、稳定正文、动态特色图、播放器与一次拖动历史", async () => {
  const schema = buildSchema(CORE_BLOCKS);
  const definition = CORE_BLOCKS.find((d) => d.name === "core/media-text")!;
  const image: MediaInfo = {
    id: 7,
    url: "/seven.jpg",
    mimeType: "image/jpeg",
    title: "七",
    alt: "说明",
    fileName: "seven.jpg",
    variants: { medium: { url: "/medium.jpg", width: 300, height: 200 } },
  };
  let resolvePick: (items: readonly MediaInfo[]) => void = () => {};
  let featured = 7;
  const media: MediaService = {
    canUpload: true,
    canPick: true,
    get: (id) => Promise.resolve({ ...image, id, url: `/${id}.jpg` }),
    pick: () =>
      new Promise((resolve) => {
        resolvePick = resolve;
      }),
    upload: () => Promise.resolve(image),
    resolveEmbed: () => Promise.resolve(null),
  };
  const events = new EventTarget();
  const mount = document.body.appendChild(document.createElement("div"));
  let nodeView: MediaTextView;
  const doc = treeToDoc(createCodec(schema, indexDefinitions(CORE_BLOCKS)), {
    v: 1,
    blocks: [
      {
        id: "mt",
        type: "core/media-text",
        attrs: {},
        children: [{ id: "body", type: "core/paragraph", attrs: { text: "保留正文" } }],
      },
    ],
  });
  const view = new EditorView(mount, {
    state: EditorState.create({ doc, plugins: [history()] }),
    nodeViews: {
      core_media_text: (node, v, getPos) =>
        (nodeView = new MediaTextView(
          node,
          v,
          getPos,
          { media, events, announce: () => {}, featuredMediaId: () => featured },
          definition,
        )),
    },
  });
  const flush = async () => {
    for (let i = 0; i < 5; i++) await Promise.resolve();
  };
  const patch = (attrs: Record<string, unknown>) =>
    setMediaTextAttrs("mt", attrs)(view.state, view.dispatch, view);
  const click = (label: string) => {
    const button = [...nodeView.dom.querySelectorAll("button")].find(
      (b) => b.textContent === label,
    );
    expect(button).toBeTruthy();
    button!.click();
  };
  try {
    const body = nodeView!.contentDOM;
    const paragraph = body.firstChild;
    expect(body.textContent).toBe("保留正文");
    expect(nodeView!.dom.querySelectorAll(".np-media-text__content")).toHaveLength(1);
    expect(nodeView!.dom.querySelectorAll(".npe-ph button")).toHaveLength(3);
    click(__("Cover.Library"));
    // 选择期间改绑定，即使取消绑定也不能让迟到结果写入。
    view.dispatch(
      view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { mediaUrl: { source: "test", args: {} } }),
    );
    view.dispatch(view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, null));
    resolvePick([image]);
    await flush();
    expect(view.state.doc.firstChild!.attrs.mediaId).toBeNull();
    const fileInput = nodeView!.dom.querySelector<HTMLInputElement>("input[type=file]")!;
    click(__("Gallery.Upload"));
    Object.defineProperty(fileInput, "files", {
      configurable: true,
      value: [new File(["image"], "seven.jpg", { type: "image/jpeg" })],
    });
    fileInput.dispatchEvent(new Event("change"));
    await flush();
    expect(view.state.doc.firstChild!.attrs.mediaId).toBe(7);
    undo(view.state, view.dispatch);
    expect(view.state.doc.firstChild!.attrs.mediaId).toBeNull();
    click(__("Cover.Library"));
    resolvePick([image]);
    await flush();
    expect(view.state.doc.firstChild!.attrs.mediaId).toBe(7);
    expect(nodeView!.contentDOM).toBe(body);
    expect(body.firstChild).toBe(paragraph);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    const selection = view.state.selection;
    patch({
      mediaPosition: "right",
      mediaSizeSlug: "medium",
      imageFill: true,
      focalPoint: { x: 0.2, y: 0.8 },
    });
    expect(view.state.selection.eq(selection)).toBe(true);
    expect(body.firstChild).toBe(paragraph);
    expect(body.nextElementSibling?.className).toBe("np-media-text__media");
    expect(nodeView!.dom.querySelector("img")?.getAttribute("src")).toBe("/seven.jpg");
    patch({ mediaUrl: "/custom-saved.jpg" });
    await flush();
    expect(view.state.doc.firstChild!.attrs.mediaSizeSlug).toBe("medium");
    expect(nodeView!.dom.querySelector("img")?.getAttribute("src")).toBe("/custom-saved.jpg");
    patch({ mediaUrl: "" });
    expect(nodeView!.dom.querySelector("img")?.getAttribute("src")).toBe("/medium.jpg");
    expect(nodeView!.dom.querySelector("img")?.style.objectPosition).toBe("20% 80%");

    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    const handle = nodeView!.dom.querySelector<HTMLButtonElement>(".npe-media-text__resize")!;
    expect(handle.hidden).toBe(false);
    nodeView!.dom.getBoundingClientRect = () => ({ left: 0, right: 1000, width: 1000 }) as DOMRect;
    const pointer = (type: string, x: number) =>
      new MouseEvent(type, { bubbles: true, cancelable: true, button: 0, clientX: x });
    handle.dispatchEvent(pointer("pointerdown", 500));
    document.dispatchEvent(pointer("pointermove", 350));
    expect(view.state.doc.firstChild!.attrs.mediaWidth).toBe(50);
    expect(nodeView!.dom.style.gridTemplateColumns).toBe("auto 65%");
    document.dispatchEvent(pointer("pointerup", 350));
    expect(view.state.doc.firstChild!.attrs.mediaWidth).toBe(65);
    undo(view.state, view.dispatch);
    expect(view.state.doc.firstChild!.attrs.mediaWidth).toBe(50);
    handle.dispatchEvent(pointer("pointerdown", 500));
    document.dispatchEvent(pointer("pointermove", 200));
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(nodeView!.dom.style.gridTemplateColumns).toBe("auto 50%");
    handle.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
    expect(view.state.doc.firstChild!.attrs.mediaWidth).toBe(85);
    view.dispatch(
      view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        mediaWidth: { source: "test", args: {} },
      }),
    );
    expect(handle.hidden).toBe(true);
    handle.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true }));
    expect(view.state.doc.firstChild!.attrs.mediaWidth).toBe(85);
    view.dispatch(view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, null));

    toggleMediaTextFeatured("mt")(view.state, view.dispatch, view);
    await flush();
    expect(nodeView!.dom.querySelector("img")?.getAttribute("src")).toBe("/medium.jpg");
    patch({ mediaSizeSlug: "full" });
    featured = 9;
    events.dispatchEvent(new Event("npe:featured-media"));
    await flush();
    expect(nodeView!.dom.querySelector("img")?.getAttribute("src")).toBe("/9.jpg");
    expect(view.state.doc.firstChild!.attrs.mediaUrl).toBe("");
    expect(view.state.doc.firstChild!.attrs.mediaId).toBeNull();
    setMediaTextMedia("mt", { ...image, id: 10, url: "/ten.mp4", mimeType: "video/mp4" })(
      view.state,
      view.dispatch,
      view,
    );
    const video = nodeView!.dom.querySelector("video")!;
    expect(video.controls).toBe(true);
    const down = new MouseEvent("mousedown", { bubbles: true, cancelable: true });
    video.dispatchEvent(down);
    expect(down.defaultPrevented).toBe(false);
    patch({ mediaWidth: 40, verticalAlignment: "bottom" });
    expect(nodeView!.dom.querySelector("video")).toBe(video);
    expect(body.firstChild).toBe(paragraph);
    view.setProps({ editable: () => false });
    nodeView!.update(view.state.doc.firstChild!);
    expect(handle.hidden).toBe(true);
    handle.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true }));
    expect(view.state.doc.firstChild!.attrs.mediaWidth).toBe(40);
    expect(body.textContent).toBe("保留正文");
    view.setProps({ editable: () => true });
    patch({ mediaId: null, mediaUrl: "", useFeaturedImage: false });
    click(__("Cover.Library"));
    view.dispatch(view.state.tr.delete(0, view.state.doc.firstChild!.nodeSize));
    resolvePick([image]);
    await flush();
    expect(view.state.doc.firstChild!.type.name).not.toBe("core_media_text");
  } finally {
    view.destroy();
    mount.remove();
  }
});
