/**
 * 保存、发布、预览这几个动作（同 WordPress 的 core/editor savePost + 保存后的提示条）：
 * 顶栏、发布面板、快捷键（Ctrl S）都走这里。成功后底部出提示条（「草稿已保存。查看预览 ↗」「文章已发布。查看文章」），
 * 失败也是提示条（WP 是错误通知；这里同样放在底部）。
 */
import { __, isAbortError, sprintf } from "@netpress/editor-sdk";
import { flushBlockHtml } from "../canvas/inline-html";
import { isTemplatePartContentOnly } from "../canvas/editing-mode";
import { editPostText } from "../canvas/post-text";
import type { AppServices } from "./services";
import { navigationOverlays } from "./navigation-overlays";
import { navigationMenus } from "../navigation-menus";
import { canReviewWorkspace, openWorkspaceReview } from "../../../site-workspace";
import { flushCodeDraft } from "./code-draft";
import { blockGlobals } from "./block-global";

/** 可视化标题与代码编辑器共用的标题编辑入口：同步文章状态与自动保存脏标记。 */
export function editPostTitle(app: AppServices, raw: string): void {
  const title = raw.replace(/[\r\n]+/g, " ");
  const canvas = app.store.canvas;
  if (canvas.postText) editPostText(canvas.view, canvas.postText, "title", title);
  else app.post.edit({ title });
  app.autosave.current?.markChanged();
}

/** 任一画布仍有在途媒体上传时，阻止保存并提示作者等待。 */
export function blockedByUploads(app: AppServices, key = "editor-save"): boolean {
  const root = app.overlayRoot ?? app;
  if (!app.store.canvas.hasPendingUploads() && !root.store.canvas.hasPendingUploads()) return false;
  const message = __("Files.WaitForUploadsBeforeSaving");
  app.notices.notify(message, undefined, key, { persistent: true });
  app.announce(message);
  return true;
}

/** 切换整页编辑模式前提交区块源码，验证失败时保留当前界面。 */
export function switchEditorMode(app: AppServices, mode: "visual" | "code"): void {
  const { view, codec } = app.store.canvas;
  if ((mode === "visual" && !flushCodeDraft(app.ui)) || !flushBlockHtml(view, codec)) return;
  if (mode === "code" && app.overlayRoot && isTemplatePartContentOnly(view.state)) {
    navigationOverlays(app).selectListDocument(null);
    switchEditorMode(app.overlayRoot, mode);
    return;
  }
  app.ui.set(mode === "code" ? { mode, secondary: null } : { mode });
}

/** 内容的状态。 */
export const STATUS = {
  draft: "draft",
  pending: "pending",
  scheduled: "scheduled",
  published: "published",
  private: "private",
  trashed: "trashed",
} as const;

/** 已经公开出去的（主按钮叫「保存」、不显示「保存草稿」）。 */
export function isPublished(status: string): boolean {
  return status === STATUS.published || status === STATUS.private || status === STATUS.scheduled;
}

/** 有其他站点实体待保存时先复核；当前文档可以直接保存。 */
export function workspaceNeedsReview(app: AppServices, pending: number): boolean {
  return pending > 0 && canReviewWorkspace() && (
    pending > Number(app.post.isDirty()) || Boolean((app.overlayRoot ?? app).workspace && (
      app.overlayRoot || app.data.type.name === "navigation" || app.sharedTemplatePart?.hasLinkedChanges ||
      navigationOverlays(app).linkedParts.size
    ))
  );
}

/** 发布时间在将来（主按钮叫「计划…」）。 */
export function isFuture(publishedAt: string | null, now = Date.now()): boolean {
  if (!publishedAt) return false;
  const at = Date.parse(publishedAt);
  return Number.isFinite(at) && at > now;
}

/** 草稿预览地址（/_np/preview/{id}）。 */
export function previewUrl(id: number): string {
  return `/_np/preview/${id}`;
}

function failed(app: AppServices, message: string | undefined, key = "editor-save") {
  app.notices.notify(
    message ? sprintf(__("Errors.SaveFailedWithReason"), message) : __("Actions.SavingFailed"),
    undefined,
    key,
    { persistent: true },
  );
}

