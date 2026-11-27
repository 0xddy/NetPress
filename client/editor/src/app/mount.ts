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
import { createCanvas, type Canvas } from "../canvas/create";
import { coverColorProjection } from "../canvas/cover-color";
import { imageSourceProjection } from "../canvas/views/image";
import { isInitialMathProjection } from "../canvas/math-projection";
import { SiteIdentityStore } from "../site-identity";
import { isNavigationMenuOnly, navigationMenus } from "../navigation-menus";
import { isFieldEditOnly } from "../bindings/field-edits";
import { PostTextPort } from "../post-text";
import { POST_DISCUSSION_CHANGED } from "../post-discussion";
import { RelatedDiscussions } from "../related-discussions";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { flushCodeDraft, hasCodeDraft } from "./code-draft";
import { materializeHooks, POST_CONTENT } from "../canvas/hooked";
import type { MountContext } from "../context";
import { loadPalette } from "../inspector/palette";
import { watchEditorPreferences } from "./preferences-runtime";
import { createMediaService } from "../media/service";
import { createPatternService } from "../patterns/service";
import { NAVIGATION_ROOT_BLOCKS, type BlockDefinition } from "../schema/definitions";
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
import { isPublished } from "./actions";
import { setTemplatePartContentOnly } from "../canvas/editing-mode";
import { loadWorkspaceTemplatePart, workspaceSiteServices, workspaceTemplatePart, workspaceTemplatePartPreviews } from "./workspace-template-part";
import { connectWorkspaceNavigation } from "./workspace-navigation";
import { setRelatedPatternLifecycle } from "./related-patterns";
import { isWorkspaceUrl, notifyWorkspace, registerWorkspaceSource, relatedPatternOwner, type WorkspaceChange } from "../../../site-workspace";

