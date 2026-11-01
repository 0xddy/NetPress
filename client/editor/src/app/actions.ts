/**
 * 保存、发布、预览这几个动作（同 WordPress 的 core/editor savePost + 保存后的提示条）：
 * 顶栏、发布面板、快捷键（Ctrl S）都走这里。成功后底部出提示条（「草稿已保存。查看预览 ↗」「文章已发布。查看文章」），
 * 失败也是提示条（WP 是错误通知；这里同样放在底部）。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { AppServices } from "./services";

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

function failed(app: AppServices, message: string | undefined) {
  app.notices.notify(
    message ? sprintf(__("保存失败：{0}"), message) : __("保存失败。"),
    undefined,
    "editor-save",
  );
}

/** 保存草稿（未发布的内容；待审的保持待审）。 */
export async function saveDraft(app: AppServices): Promise<boolean> {
  const outcome = await app.post.save("draft");
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  const id = app.post.get().record.id;
  app.notices.notify(
    __("草稿已保存。"),
    id === null ? undefined : { label: __("查看预览"), href: previewUrl(id), external: true },
    "editor-save",
  );
  app.announce(__("草稿已保存"));
  return true;
}

/** 已发布内容的「保存」。 */
export async function update(app: AppServices): Promise<boolean> {
  const outcome = await app.post.save("save");
  if (!outcome.ok) {
    if (outcome.message) failed(app, outcome.message);
    return false;
  }
  const record = app.post.get().record;
  const label = app.data.type.label;
  app.notices.notify(
    sprintf(__("{0}已更新。"), label),
    record.url ? { label: sprintf(__("查看{0}"), label), href: record.url } : undefined,
    "editor-save",
  );
  app.announce(sprintf(__("{0}已更新"), label));
  return true;
}

/** 发布（不能发布的提交审核；发布时间在将来的计划）。成功后打开「发布之后」面板。 */
export async function publish(app: AppServices): Promise<boolean> {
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
      ? sprintf(__("{0}已提交审核。"), label)
      : record.status === STATUS.scheduled
        ? sprintf(__("{0}已计划。"), label)
        : record.status === STATUS.private
          ? sprintf(__("{0}已私密发布。"), label)
          : sprintf(__("{0}已发布。"), label);
  app.notices.notify(
    text,
    record.url && record.status !== STATUS.pending
      ? { label: sprintf(__("查看{0}"), label), href: record.url }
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
  app.notices.notify(sprintf(__("{0}已转为草稿。"), app.data.type.label), undefined, "editor-save");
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
  const popup = window.open("about:blank", "np-preview");
  void (async () => {
    let id = app.post.get().record.id;
    let autosaved = false;
    if (id === null) {
      if (!(await saveDraft(app))) {
        popup?.close();
        return;
      }
      id = app.post.get().record.id;
    } else if (app.post.isDirty()) {
      autosaved = (await app.autosave.current?.flush()) ?? false;
    }
    if (id === null) return;
    const url = `${previewUrl(id)}${autosaved ? "?autosave=1" : ""}`;
    if (popup) popup.location.href = url;
    else window.open(url, "np-preview");
  })();
}
