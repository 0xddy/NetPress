import { h, render } from "preact";
import { act } from "preact/test-utils";
import { undo, redo } from "prosemirror-history";
import { FileSettingsPanel } from "../inspector/FileSettingsPanel";
import { createStore } from "../ui/store";
import { blockSpan, blockTarget, transformOptions } from "./blocks";
import { fileUpdate } from "./file";
import { __ } from "@netpress/editor-sdk";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { downloadOpenverse, searchOpenverse } from "../inserter/openverse";
import { pasteListNodes } from "../list-view/clipboard";
import { createMediaService } from "../media/service";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR, nodeName } from "../schema/schema";
import { createCanvas } from "./create";
import { fileKind, filesPlugin, insertUploads, isEmptyMedia, preparePastedFiles, uploadInto } from "./files";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let hosts: HTMLElement[] = [];

function setup(media = fakeMediaService(), tree?: Parameters<typeof createCanvas>[1]["tree"]) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const said: string[] = [];
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    media,
    announce: (text) => said.push(text),
    tree: tree ?? { v: 1, blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "文" } }] },
  });
  return { canvas, view: canvas.view, media, said };
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

function png(name = "a.png") {
  return new File([new Uint8Array([1, 2, 3])], name, { type: "image/png" });
}

describe("文件拖入 / 粘贴上传", () => {
  it("Openverse 匿名检索公有领域图片，安全署名随文件上传，失败时保留外部插入所需信息", async () => {
    const signal = new AbortController().signal;
    const anonymous = { credentials: "omit", referrerPolicy: "no-referrer", signal };
    const candidate = {
      id: "12345678-1234-1234-1234-123456789abc",
      title: "File:Sample flower &amp; leaf",
      url: "https://images.example.org/flower.png?download=1",
      thumbnail: "https://images.example.org/thumb.png",
      creator: "Example Artist",
      creator_url: "https://example.org/artist",
      foreign_landing_url: "https://example.org/source",
      license: "cc0",
      license_version: "1.0",
      license_url: "https://creativecommons.org/publicdomain/zero/1.0/",
      mature: false,
    };
    const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
    const fetcher = vi.fn<typeof fetch>();
    const search = (results: unknown[], query = "") => {
      fetcher.mockResolvedValueOnce(json({ results }));
      return searchOpenverse(query, signal);
    };
    vi.stubGlobal("fetch", fetcher);
    try {
      const [image] = await search([candidate], "   ");
      const endpoint = new URL(String(fetcher.mock.calls[0]![0]));
      expect(endpoint.origin + endpoint.pathname).toBe("https://api.openverse.org/v1/images/");
      expect(Object.fromEntries(endpoint.searchParams)).toEqual({
        page_size: "20",
        q: "",
        mature: "false",
        excluded_source: "flickr,inaturalist,wikimedia",
        license: "pdm,cc0",
      });
      expect(fetcher.mock.calls[0]![1]).toEqual(anonymous);
      expect(image!.title).toBe("Sample flower & leaf");
      const caption = document.createElement("div");
      caption.innerHTML = image!.caption;
      expect(caption.textContent).toContain("File:Sample flower & leaf");
      expect(caption.querySelectorAll("a")[2]!.href).toBe(
        "https://creativecommons.org/publicdomain/zero/1.0/?ref=openverse",
      );

      // 同一来源的返回也不可信：许可、敏感图和非网页协议仍要逐项筛掉。
      const safe = await search([
        null,
        "坏数据",
        { ...candidate, id: "wrong" },
        { ...candidate, license: "by" },
        { ...candidate, mature: true },
        { ...candidate, url: "javascript:alert(1)" },
        { ...candidate, url: "data:image/png;base64,AA==" },
        { ...candidate, url: "https://user:secret@images.example.org/image.png" },
        {
          ...candidate,
          license: "pdm",
          title: "fIlE:&lt;img src=x onerror=alert(1)&gt;",
          creator: "<script>alert(2)</script>",
          creator_url: "javascript:alert(3)",
          foreign_landing_url: "data:text/html,bad",
          license_url: "javascript:alert(4)",
          thumbnail: "javascript:alert(5)",
        },
      ]);
      expect(safe).toHaveLength(1);
      expect(safe[0]!.title).toBe("<img src=x onerror=alert(1)>");
      expect(safe[0]!.thumbnail).toBe(candidate.url);
      caption.innerHTML = safe[0]!.caption;
      expect(caption.querySelector("a, img, script, [onerror]")).toBeNull();
      expect(caption.textContent).toContain("<script>alert(2)</script>");
      expect(caption.textContent).toContain("pdm");
      expect(await search(Array(21).fill(candidate), "  花  ")).toHaveLength(20);
      expect(new URL(String(fetcher.mock.lastCall![0])).searchParams.get("q")).toBe("花");

      for (const response of [json({}, 503), json({ results: {} }), new Response("not-json")]) {
        fetcher.mockResolvedValueOnce(response);
        await expect(searchOpenverse("花", signal)).rejects.toThrow();
      }
      const abort = new DOMException("已取消", "AbortError");
      fetcher.mockRejectedValueOnce(abort);
      await expect(searchOpenverse("花", signal)).rejects.toBe(abort);

      fetcher.mockResolvedValueOnce(
        new Response(new Uint8Array([1, 2, 3]), {
          headers: { "Content-Type": "image/png; charset=binary" },
        }),
      );
      const file = await downloadOpenverse(image!, signal, 3);
      expect(file).toMatchObject({ name: "flower.png", type: "image/png", size: 3 });
      expect(fetcher.mock.lastCall).toEqual([candidate.url, anonymous]);

      const cancel = vi.fn();
      const oversized = new ReadableStream<Uint8Array>({
        start(stream) {
          stream.enqueue(new Uint8Array([1, 2]));
          stream.enqueue(new Uint8Array([3, 4]));
        },
        cancel,
      });
      for (const response of [
        new Response("不可用", { status: 503 }),
        new Response(null),
        new Response(new Uint8Array()),
        new Response(new Uint8Array([1]), { headers: { "Content-Length": "4" } }),
        new Response(oversized),
      ]) {
        fetcher.mockResolvedValueOnce(response);
        await expect(downloadOpenverse(image!, signal, 3)).rejects.toThrow();
      }
      expect(cancel).toHaveBeenCalledOnce();
      expect(oversized.locked).toBe(false);
      const interrupted = new ReadableStream<Uint8Array>({
        start(stream) {
          stream.error(abort);
        },
      });
      fetcher.mockResolvedValueOnce(new Response(interrupted));
      await expect(downloadOpenverse(image!, signal, 3)).rejects.toBe(abort);
      expect(interrupted.locked).toBe(false);

      // 复用宿主媒体上传契约：署名、CSRF 和内容附件关系一起交给已有服务。
      const context: MountContext = {
        apiBase: "/api/v1",
        csrf: { header: "X-CSRF", token: "test-token" },
        user: { id: 1, name: "编辑", capabilities: ["media:upload"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "netpress" },
      };
      const uploaded = mediaInfo(42, { caption: image!.caption });
      fetcher.mockResolvedValueOnce(json(uploaded));
      const service = createMediaService(context, fetcher, 7);
      const saved = await service.upload(file, undefined, { caption: image!.caption, signal });
      const [url, options] = fetcher.mock.lastCall!;
      expect(url).toBe("/api/v1/media");
      expect(options).toMatchObject({
        method: "POST",
        credentials: "same-origin",
        signal,
        headers: { Accept: "application/json", "X-CSRF": "test-token" },
      });
      expect(Object.fromEntries(options!.body as FormData)).toEqual({
        file: expect.objectContaining({ name: "flower.png", size: 3, type: "image/png" }),
        title: "flower",
        caption: image!.caption,
        attachedTo: "7",
      });
      expect(saved).toMatchObject(uploaded);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it("引用内部不准新增图片时不启动上传，解除限制后仍在精确位置插入", async () => {
    const { canvas, view, media } = setup(fakeMediaService(), {
      v: 1,
      blocks: [
        {
          id: "quote",
          type: "core/quote",
          attrs: { allowedBlocks: ["core/paragraph"] },
          children: [{ id: "p", type: "core/paragraph", attrs: { text: "原文" } }],
        },
      ],
    });
    const before = view.state.doc;
    expect(insertUploads(view, [png()], 1, { media })).toBe(true);
    expect(view.state.doc).toBe(before);
    expect(media.calls).toEqual([]);
    view.dispatch(view.state.tr.setNodeAttribute(0, "allowedBlocks", null));
    expect(insertUploads(view, [png()], 1, { media })).toBe(true);
    await flush();
    expect(canvas.getTree().blocks[0]!.children!.map((block) => block.type)).toEqual([
      "core/image",
      "core/paragraph",
    ]);
    expect(media.calls).toContain("upload:a.png");
    canvas.destroy();
  });

  it("按 MIME 优先分媒体，其余回退文件块", () => {
    expect(fileKind(png())).toBe("image");
    expect(fileKind(new File([], "v.mp4", { type: "video/mp4" }))).toBe("video");
    expect(fileKind(new File([], "d.pdf", { type: "application/pdf" }))).toBe("file");
  });

  it("重开空文件草稿后按最新权限显示入口，选库后保留原块", async () => {
    const info = mediaInfo(7, { url: "/media/guide.pdf", mimeType: "application/pdf" });
    const changes = new EventTarget();
    let canPick = true;
    const media = {
      ...fakeMediaService({ items: { 7: info }, picks: [[info]] }),
      changes,
      get canPick() { return canPick; },
    };
    const { canvas, view } = setup(media, { v: 1, blocks: [{ id: "draft-file", type: "core/file" }] });
    const buttons = () => [...view.dom.querySelectorAll<HTMLButtonElement>(".wp-block-file .npe-ph__actions button")];
    const names = () => buttons().map(item => item.textContent);
    const upload = __("Gallery.Upload");
    const library = __("Mediapicker.MediaLibrary");
    try {
      await flush();
      expect(view.dom.querySelector(".npe-ph--media .npe-ph__head + .npe-ph__hint + .npe-ph__actions")).not.toBeNull();
      expect(names()).toEqual([upload, library]);
      canPick = false;
      changes.dispatchEvent(new Event("change"));
      expect(names()).toEqual([upload]);
      canPick = true;
      changes.dispatchEvent(new Event("change"));
      view.setProps({ editable: () => false });
      await flush();
      expect(names()).toEqual([]);
      view.setProps({ editable: () => true });
      await flush();
      expect(names()).toEqual([upload, library]);
      view.dispatch(view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { href: { source: "sample/readonly" } }));
      expect(names()).toEqual([]);
      view.dispatch(view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, null));
      buttons().find(item => item.textContent === library)!.click();
      await flush();
      expect(canvas.getTree().blocks).toEqual([
        expect.objectContaining({ id: "draft-file", attrs: expect.objectContaining({ href: info.url, media: info.id }) }),
      ]);
      view.setProps({ editable: () => false });
      await flush();
      expect(canvas.getTree().blocks[0]?.attrs?.href).toBe(info.url);
    } finally { canvas.destroy(); }
  });

  it("插入新图片块并上传：成功后写进媒体 ID、地址与尺寸", async () => {
    const pdf = mediaInfo(1002, { url: "/media/guide.pdf", mimeType: "application/pdf" });
    const { canvas, view, said, media } = setup(fakeMediaService({ items: { [pdf.id]: pdf } }));
    expect(insertUploads(view, [png()], undefined, { media, announce: (t) => said.push(t) })).toBe(
      true,
    );
    const image = view.state.doc.child(1);
    expect(image.type.name).toBe(nodeName("core/image"));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    await flush();
    const done = view.state.doc.child(1);
    expect(done.attrs.media).toBe(1001);
    expect(done.attrs.src).toBe("/media/a.png");
    expect(done.attrs.width).toBe(800);
    expect(said).toContain("正在上传…");
    expect(said).toContain("已上传 a.png");
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect((view.state.selection as NodeSelection).node).toBe(done);
    expect(insertUploads(view, [new File(["pdf"], "guide.pdf", { type: "application/pdf" })], undefined, { media })).toBe(true);
    expect(view.state.doc.childCount).toBe(3);
    expect(view.state.doc.child(1)).toBe(done);
    const pending = view.state.doc.child(2); const stableId = pending.attrs.id;
    expect(pending.type.name).toBe("core_file");
    expect((view.state.selection as NodeSelection).node).toBe(pending);
    await flush();
    const file = view.state.doc.child(2);
    expect(file.type.name).toBe("core_file");
    expect(file.attrs).toMatchObject({ id: stableId, href: "/media/guide.pdf", fileId: `wp-block-file--media-${stableId}`, textLinkHref: "/media/guide.pdf", displayPreview: true, previewHeight: 600 });
    expect(file.childCount).toBe(2);
    expect(file.lastChild!.textContent).toBe(__("FileBlock.Download"));
    const panel = document.body.appendChild(document.createElement("div")); hosts.push(panel);
    const store = createStore(canvas, null, media);
    const currentFile = () => view.state.doc.child(2);
    const paint = async () => { await act(() => { render(h(FileSettingsPanel, { store, node: currentFile(), prefix: "file-ui" }), panel); }); };
    try {
      const preview = view.dom.querySelector(".npe-file__preview-frame object")!;
      expect(preview.getAttribute("aria-label")).toBe(__("FileBlock.PreviewLabel"));
      expect(preview.hasAttribute("inert")).toBe(false);
      fileUpdate(stableId, { previewHeight: 2600.5 })(view.state, view.dispatch, view);
      await paint();
      expect(view.dom.querySelector(".npe-file__preview-frame object")).toBe(preview);
      expect(preview.parentElement!.style.height).toBe("2000px");
      const slider = panel.querySelector<HTMLInputElement>('input[type="range"]')!;
      const number = panel.querySelector<HTMLInputElement>('input[type="number"]')!;
      expect([slider.min, slider.max, number.min, number.max, number.value]).toEqual(["200", "2600.5", "200", "2600.5", "2600.5"]);
      await act(() => { number.value = "301.7"; number.dispatchEvent(new Event("input", { bubbles: true })); });
      expect(currentFile().attrs.previewHeight).toBe(301);
      expect(preview.parentElement!.style.height).toBe("301px");
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(currentFile().attrs.previewHeight).toBe(2600.5);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(currentFile().attrs.previewHeight).toBe(301);
      await paint();
      await act(() => { const range = panel.querySelector<HTMLInputElement>('input[type="range"]')!; range.value = "777"; range.dispatchEvent(new Event("input", { bubbles: true })); });
      expect(currentFile().attrs.previewHeight).toBe(777);
      view.setProps({ editable: () => false }); await paint();
      expect(panel.querySelector<HTMLInputElement>('input[type="range"]')!.disabled).toBe(true);
      expect(panel.querySelector<HTMLInputElement>('input[type="number"]')!.disabled).toBe(true);
      expect(fileUpdate(stableId, { previewHeight: 999 })(view.state, view.dispatch, view)).toBe(false);
      expect(currentFile().attrs.previewHeight).toBe(777);
      view.setProps({ editable: () => true });
      fileUpdate(stableId, { href: "/height.PDF" })(view.state, view.dispatch, view); await paint();
      expect(panel.querySelector('input[type="range"]')).toBeNull();
      fileUpdate(stableId, { href: "/height.pdf?download=1" })(view.state, view.dispatch, view); await paint();
      expect(panel.querySelector('input[type="number"]')).toBeNull();
    } finally { render(null, panel); }
    // 两个服务的相同 ID、相同 URL 仍分别以真实 MIME 决定允许的转换。
    const firstService = fakeMediaService({ items: { 17: mediaInfo(17, { url: "/same", mimeType: "image/png" }) } });
    const secondService = fakeMediaService({ items: { 17: mediaInfo(17, { url: "/same", mimeType: "audio/mpeg" }) } });
    const sharedTree = { v: 1 as const, blocks: [{ id: "scoped-file", type: "core/file", attrs: { media: 17, href: "/same", displayPreview: true } }] };
    const first = setup(firstService, sharedTree); const second = setup(secondService, sharedTree);
    await flush();
    for (const item of [first, second]) item.view.dispatch(item.view.state.tr.setSelection(NodeSelection.create(item.view.state.doc, 0)));
    expect(transformOptions(first.canvas.codec, blockTarget(first.view.state)!).map(item => item.name)).toEqual(["core/image"]);
    expect(transformOptions(second.canvas.codec, blockTarget(second.view.state)!).map(item => item.name)).toEqual(["core/audio"]);
    first.canvas.destroy(); second.canvas.destroy();
  });

  it("上传失败：恢复空态并播报原因", async () => {
    const media = fakeMediaService({ upload: () => Promise.reject(new Error("太大了")) });
    const { view, said } = setup(media);
    insertUploads(view, [png()], undefined, { media, announce: (t) => said.push(t) });
    await flush();
    const image = view.state.doc.child(1);
    expect(image.attrs.media).toBeNull();
    expect(image.attrs.src).toBe("");
    expect(isEmptyMedia(image)).toBe(true);
    expect(said).toContain("太大了");
  });

  it("没有上传权限：不插块，只提示", () => {
    const media = fakeMediaService({ canUpload: false });
    const { view, said } = setup(media);
    expect(insertUploads(view, [png()], undefined, { media, announce: (t) => said.push(t) })).toBe(
      true,
    );
    expect(view.state.doc.childCount).toBe(1);
    expect(said).toEqual(["你没有上传媒体的权限"]);
  });

  it("上传进一个空图片块；视频文件不能进图片块", async () => {
    const media = fakeMediaService();
    const { view, said } = setup(media, {
      v: 1,
      blocks: [{ id: "img", type: "core/image" }],
    });
    expect(uploadInto(view, 0, new File([], "v.mp4", { type: "video/mp4" }), { media })).toBe(
      false,
    );
    expect(uploadInto(view, 0, png("b.png"), { media, announce: (t) => said.push(t) })).toBe(true);
    await flush();
    expect(view.state.doc.child(0).attrs.src).toBe("/media/b.png");
    expect(view.state.doc.child(0).attrs.id).toBe("img");
  });

  it("粘贴剪贴板里的图片文件：当前是空图片块就填进去，否则在后面插", async () => {
    const media = fakeMediaService();
    const { view, said } = setup(media, {
      v: 1,
      blocks: [{ id: "img", type: "core/image" }],
    });
    const plugin = filesPlugin({ media, announce: (t) => said.push(t) });
    const handlePaste = plugin.props.handlePaste!;
    const paste = (v: EditorView) =>
      handlePaste.call(
        plugin,
        v,
        {
          clipboardData: { files: [png("c.png")] },
          preventDefault() {},
        } as unknown as ClipboardEvent,
        null as never,
      );
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    expect(paste(view)).toBe(true);
    await flush();
    expect(view.state.doc.childCount).toBe(1);
    expect(view.state.doc.child(0).attrs.src).toBe("/media/c.png");

    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    expect(paste(view)).toBe(true);
    await flush();
    expect(view.state.doc.childCount).toBe(2);
    expect(view.state.doc.child(1).attrs.src).toBe("/media/c.png");
  });

  it("剪贴板里没有媒体文件：交给别的粘贴处理", () => {
    const media = fakeMediaService();
    const { view } = setup(media);
    const plugin = filesPlugin({ media });
    expect(
      plugin.props.handlePaste!.call(
        plugin,
        view,
        { clipboardData: { files: [] } } as unknown as ClipboardEvent,
        null as never,
      ),
    ).toBe(false);
  });

  it("在列表粘贴图片后可一次撤销，迟到的上传结果在重做时直接恢复", async () => {
    const first = mediaInfo(21);
    const second = mediaInfo(22);
    let finishSecond!: (info: ReturnType<typeof mediaInfo>) => void;
    const pendingSecond = new Promise<ReturnType<typeof mediaInfo>>(resolve => { finishSecond = resolve; });
    const upload = vi.fn((file: File) => file.name === "first.png" ? Promise.resolve(first) : pendingSecond);
    const media = fakeMediaService({ upload });
    const { canvas, view } = setup(media, {
      v: 1,
      blocks: [{
        id: "group", type: "core/group",
        children: [{ id: "p", type: "core/paragraph", attrs: { text: "原文" } }],
      }],
    });
    vi.stubGlobal("URL", class extends URL {
      static override createObjectURL(file: File) { return `blob:${file.name}`; }
    });
    try {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      const before = canvas.getTree();
      const files = [png("first.png"), png("second.png")];
      const paste = preparePastedFiles(view, files)!;
      const span = blockSpan(view.state)!;
      const result = pasteListNodes(view.state, span, paste.nodes)!;
      view.dispatch(result.tr);
      const group = () => view.state.doc.child(0);
      const images = () => canvas.getTree().blocks[0]!.children!.slice(1);
      expect(group().childCount).toBe(3);
      expect([group().child(1).attrs.src, group().child(2).attrs.src]).toEqual(["blob:first.png", "blob:second.png"]);
      expect(images().map(image => image.attrs?.src)).toEqual([undefined, undefined]);
      const ids = images().map(image => image.id);

      // 同一次粘贴中，一张在撤销前完成，另一张在撤销后才完成。
      paste.start({ media });
      await flush();
      expect(images()[0]?.attrs).toMatchObject({ media: first.id, src: first.url });
      expect(group().child(2).attrs.src).toBe("blob:second.png");
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(before);

      finishSecond(second);
      await flush();
      expect(canvas.getTree()).toEqual(before);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(images()).toMatchObject([
        { id: ids[0], type: "core/image", attrs: { media: first.id, src: first.url } },
        { id: ids[1], type: "core/image", attrs: { media: second.id, src: second.url } },
      ]);
      await flush();
      expect(upload.mock.calls).toEqual(files.map(file => [file]));
    } finally {
      canvas.destroy();
      vi.unstubAllGlobals();
    }
  });

  it("列表混合粘贴保留文件、音频和视频顺序，重做时按原 ID 恢复上传结果", async () => {
    const files = [
      new File(["pdf"], "guide.pdf", { type: "application/pdf" }),
      new File(["audio"], "interview.mp3", { type: "audio/mpeg" }),
      new File(["video"], "trailer.mp4", { type: "video/mp4" }),
    ];
    const pdf = mediaInfo(31, { url: "/media/guide.pdf", mimeType: files[0]!.type, title: "媒体库里的正式指南标题" });
    const audio = mediaInfo(32, { url: "/media/interview.mp3", mimeType: files[1]!.type, caption: "采访的音频说明" });
    const video = mediaInfo(33, { url: "/media/trailer.mp4", mimeType: files[2]!.type });
    let finishLate!: () => void;
    const late = new Promise<void>(resolve => { finishLate = resolve; });
    const upload = vi.fn((file: File) => {
      if (file === files[0]) return Promise.resolve(pdf);
      return late.then(() => file === files[1] ? audio : video);
    });
    const media = fakeMediaService({ upload });
    const { canvas, view } = setup(media, {
      v: 1,
      blocks: [{
        id: "group", type: "core/group",
        children: [{ id: "p", type: "core/paragraph", attrs: { text: "原文" } }],
      }],
    });
    vi.stubGlobal("URL", class extends URL {
      static override createObjectURL(file: File) { return `blob:${file.name}`; }
    });
    try {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      const before = canvas.getTree();
      const paste = preparePastedFiles(view, files)!;
      view.dispatch(pasteListNodes(view.state, blockSpan(view.state)!, paste.nodes)!.tr);
      const group = () => view.state.doc.child(0);
      const pasted = () => canvas.getTree().blocks[0]!.children!.slice(1);
      const [fileId, audioId, videoId] = pasted().map(block => block.id);
      expect(pasted().map(block => block.type)).toEqual(["core/file", "core/audio", "core/video"]);
      expect([group().child(1).attrs.href, group().child(2).attrs.src, group().child(3).attrs.src])
        .toEqual(files.map(file => `blob:${file.name}`));
      expect(JSON.stringify(canvas.getTree())).not.toContain("blob:");
      expect(upload).not.toHaveBeenCalled();

      paste.start({ media });
      await flush();
      expect(pasted()[0]?.attrs).toMatchObject({ href: pdf.url, media: pdf.id, fileName: pdf.title });
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(before);

      finishLate();
      await flush();
      expect(canvas.getTree()).toEqual(before);
      expect(redo(view.state, view.dispatch)).toBe(true);

      // 重做时，文件标题和音频说明改变区块长度，后续的媒体结果仍应写入各自区块。
      const fileAnchor = `wp-block-file--media-${fileId}`;
      const downloadText = __("FileBlock.Download");
      expect(pasted()).toMatchObject([
        { id: fileId, type: "core/file", attrs: {
          href: pdf.url, media: pdf.id, fileName: pdf.title, fileId: fileAnchor,
          textLinkHref: pdf.url, downloadButtonText: downloadText, displayPreview: true,
        } },
        { id: audioId, type: "core/audio", attrs: { src: audio.url, media: audio.id, caption: audio.caption } },
        { id: videoId, type: "core/video", attrs: { src: video.url, media: video.id } },
      ]);
      const download = view.dom.querySelector(".wp-block-file__button")!;
      expect(download.getAttribute("download")).toBe("");
      expect(download.getAttribute("href")).toBe(pdf.url);
      expect(download.getAttribute("aria-describedby")).toBe(fileAnchor);
      expect(download.textContent).toBe(downloadText);
      expect(upload.mock.calls).toEqual(files.map(file => [file]));
    } finally {
      canvas.destroy();
      vi.unstubAllGlobals();
    }
  });
});