/** 起好的外壳（测试用）。 */
export interface MountedApp {
  readonly services: AppServices;
  attach(element: HTMLElement): void;
  detach(): void;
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
  workspace = false,
): MountedApp {
  const sharedTemplatePart = workspace && data.region?.partHistory
    ? workspaceTemplatePart(context, data.region, record, { definitions, bindingEditors, imageDefaultSize: data.site.imageDefaultSize })
    : undefined;
  // 钩子区块实体化进内容（同 WP 编辑器拿到的内容已插好钩子区块）；正文的根是 core/post-content，区域的根不是锚点
  const known = new Map(definitions.map((definition) => [definition.name, definition]));
  if (!sharedTemplatePart) record = {
    ...record,
    body: materializeHooks(known, record.body, data.region || data.type.name === "navigation" ? null : POST_CONTENT),
  };
  const navigationDocument = data.type.name === "navigation" && !data.region;
  const menus = workspace && navigationDocument ? navigationMenus(context) : undefined;
  const menu = menus?.editable && record.id !== null ? menus.openDocument({ ...record, id: record.id }) : undefined;
  if (menu) record = { ...record, ...menu.record, body: menu.body };
  const canvasHost = sharedTemplatePart?.host ?? document.createElement("div");
  const announcementHost = document.createElement("np-editor-announcer");
  announcementHost.style.display = "contents";
  const announcer = createAnnouncer(announcementHost);
  let activeElement: HTMLElement | null = null;
  const content = data.region ? { id: null, type: null } : { id: record.id, type: data.type.name };
  const media = sharedTemplatePart?.canvas.media ?? createMediaService(context, undefined, record.id, data.site.imageDefaultSize);
  const plugins = {
    ...createPluginSupport(context, content, bindingEditors),
    ...(workspace && data.region?.parts?.length && { templatePartPreviews: workspaceTemplatePartPreviews(context, data.region.parts) }),
  };
  const refreshMediaPreview = () => plugins.preview.invalidate?.();
  if (!sharedTemplatePart) media.changes?.addEventListener("change", refreshMediaPreview);
  if (data.region) plugins.preview.setContext?.({
    contentId: data.region.sampleContentId ?? null, contentType: null,
    templateSlug: data.region.templateSlug ?? data.region.name,
  });
  const patterns = createPatternService(context, {
    contentId: record.id,
    contentType: data.type.name,
    previewContext: data.region ? { templateSlug: data.region.name } : undefined,
  });
  const patternUpdates = typeof window.BroadcastChannel === "function"
    ? new window.BroadcastChannel(`netpress:patterns:${context.apiBase}`) : null;
  const refreshPattern = (id: number) => {
    patterns.refresh(id);
    plugins.preview.invalidate?.();
  };
  patternUpdates?.addEventListener("message", ({ data: id }: MessageEvent<unknown>) => {
    if (typeof id === "number" && Number.isSafeInteger(id) && id > 0) refreshPattern(id);
  });
  const autosave = createAutosaveHub();
  let store: EditorStore | null = null;
  let post: AppServices["post"] | null = null;
  let pendingHtml = false;
  let previewBodyDirty = true;
  let previewBody = record.body;
  let previewTimer: ReturnType<typeof setTimeout> | null = null;
  const schedulePreview = () => {
    if (previewTimer !== null) clearTimeout(previewTimer);
    previewTimer = setTimeout(updatePreview, 300);
  };
  const updatePreview = () => {
    previewTimer = null;
    if (!post || data.region) return;
    const current = post.current();
    if (previewBodyDirty) {
      previewBody = canvas.getTree();
      previewBodyDirty = false;
    }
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
        featuredImageUrl: current.featuredImageUrl,
        featuredImageAlt: current.featuredImageAlt,
        terms: current.terms,
        fields: current.fields,
        body: previewBody,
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
  const workspaceFeed = workspace ? workspaceSiteServices(context) : undefined;
  const { siteIdentity, relatedDiscussions } = workspaceFeed ?? {
    siteIdentity: new SiteIdentityStore(context), relatedDiscussions: new RelatedDiscussions(context),
  };
  const discussionChanges = new EventTarget();
  const canvas: Canvas = sharedTemplatePart?.canvas ?? createCanvas(canvasHost, {
    isIsolatedEditor: !!data.region,
    inlinePatternSections: data.region?.versioned && !data.region.partHistory ? true : undefined,
    regionNavigation: !!data.region || (!navigationDocument && data.type.name !== "navigation-overlay"),
    postText,
    ...(navigationDocument ? { topLevelBlocks: NAVIGATION_ROOT_BLOCKS } : {}),
    siteIdentity,
    relatedDiscussions,
    definitions,
    tree: record.body,
    bindingForm:
      !data.region && data.metaBoxes
        ? document.querySelector<HTMLFormElement>(data.metaBoxes.selector)
        : null,
    editQueryFields: !data.region && !workspace && !navigationDocument && data.type.name !== "navigation-overlay",
    queryFieldDrafts: workspaceFeed?.queryFieldDrafts,
    featuredMediaId: () => (post ? post.current().featuredMediaId : record.featuredMediaId),
    setFeaturedMediaId: !data.region && data.type.supports.includes("featuredImage") ? id => {
      if (!post || canvas.view.isDestroyed || !canvas.view.editable) return;
      post.edit({ featuredMediaId: id, featuredImageUrl: null, featuredImageAlt: null });
      autosave.current?.markChanged();
    } : undefined,
    featuredImage: () => {
      const current = post ? post.current() : record;
      return {
        mediaId: current.featuredMediaId,
        url: current.featuredImageUrl,
        alt: current.featuredImageAlt,
      };
    },
    setFeaturedImage: !data.region && data.type.supports.includes("featuredImage") ? next => {
      if (!post || canvas.view.isDestroyed || !canvas.view.editable) return;
      post.edit({
        featuredMediaId: next.mediaId,
        featuredImageUrl: next.mediaId !== null ? null : next.url,
        featuredImageAlt: next.mediaId !== null || !next.url ? null : next.alt,
      });
      autosave.current?.markChanged();
    } : undefined,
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
        previewBodyDirty = true;
        post?.applyMathProjection?.(canvas.getTree());
      } else if (transaction.docChanged && !transaction.getMeta("workspaceNavigationSync") &&
          !isFieldEditOnly(transaction) && !isNavigationMenuOnly(canvas.codec, transaction)) {
        previewBodyDirty = true;
        const mediaProjection = transaction.getMeta(coverColorProjection) === true || transaction.getMeta(imageSourceProjection) === true;
        const body = mediaProjection || isHistoryTransaction(transaction) ? canvas.getTree() : undefined;
        if (mediaProjection && body && post?.applyInitialMediaProjection?.(body)) return;
        post?.markBodyChanged(body);
        autosave.current?.markChanged();
        schedulePreview();
      }
    },
  });
  const templateScope = data.contentTemplateTheme ? `${data.contentTemplateTheme}:${data.type.name}` : undefined;
  const ui = createUiStore(
    data.showContentTemplate == null ? {} : { showContentTemplate: data.showContentTemplate },
    data.preferenceScope,
    templateScope,
  );
  store = createStore(canvas, context, media, ui);
  const supportsAutosave = !data.region && !navigationDocument && data.type.supports.includes("revisions");
  const startAutosave = (id: number) => {
    autosave.current?.destroy();
    autosave.current = createAutosave({
      context,
      content: { id, type: data.type.name },
      getTree: () => canvas.getTree(),
      beforeSave: () =>
        !hasPendingHtml(canvas.view.state) &&
        !hasCodeDraft(ui) &&
        !blockGlobals(store!).pending &&
        !canvas.hasPendingUploads(),
      getFields: () => {
        const current = post!.current();
        return {
          title: current.title,
          excerpt: current.excerpt,
          fields: current.fields,
          customFields: current.customFields ?? {},
          version: current.version >= 0 ? current.version : undefined,
        };
      },
      announce: announcer.announce,
      onState: (saving, ok, error) =>
        autosave.set(
          saving
            ? { saving: true, retrying: autosave.get().error !== null }
            : {
                saving: false,
                retrying: false,
                savedAt: ok ? Date.now() : autosave.get().savedAt,
                error: ok ? null : error ?? autosave.get().error,
              },
        ),
    });
  };
  const unsubscribeUploads = canvas.subscribeUploads(() => {
    if (!canvas.hasPendingUploads() && autosave.current?.pending) {
      autosave.current.markChanged();
    }
  });
  const uploadBlockMessage = () =>
    canvas.hasPendingUploads() ? __("Files.WaitForUploadsBeforeSaving") : null;
  post = sharedTemplatePart?.post ?? (data.region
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
        canSave: uploadBlockMessage,
        replaceUrl: (url) => {
          if (activeElement?.isConnected) window.history.replaceState(window.history.state, "", url);
        },
        onCreated: (created) => {
          content.id = created.id;
          if (created.id !== null && supportsAutosave) startAutosave(created.id);
        },
      }));
  const sharedNavigation = menus && menu ? connectWorkspaceNavigation(menus, menu, canvas, post) : undefined;
  if (sharedNavigation) post = sharedNavigation.post;
  // 所有保存入口（包括直接调用文章服务）共享源码提交与在途上传门禁。
  const persistedPost = post;
  const hasPendingSource = () => hasPendingHtml(canvas.view.state) || hasCodeDraft(ui);
  if (!sharedTemplatePart) post = {
    ...persistedPost,
    isDirty: () => persistedPost.isDirty() || hasPendingSource(),
    async save(kind, status) {
      if (!flushCodeDraft(ui) || !flushBlockHtml(canvas.view, canvas.codec)) return { ok: false };
      const blocked = uploadBlockMessage();
      if (blocked) return { ok: false, message: blocked };
      const result = await persistedPost.save(kind, status);
      // 同原生正式保存：成功后结束当前历史组，下一次编辑可撤销至刚保存的状态。
      // 自动保存不经过这里；失败或已卸载的编辑器不改变历史。
      if (result.ok && !canvas.view.isDestroyed) {
        const saved = persistedPost.get().record;
        if (!persistedPost.isDirty() && !hasPendingSource()) {
          // 正式保存已经包含当前输入，旧备份请求的结果不能再覆盖新的保存状态。
          if (autosave.current && saved.id !== null) startAutosave(saved.id);
          autosave.set({ saving: false, error: null, retrying: false });
        }
        services.notices.dismissKey("editor-preview");
        canvas.view.dispatch(closeHistory(canvas.view.state.tr));
        if (saved.type === "pattern" && saved.id !== null) {
          refreshPattern(saved.id);
          patternUpdates?.postMessage(saved.id);
        }
      }
      return result;
    },
    subscribe(listener) {
      const unsubscribePost = persistedPost.subscribe(listener);
      let pending = hasPendingSource();
      const unsubscribeCanvas = store!.subscribe(() => {
        const next = hasPendingSource();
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
  if (record.id !== null && supportsAutosave) startAutosave(record.id);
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
  let featured = JSON.stringify([record.featuredMediaId, record.featuredImageUrl, record.featuredImageAlt]);
  const unsubscribePreview = post.subscribe(() => {
    postText?.notify();
    discussionChanges.dispatchEvent(new Event(POST_DISCUSSION_CHANGED));
    canvas.events.dispatchEvent(new Event(POST_DISCUSSION_CHANGED));
    const current = post!.current();
    const next = JSON.stringify([current.featuredMediaId, current.featuredImageUrl, current.featuredImageAlt]);
    if (next !== featured) {
      featured = next;
      canvas.events.dispatchEvent(new Event("npe:featured-media"));
      store?.notify();
    }
    schedulePreview();
  });
  const services: AppServices = {
    siteIdentity,
    store,
    ui,
    post,
    data,
    context,
    workspace,
    ...(sharedTemplatePart && { sharedTemplatePart }),
    ...(sharedNavigation && { sharedNavigation: true }),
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
  // 使用独立标签，避免增强导航把编辑器根复用为服务端目录的 div。
  const root = document.createElement("np-editor-app");
  root.className = "npe-app-root";
  root.style.display = "block";
  let appDestroyed = false;
  let stopPreferences: (() => void) | undefined;
  const unsubscribePart = sharedTemplatePart?.subscribe(transaction => store?.notify(transaction));
  void loadPalette(context.apiBase).then((palette) => { if (!appDestroyed) store?.setPalette(palette); });
  if (record.id === null && data.type.supports.includes("title")) {
    queueMicrotask(() => element.querySelector<HTMLElement>(".npe-post-title")?.focus());
  }
  const app: MountedApp = {
    services,
    attach(target) {
      activeElement = target;
      if (sharedTemplatePart) {
        setTemplatePartContentOnly(canvas.view, false);
        canvas.view.dispatch(closeHistory(canvas.view.state.tr));
      }
      target.append(announcementHost, root);
      const navigationPanel = target.hasAttribute("data-np-navigation-workspace")
        ? target.closest("[data-np-navigation-manager]")?.querySelector<HTMLElement>("[data-nav-workspace-panel]")
        : undefined;
      stopPreferences = watchEditorPreferences(services, canvasHost);
      render(h(App, { services, canvasHost, navigationPanel: navigationPanel ?? null }), root);
      target.querySelector(":scope > [data-np-editor-loading]")?.remove();
    },
    detach() {
      stopPreferences?.();
      stopPreferences = undefined;
      activeElement = null;
      render(null, root);
      root.remove();
      announcementHost.remove();
    },
    destroy() {
      appDestroyed = true;
      app.detach();
      navigationOverlays(services).destroy();
      if (!workspace) relatedDiscussions.dispose();
      globals.destroy();
      unsubscribePreview();
      unsubscribeUploads();
      patternUpdates?.close();
      media.changes?.removeEventListener("change", refreshMediaPreview);
      postText?.destroy();
      if (previewTimer !== null) clearTimeout(previewTimer);
      autosave.current?.destroy();
      unsubscribePart?.();
      sharedNavigation?.disconnect();
      if (!sharedTemplatePart) canvas.destroy();
      announcer.destroy();
    },
  };
  app.attach(element);
  return app;
}

interface WorkspaceEditor {
  readonly app: MountedApp;
  pending(): boolean;
  destroy(): void;
}

const retainedEditors = new Map<string, WorkspaceEditor>();
let retainedUnloadBound = false;

function clearRetainedEditors(event: PageTransitionEvent): void {
  if (event.persisted) return;
  for (const entry of retainedEditors.values()) entry.destroy();
  retainedEditors.clear();
}

function retainWorkspaceEditor(key: string, entry: WorkspaceEditor): void {
  // 仅回收干净或同键旧实例，绝不按数量淘汰仍含未保存改动的根模板画布。
  for (const [existingKey, existing] of retainedEditors) {
    if (existingKey === key || !existing.pending()) {
      retainedEditors.delete(existingKey);
      if (existing !== entry) existing.destroy();
    }
  }
  retainedEditors.set(key, entry);
  if (!retainedUnloadBound) {
    retainedUnloadBound = true;
    window.addEventListener("pagehide", clearRetainedEditors);
  }
}

function editorKey(context: MountContext, data: EditorPageData, id = data.contentId): string {
  return entityKey(context, data.region?.apiPath ?? data.type.name, data.region ? null : id);
}

function entityKey(context: MountContext, type: string, id: number | string | null = null): string {
  return JSON.stringify([context.apiBase, context.user.id, type, id]);
}

function registerWorkspaceEditor(app: MountedApp, key: string): WorkspaceEditor {
  const { post, data, context, store } = app.services;
  const overlays = navigationOverlays(app.services);
  const globals = blockGlobals(store);
  const menus = navigationMenus(context);
  const related = store.canvas.relatedDiscussions;
  const query = app.services.workspace ? workspaceSiteServices(context) : undefined;
  const subscriptions = [post.subscribe(notifyWorkspace), overlays.subscribe(notifyWorkspace), globals.subscribe(notifyWorkspace),
    menus.subscribe(notifyWorkspace), related?.subscribe(notifyWorkspace),
    query?.queryFieldDrafts.subscribeAll(notifyWorkspace)];
  const saveContent = async () => {
    const result = await post.save(data.region || isPublished(post.current().status) ? "save" : "draft");
    if (!result.ok && result.message) throw new Error(result.message);
    return result.ok;
  };
  const unregister = registerWorkspaceSource(() => {
    const linked = overlays.linkedParts;
    const changeKey = editorKey(context, data, post.current().id);
    const linkedChange = overlays.linkedWorkspaceChange(changeKey);
    const changes: WorkspaceChange[] = linkedChange ? [linkedChange] : [];
    if (!overlays.linkedTemplate) changes.push({
      key: changeKey,
      label: data.type.label,
      title: () => post.current().title || data.region?.label || data.type.label,
      dirty: () => !overlays.linkedTemplate && !app.services.sharedTemplatePart && !app.services.sharedNavigation && post.isDirty(),
      save: saveContent,
      ...(!data.region && { conflictResolution: {
        available: () => post.get().conflict,
        async overwrite() {
          const id = post.current().id;
          if (id === null || !post.get().conflict || post.get().saving) return false;
          const latest = await loadPost(context, data.type.name, id, data);
          if (!post.get().conflict || post.get().saving || latest.status === "trashed") return false;
          post.rebase(latest.version);
          return saveContent();
        },
      } }),
    });
    for (const session of overlays.pending) if (!linked.has(session) && !session.part?.shared) changes.push({
      key: entityKey(context, session.part?.apiPath ?? `navigation-overlay:${session.record.theme}:${session.record.slug}`),
      label: __("Navigation.TemplatePart"),
      title: () => session.record.title,
      dirty: () => overlays.dirty(session),
      async save() { await overlays.save(session); return true; },
    });
    for (const menu of menus.pending) changes.push({
      key: entityKey(context, "navigation", menu.record.id),
      label: __("CommandPalette.Navigation"),
      title: () => menu.title ?? menu.record.title,
      dirty: () => menus.pending.includes(menu),
      async save() { await menus.save(menu); return true; },
    });
    const fieldChanges = query?.queryFields.changes() ?? [];
    changes.push(...fieldChanges);
    const combined = new Set(fieldChanges.map((change) => change.key));
    for (const item of related?.pending ?? []) {
      const relatedKey = entityKey(context, `discussion:${item.key}`);
      if (combined.has(relatedKey)) continue;
      changes.push({
        key: relatedKey,
        label: __("Rows.Discussion"),
        title: () => item.owner.title,
        dirty: () => related!.pending.some((draft) => draft.key === item.key),
        async save() { await related!.save([item.key]); return true; },
      });
    }
    if (globals.pending) changes.push({
      key: `${key}:global-styles`,
      label: __("SiteChanges.GlobalStyles"),
      title: () => __("SiteChanges.SeparatorBlocks"),
      dirty: () => globals.pending,
      async save() { await globals.save(); return true; },
    });
    return changes;
  });
  let destroyed = false;
  const editor = {
    app,
    pending: () => post.isDirty() || post.get().saving !== null || overlays.pending.length > 0 || overlays.linkedParts.size > 0 || globals.pending ||
      overlays.hasLinkedHistory || menus.pending.length > 0 || !!related?.pending.length ||
      !!query?.queryFieldDrafts.pending.length,
    destroy() {
      if (destroyed) return;
      destroyed = true;
      unregister();
      window.removeEventListener("pagehide", unload);
      for (const unsubscribe of subscriptions) unsubscribe?.();
      app.destroy();
    },
  };
  const unload = (event: PageTransitionEvent) => { if (!event.persisted) editor.destroy(); };
  if (relatedPatternOwner()) {
    setRelatedPatternLifecycle(editor.pending, editor.destroy);
    window.addEventListener("pagehide", unload);
  }
  return editor;
}

/** 入口：取定义与文章再起外壳；返回卸载函数。 */
export function mountApp(
  element: HTMLElement,
  context: MountContext,
  data: EditorPageData,
  loadCatalog: (apiBase: string) => Promise<BlockCatalog>,
): () => void {
  let app: MountedApp | null = null;
  let workspace: WorkspaceEditor | undefined;
  let disposed = false;
  const url = new URL(location.href);
  const key = isWorkspaceUrl(url) ? editorKey(context, data) : null;
  const register = key !== null || relatedPatternOwner() !== null || ["page", "post", "pattern"].includes(data.type.name);
  const retained = key === null ? undefined : retainedEditors.get(key);
  if (key !== null && retained) {
    retainedEditors.delete(key);
    workspace = retained;
    app = retained.app;
    Object.assign(app.services.data.urls, data.urls);
    Object.assign(app.services.context.csrf, context.csrf);
    Object.assign(app.services.context.page, context.page);
    app.attach(element);
    if (data.region?.partHistory && app.services.sharedTemplatePart?.canRefresh)
      void loadWorkspaceTemplatePart(context, data.region).catch(() => {});
  } else {
    const recovery = element.querySelector<HTMLTemplateElement>(":scope > template[data-np-mount-recovery]");
    const load = () => {
      void (async () => {
        try {
          const [catalog, record] = await Promise.all([
            loadCatalog(context.apiBase),
            data.region
              ? (key !== null && data.region.partHistory ? loadWorkspaceTemplatePart : loadRegion)(context, data.region)
              : data.contentId === null
                ? Promise.resolve({ ...emptyPost(data.type.name), commentsOpen: data.type.defaultCommentsOpen ?? true })
                : loadPost(context, data.type.name, data.contentId, data),
          ]);
          if (disposed || !element.isConnected) return;
          app = startApp(element, context, data, catalog.items, record, catalog.bindingEditors, key !== null);
          if (register) workspace = registerWorkspaceEditor(app, key ?? editorKey(context, data));
        } catch (error) {
          if (disposed || !element.isConnected) return;
          console.error("[editor] 打开编辑器失败", error); // i18n: ignore — 开发者诊断。
          const note = document.createElement("p");
          note.className = "np-banner np-banner--danger npe-app-error";
          note.setAttribute("role", "alert");
          note.textContent = sprintf(
            __("Mount.CouldNotOpenTheEditor"),
            error instanceof Error ? error.message : String(error),
          );
          if (recovery) {
            note.append(" ", recovery.content.cloneNode(true));
          } else {
            const retry = document.createElement("button");
            retry.type = "button";
            retry.className = "np-btn np-btn--sm";
            retry.textContent = __("Preview.Retry");
            retry.addEventListener("click", () => {
              retry.disabled = true;
              load();
            });
            note.append(" ", retry);
          }
          element.replaceChildren(note);
        }
      })();
    };
    load();
  }
  return () => {
    disposed = true;
    if (workspace) {
      if (key !== null && workspace.pending()) {
        workspace.app.detach();
        retainWorkspaceEditor(editorKey(context, data, workspace.app.services.post.current().id), workspace);
      } else {
        workspace.destroy();
      }
    } else {
      app?.destroy();
    }
    app = null;
  };
}
