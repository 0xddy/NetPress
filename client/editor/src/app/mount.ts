/**
 * 区块编辑页（WordPress 式外壳）的挂载：页面上有 script#np-editor-data 时 main.ts 走这里。
 * 取区块定义与文章（REST），起画布、各状态源、自动保存，再把外壳渲染进挂载点。
 * 文章新建时是一条空记录，第一次保存后才有 id：那时改地址栏、开自动保存。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { isHistoryTransaction } from "prosemirror-history";
import { closeHistory } from "prosemirror-history";
import { newId } from "../serialize/ids";
import { nodeName } from "../schema/schema";
import { h, render } from "preact";
import { createAutosave } from "../autosave/autosave";
import { createCanvas } from "../canvas/create";
import { isInitialMathProjection } from "../canvas/math-projection";
import { SiteIdentityStore } from "../site-identity";
import { isNavigationMenuOnly } from "../navigation-menus";
import { isFieldEditOnly } from "../bindings/field-edits";
import { PostTextPort } from "../post-text";
import { POST_DISCUSSION_CHANGED } from "../post-discussion";
import { RelatedDiscussions } from "../related-discussions";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { materializeHooks, POST_CONTENT } from "../canvas/hooked";
import type { MountContext } from "../context";
import { loadPalette } from "../inspector/palette";
import { watchEditorPreferences } from "./preferences-runtime";
import { createMediaService } from "../media/service";
import { createPatternService } from "../patterns/service";
import type { BlockDefinition } from "../schema/definitions";
import { createAnnouncer } from "../ui/announce";
import { createStore, type EditorStore } from "../ui/store";
import { createPluginSupport } from "../main";
import type { BlockCatalog } from "../schema/load";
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
  bindingEditors?: Readonly<Record<string, string>>,
): MountedApp {
  // 钩子区块实体化进内容（同 WP 编辑器拿到的内容已插好钩子区块）；正文的根是 core/post-content，区域的根不是锚点
  const known = new Map(definitions.map((definition) => [definition.name, definition]));
  record = {
    ...record,
    body: materializeHooks(known, record.body, data.region || data.type.name === "navigation" ? null : POST_CONTENT),
  };
  const navigationDocument = data.type.name === "navigation" && !data.region;
  const canvasHost = document.createElement("div");
  const announcer = createAnnouncer(element);
  const content = data.region ? { id: null, type: null } : { id: record.id, type: data.type.name };
  const media = createMediaService(context, undefined, record.id, data.site.imageDefaultSize);
  const plugins = createPluginSupport(context, content, bindingEditors);
  const refreshMediaPreview = () => plugins.preview.invalidate?.();
  media.changes?.addEventListener("change", refreshMediaPreview);
  if (data.region) plugins.preview.setContext?.({ contentId: data.region.sampleContentId ?? null, contentType: null, templateSlug: data.region.name });
  const patterns = createPatternService(context, {
    contentId: record.id,
    contentType: data.type.name,
    previewContext: data.region ? { templateSlug: data.region.name } : undefined,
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
      contentVersion: current.version,
      draft: {
        title: current.title,
        excerpt: current.excerpt,
        publishedAt: current.publishedAt,
        authorId: current.authorId,
        parentId: current.parentId,
        featuredMediaId: current.featuredMediaId,
        terms: current.terms,
        fields: current.fields,
        body: canvas.getTree(),
      },
    });
  };
  const postText = data.region ? undefined : new PostTextPort(newId(), () => {
    if (!post) return null;
    const current = post.current();
    const editable = !canvas.view.isDestroyed && canvas.view.editable;
    return { contentId: current.id, contentType: current.type, title: current.title, excerpt: current.excerpt ?? "",
      editableTitle: editable && data.type.supports.includes("title"),
      editableExcerpt: editable && (current.type === "page" || data.type.supports.includes("excerpt")) };
  }, (field, value) => {
    post?.edit({ [field]: value });
    autosave.current?.markChanged();
  });
  const siteIdentity = new SiteIdentityStore(context);
  const relatedDiscussions = new RelatedDiscussions(context);
  const discussionChanges = new EventTarget();
  const canvas = createCanvas(canvasHost, {
    isIsolatedEditor: !!data.region,
    regionNavigation: !!data.region || (!navigationDocument && data.type.name !== "navigation-overlay"),
    postText,
    ...(navigationDocument ? { topLevelBlocks: ["core/navigation-link", "core/navigation-submenu", "core/page-list", "core/home-link"] } : {}),
    siteIdentity,
    relatedDiscussions,
    definitions,
    tree: record.body,
    bindingForm:
      !data.region && data.metaBoxes
        ? document.querySelector<HTMLFormElement>(data.metaBoxes.selector)
        : null,
    featuredMediaId: () => (post ? post.current().featuredMediaId : record.featuredMediaId),
    discussion: data.region ? undefined : {
      changes: discussionChanges,
      get: () => ({ contentId: (post?.current() ?? record).id, contentType: data.type.name, commentsOpen: (post?.current() ?? record).commentsOpen, supportsComments: data.type.supports.includes("comments") }),
      setOpen: (open) => { post?.edit({ commentsOpen: open }); },
    },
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
      if (isInitialMathProjection(transaction)) {
        post?.applyMathProjection?.(canvas.getTree());
      } else if (transaction.docChanged && !isFieldEditOnly(transaction) && !isNavigationMenuOnly(canvas.codec, transaction)) {
        post?.markBodyChanged(!data.region && isHistoryTransaction(transaction) ? canvas.getTree() : undefined);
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
        return { title: current.title, excerpt: current.excerpt, customFields: current.customFields ?? {} };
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
          content.id = created.id;
          if (created.id !== null && !navigationDocument) startAutosave(created.id);
        },
      });
  // 所有保存入口（包括直接调用文章服务）共享源码提交门禁。
  const persistedPost = post;
  post = {
    ...persistedPost,
    isDirty: () => persistedPost.isDirty() || hasPendingHtml(canvas.view.state),
    async save(kind, status) {
      if (!flushBlockHtml(canvas.view, canvas.codec)) return { ok: false };
      const result = await persistedPost.save(kind, status);
      // 同原生正式保存：成功后结束当前历史组，下一次编辑可撤销至刚保存的状态。
      // 自动保存不经过这里；失败或已卸载的编辑器不改变历史。
      if (result.ok && !canvas.view.isDestroyed)
        canvas.view.dispatch(closeHistory(canvas.view.state.tr));
      return result;
    },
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
  if (record.id !== null && !data.region && !navigationDocument) startAutosave(record.id);
  updatePreview();
  // 管理详情只把定位意图带到独立菜单宿主；创建的临时项目仍由作者明确保存。
  if (navigationDocument && context.user.capabilities.includes("site:themes")) {
    const params = new URLSearchParams(window.location.search || new URL(context.page.url, window.location.href).search);
    if (params.get("editor") === "block") {
      let selectedPos: number | null = null;
      const { view } = canvas;
      if (params.get("addNavigationLink") === "1") {
        const link = canvas.schema.nodes[nodeName("core/navigation-link")];
        if (link) {
          selectedPos = view.state.doc.content.size;
          const tr = closeHistory(view.state.tr).insert(selectedPos, link.create({ id: newId() }));
          tr.setSelection(TextSelection.create(tr.doc, selectedPos + 1));
          view.dispatch(tr);
          view.dispatch(closeHistory(view.state.tr));
        }
      } else {
        const raw = params.get("navigationItem");
        const index = raw !== null && /^\d+$/.test(raw) ? Number(raw) : -1;
        if (Number.isSafeInteger(index) && index >= 0) {
          let current = 0;
          view.state.doc.descendants((node, pos) => {
            if (["core_navigation_link", "core_navigation_submenu", "core_page_list"].includes(node.type.name) && current++ === index) selectedPos = pos;
          });
          if (selectedPos !== null) view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, selectedPos)));
        }
      }
      if (selectedPos !== null) queueMicrotask(() => { if (!view.isDestroyed) { view.focus(); view.nodeDOM(selectedPos!)?.parentElement?.scrollIntoView?.({ block: "nearest" }); } });
    }
  }
  let featured = record.featuredMediaId;
  const unsubscribePreview = post.subscribe(() => {
    postText?.notify();
    discussionChanges.dispatchEvent(new Event(POST_DISCUSSION_CHANGED));
    canvas.events.dispatchEvent(new Event(POST_DISCUSSION_CHANGED));
    const next = post!.current().featuredMediaId;
    if (next !== featured) {
      featured = next;
      canvas.events.dispatchEvent(new Event("npe:featured-media"));
      store?.notify();
    }
    schedulePreview();
  });
  const ui = createUiStore({}, data.preferenceScope);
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
  const stopPreferences = watchEditorPreferences(services, canvasHost);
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
  const navigationPanel = element.hasAttribute("data-np-navigation-workspace")
    ? element.closest("[data-np-navigation-manager]")?.querySelector<HTMLElement>("[data-nav-workspace-panel]")
    : undefined;
  render(h(App, { services, canvasHost, navigationPanel: navigationPanel ?? null }), root);
  void loadPalette(context.apiBase).then((palette) => store?.setPalette(palette));
  if (record.id === null && data.type.supports.includes("title")) {
    queueMicrotask(() => element.querySelector<HTMLElement>(".npe-post-title")?.focus());
  }
  return {
    services,
    destroy() {
      stopPreferences();
      navigationOverlays(services).destroy();
      relatedDiscussions.dispose();
      globals.destroy();
      unsubscribePreview();
      media.changes?.removeEventListener("change", refreshMediaPreview);
      postText?.destroy();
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
  loadCatalog: (apiBase: string) => Promise<BlockCatalog>,
): () => void {
  let app: MountedApp | null = null;
  let disposed = false;
  void (async () => {
    try {
      const [catalog, record] = await Promise.all([
        loadCatalog(context.apiBase),
        data.region
          ? loadRegion(context, data.region)
          : data.contentId === null
            ? Promise.resolve(emptyPost(data.type.name))
            : loadPost(context, data.type.name, data.contentId, data),
      ]);
      if (disposed) return;
      app = startApp(element, context, data, catalog.items, record, catalog.bindingEditors);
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
