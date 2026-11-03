/**
 * 区块编辑页（WordPress 式外壳）的挂载：页面上有 script#np-editor-data 时 main.ts 走这里。
 * 取区块定义与文章（REST），起画布、各状态源、自动保存，再把外壳渲染进挂载点。
 * 文章新建时是一条空记录，第一次保存后才有 id：那时改地址栏、开自动保存。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { createAutosave } from "../autosave/autosave";
import { createCanvas } from "../canvas/create";
import { SiteIdentityStore } from "../site-identity";
import { isSiteIdentityOnly } from "../bindings/field-edits";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { materializeHooks, POST_CONTENT } from "../canvas/hooked";
import type { MountContext } from "../context";
import { loadPalette } from "../inspector/palette";
import { createMediaService } from "../media/service";
import { createPatternService } from "../patterns/service";
import type { BlockDefinition } from "../schema/definitions";
import { createAnnouncer } from "../ui/announce";
import { createStore, type EditorStore } from "../ui/store";
import { createPluginSupport } from "../main";
import { blockGlobals } from "./block-global";
import { App } from "./App";
import { createNotices } from "./components/Snackbars";
import type { EditorPageData } from "./data";
import { createPostStore, emptyPost, loadPost, type PostRecord } from "./post";
import { createRegionStore, loadRegion } from "./region";
import { createAutosaveHub, type AppServices } from "./services";
import { createUiStore } from "./ui";
import { navigationOverlays } from "./navigation-overlays";

/** 起好的外壳（测试用）。 */
export interface MountedApp {
  readonly services: AppServices;
  destroy(): void;
}