/** 由作者重试自动保存；源码仍经过既有提交门禁，取消不显示为断网。 */
export async function retryAutosave(app: AppServices): Promise<boolean> {
  const saver = app.autosave.current;
  if (!saver || app.autosave.get().saving || !flushCodeDraft(app.ui) ||
    !flushBlockHtml(app.store.canvas.view, app.store.canvas.codec)) return false;
  saver.markChanged();
  try {
    return await saver.flush();
  } catch (error) {
    if (!isAbortError(error)) app.autosave.set({
      saving: false, retrying: false, error: __("Autosave.AutosaveFailedPleaseTryAgainLater"),
    });
    return false;
  }
}

/** 只有当前模板之外的实体待保存时才需要站点更改复核。 */
export function navigationOverlayNeedsReview(app: AppServices): boolean {
  const overlays = navigationOverlays(app);
  const root = overlays.root;
  return root.post.isDirty() || overlays.linkedParts.size > 0 || navigationMenus(root.context).pending.length > 0 ||
    !!root.store.canvas.relatedDiscussions?.pending.length ||
    !!(root.workspace && root.store.canvas.queryFieldDrafts?.pending.length) ||
    !!root.siteIdentity?.pending.length || blockGlobals(root.store).pending ||
    overlays.pending.some((session) => session !== overlays.active);
}

/** 模板按钮与快捷键共用入口；独立保存只更新当前模板，混合更改交由复核面板。 */
export async function saveNavigationOverlay(app: AppServices): Promise<boolean> {
  const overlays = navigationOverlays(app);
  const session = overlays.active;
  const root = overlays.root;
  if (!app.overlayRoot || !session || session.app !== app || overlays.busy ||
    root.post.get().saving !== null || navigationMenus(root.context).busy || blockGlobals(root.store).busy || !flushCodeDraft(app.ui) || blockedByUploads(app)) return false;
  if (navigationOverlayNeedsReview(app)) {
    app.ui.set({ publishPanel: "save" });
    return false;
  }
  if (!overlays.dirty(session)) return true;
  overlays.busy = true;
  overlays.notify();
  try {
    await overlays.save(session);
    const label = __("Navigation.TemplatePart");
    app.notices.notify(sprintf(__("Notices.ItemUpdated"), label), undefined, "editor-save");
    app.announce(sprintf(__("Actions.ItemUpdated"), label));
    return true;
  } catch (error) {
    failed(app, error instanceof Error ? error.message : undefined);
    return false;
  } finally {
    overlays.busy = false;
    overlays.notify();
  }
}

/** 相关文章的保存必须经过审阅；面板已占用保存协调器时由选项逐个执行。 */
function reviewRelatedDiscussions(app: AppServices): boolean {
  const root = app.overlayRoot ?? app;
  if (root.workspace && root.store.canvas.queryFieldDrafts?.pending.length && canReviewWorkspace() &&
    !navigationOverlays(root).busy) {
    openWorkspaceReview();
    return true;
  }
  const related = root.store.canvas.relatedDiscussions;
  if ((related?.busy || related?.pending.length) && !navigationOverlays(root).busy) {
    app.ui.set({ publishPanel: "save" });
    return true;
  }
  return false;
}

/** 保存草稿（未发布的内容；待审的保持待审）。 */
export async function saveDraft(app: AppServices): Promise<boolean> {
  if (!flushCodeDraft(app.ui) || blockedByUploads(app) || reviewRelatedDiscussions(app)) return false;
  const outcome = await app.post.save("draft");
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  const id = app.post.get().record.id;
  app.notices.notify(
    __("Notices.DraftSaved"),
    id === null
      ? undefined
      : { label: __("Actions.ViewPreview"), href: previewUrl(id), external: true },
    "editor-save",
  );
  app.announce(__("Actions.DraftSaved"));
  return true;
}

/** 已发布内容的「保存」。 */
export async function update(app: AppServices): Promise<boolean> {
  if (!flushCodeDraft(app.ui) || blockedByUploads(app) || reviewRelatedDiscussions(app)) return false;
  const outcome = await app.post.save("save");
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  const record = app.post.get().record;
  const label = app.data.type.label;
  app.notices.notify(
    sprintf(__("Notices.ItemUpdated"), label),
    record.url ? { label: sprintf(__("Actions.View"), label), href: record.url } : undefined,
    "editor-save",
  );
  app.announce(sprintf(__("Actions.ItemUpdated"), label));
  return true;
}