/** 用已经取回的定义与文章起外壳（入口与测试共用）。 */
export function startApp(
  element: HTMLElement,
  context: MountContext,
  data: EditorPageData,
  definitions: readonly BlockDefinition[],
  record: PostRecord,
): MountedApp {
  // 钩子区块实体化进内容（同 WP 编辑器拿到的内容已插好钩子区块）；正文的根是 core/post-content，区域的根不是锚点
  const known = new Map(definitions.map((definition) => [definition.name, definition]));
  record = {
    ...record,
    body: materializeHooks(known, record.body, data.region ? null : POST_CONTENT),
  };
  const canvasHost = document.createElement("div");
  const announcer = createAnnouncer(element);
  const content = data.region ? { id: null, type: null } : { id: record.id, type: data.type.name };
  const media = createMediaService(context, undefined, record.id);
  const plugins = createPluginSupport(context, content);
  const patterns = createPatternService(context, {
    contentId: record.id,
    contentType: data.type.name,
  });
  const autosave = createAutosaveHub();
  let store: EditorStore | null = null;
  let post: AppServices["post"] | null = null;
  let pendingHtml = false;
  let previewTimer: ReturnType<typeof setTimeout> | null = null;
  const schedulePreview = () => {
    if (previewTimer !== null) clearTimeout(previewTimer);
    previewTimer = setTimeout(updatePreview, 300);
  };
  const updatePreview = () => {
    previewTimer = null;
    if (!post || data.region) return;
    const current = post.current();
    plugins.preview.setContext?.({
      contentId: current.id,
      contentType: current.type,
      draft: {
        title: current.title,
        excerpt: current.excerpt,
        publishedAt: current.publishedAt,
        fields: current.fields,
        body: canvas.getTree(),
      },
    });
  };
  const siteIdentity = new SiteIdentityStore(context);
  const canvas = createCanvas(canvasHost, {
    siteIdentity,
    definitions,
    tree: record.body,
    bindingForm:
      !data.region && data.metaBoxes
        ? document.querySelector<HTMLFormElement>(data.metaBoxes.selector)
        : null,
    featuredMediaId: () => (post ? post.current().featuredMediaId : record.featuredMediaId),
    media,
    plugins,
    patterns,
    announce: announcer.announce,
    onTransaction(transaction) {
      store?.notify(transaction);
      const nextPendingHtml = hasPendingHtml(canvas.view.state);
      if (pendingHtml && !nextPendingHtml && autosave.current?.pending)
        autosave.current.markChanged();
      pendingHtml = nextPendingHtml;
      if (transaction.docChanged && !isSiteIdentityOnly(transaction)) {
        post?.markBodyChanged();
        autosave.current?.markChanged();
        schedulePreview();
      }
    },
  });
  store = createStore(canvas, context, media);
  const startAutosave = (id: number) => {
    autosave.current?.destroy();
    autosave.current = createAutosave({
      context,
      content: { id, type: data.type.name },
      getTree: () => canvas.getTree(),
      beforeSave: () => !hasPendingHtml(canvas.view.state) && !blockGlobals(store!).pending,
      getFields: () => {
        const current = post!.current();
        return { title: current.title, excerpt: current.excerpt };
      },
      announce: announcer.announce,
      onState: (saving, ok) =>
        autosave.set(
          saving
            ? { saving: true }
            : { saving: false, savedAt: ok ? Date.now() : autosave.get().savedAt },
        ),
    });
  };
  post = data.region
    ? createRegionStore({
        context,
        region: data.region,
        initial: record,
        getBody: () => canvas.getTree(),
      })
    : createPostStore({
        context,
        data,
        initial: record,
        getBody: () => canvas.getTree(),
        onCreated: (created) => {
          if (created.id !== null) startAutosave(created.id);
        },
      });
  // 所有保存入口（包括直接调用文章服务）共享源码提交门禁。
  const persistedPost = post;
  post = {
    ...persistedPost,
    isDirty: () => persistedPost.isDirty() || hasPendingHtml(canvas.view.state),
    save: (kind, status) =>
      flushBlockHtml(canvas.view, canvas.codec)
        ? persistedPost.save(kind, status)
        : Promise.resolve({ ok: false }),
    subscribe(listener) {
      const unsubscribePost = persistedPost.subscribe(listener);
      let pending = hasPendingHtml(canvas.view.state);
      const unsubscribeCanvas = store!.subscribe(() => {
        const next = hasPendingHtml(canvas.view.state);
        if (pending === next) return;
        pending = next;
        listener();
      });
      return () => {
        unsubscribePost();
        unsubscribeCanvas();
      };
    },
  };
  if (record.id !== null && !data.region) startAutosave(record.id);
  updatePreview();
  let featured = record.featuredMediaId;
  const unsubscribePreview = post.subscribe(() => {
    const next = post!.current().featuredMediaId;
    if (next !== featured) {
      featured = next;
      canvas.events.dispatchEvent(new Event("npe:featured-media"));
      store?.notify();
    }
    schedulePreview();
  });
  const ui = createUiStore();
  const services: AppServices = {
    siteIdentity,
    store,
    ui,
    post,
    data,
    context,
    notices: createNotices(),
    announce: announcer.announce,
    autosave,
  };
  // 外壳渲染进自己的容器：直接渲染进挂载点会让 Preact 认领挂载点里现成的元素（播报区）当根
  const globals = blockGlobals(store);
  globals.onApply = (title) => {
    const message = sprintf(__("SeparatorGlobal.Applied"), title);
    services.notices.notify(
      message,
      { label: __("Header.Undo"), onClick: () => globals.undo() },
      "block-global",
    );
    services.announce(message);
  };
  const root = document.createElement("div");
  root.className = "npe-app-root";
  element.appendChild(root);
  render(h(App, { services, canvasHost }), root);
  void loadPalette(context.apiBase).then((palette) => store?.setPalette(palette));
  if (record.id === null && data.type.supports.includes("title")) {
    queueMicrotask(() => element.querySelector<HTMLElement>(".npe-post-title")?.focus());
  }
  return {
    services,
    destroy() {
      navigationOverlays(services).destroy();
      globals.destroy();
      unsubscribePreview();
      if (previewTimer !== null) clearTimeout(previewTimer);
      autosave.current?.destroy();
      render(null, root);
      root.remove();
      canvas.destroy();
      announcer.destroy();
    },
  };
}

/** 入口：取定义与文章再起外壳；返回卸载函数。 */
export function mountApp(
  element: HTMLElement,
  context: MountContext,
  data: EditorPageData,
  loadDefinitions: (apiBase: string) => Promise<readonly BlockDefinition[]>,
): () => void {
  let app: MountedApp | null = null;
  let disposed = false;
  void (async () => {
    try {
      const [definitions, record] = await Promise.all([
        loadDefinitions(context.apiBase),
        data.region
          ? loadRegion(context, data.region)
          : data.contentId === null
            ? Promise.resolve(emptyPost(data.type.name))
            : loadPost(context, data.type.name, data.contentId, data),
      ]);
      if (disposed) return;
      app = startApp(element, context, data, definitions, record);
    } catch (error) {
      if (disposed) return;
      console.error("[editor] 打开编辑器失败", error); // i18n: ignore — 开发者诊断。
      const note = document.createElement("p");
      note.className = "np-banner np-banner--danger npe-app-error";
      note.setAttribute("role", "alert");
      note.textContent = sprintf(
        __("Mount.CouldNotOpenTheEditor"),
        error instanceof Error ? error.message : String(error),
      );
      element.replaceChildren(note);
    }
  })();
  return () => {
    disposed = true;
    app?.destroy();
    app = null;
  };
}