/** 发布（不能发布的提交审核；发布时间在将来的计划）。成功后打开「发布之后」面板。 */
export async function publish(app: AppServices): Promise<boolean> {
  if (!flushCodeDraft(app.ui) || blockedByUploads(app) || reviewRelatedDiscussions(app)) return false;
  const current = app.post.current();
  const target = !app.data.can.publish
    ? STATUS.pending
    : current.status === STATUS.private
      ? STATUS.private
      : isFuture(current.publishedAt)
        ? STATUS.scheduled
        : STATUS.published;
  const outcome = await app.post.save("publish", target);
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  const record = app.post.get().record;
  const label = app.data.type.label;
  const text =
    record.status === STATUS.pending
      ? sprintf(__("Actions.SubmittedForReview"), label)
      : record.status === STATUS.scheduled
        ? sprintf(__("Actions.Scheduled"), label)
        : record.status === STATUS.private
          ? sprintf(__("Actions.PublishedPrivately"), label)
          : sprintf(__("Actions.Published"), label);
  app.notices.notify(
    text,
    record.url && record.status !== STATUS.pending
      ? { label: sprintf(__("Actions.View"), label), href: record.url }
      : undefined,
    "editor-save",
  );
  app.announce(text);
  app.ui.set({ publishPanel: record.status === STATUS.pending ? null : "post" });
  return true;
}

/** 转为草稿（已发布的撤回）。 */
export async function revertToDraft(app: AppServices): Promise<boolean> {
  const outcome = await app.post.save("save", STATUS.draft);
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  app.notices.notify(
    sprintf(__("Actions.SwitchedToDraft"), app.data.type.label),
    undefined,
    "editor-save",
  );
  return true;
}

/** 移到回收站，回列表。 */
export async function trash(app: AppServices): Promise<boolean> {
  const outcome = await app.post.trash();
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  window.location.assign(app.data.urls.list);
  return true;
}

/**
 * 预览：没存过的先存成草稿；已存在的有改动先自动保存，再带 ?autosave=1 打开。
 * 新窗口在点击的同步阶段先开好（不然会被拦），存好后再换地址。
 */
export function openPreview(app: AppServices): void {
  if (app.data.region || app.overlayRoot) return;
  const { view, codec } = app.store.canvas;
  if (!flushCodeDraft(app.ui) || !flushBlockHtml(view, codec)) return;
  const currentId = app.post.get().record.id;
  // 无需保存时直接打开最终地址，避免空白页导航与紧接着的地址写入相互竞争。
  if (currentId !== null && !app.post.isDirty()) {
    app.notices.dismissKey("editor-preview");
    window.open(previewUrl(currentId), "np-preview");
    return;
  }
  if (blockedByUploads(app, "editor-preview")) return;
  const supportsRevisions = app.data.type.supports.includes("revisions");
  if (currentId !== null && !supportsRevisions && isPublished(app.post.get().record.status)) {
    const message = __("Autosave.SaveChangesToPreview");
    app.notices.notify(message, undefined, "editor-preview", { persistent: true });
    app.announce(message);
    return;
  }
  // 空地址只取得窗口；已有预览窗也不会先被重新导航到 about:blank。
  const popup = window.open("", "np-preview");
  void (async () => {
    try {
      let id = currentId;
      let autosaved = false;
      if (id === null || (!supportsRevisions && !isPublished(app.post.get().record.status))) {
        if (!(await saveDraft(app))) {
          popup?.close();
          return;
        }
        id = app.post.get().record.id;
      } else if (app.post.isDirty()) {
        const saver = app.autosave.current;
        autosaved = (await saver?.flush()) ?? false;
        if (!autosaved && saver?.pending) {
          popup?.close();
          failed(app, app.autosave.get().error ?? undefined, "editor-preview");
          return;
        }
      }
      if (id === null) {
        popup?.close();
        return;
      }
      const url = `${previewUrl(id)}${autosaved ? "?autosave=1" : ""}`;
      app.notices.dismissKey("editor-preview");
      if (popup) {
        if (!popup.closed) popup.location.href = url;
      } else window.open(url, "np-preview");
    } catch (error) {
      popup?.close();
      if (!isAbortError(error)) failed(app, undefined, "editor-preview");
    }
  })();
}
