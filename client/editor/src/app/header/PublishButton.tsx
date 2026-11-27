/**
 * 主按钮（照 WordPress 的 PostPublishButtonOrToggle）：
 * - 已发布 / 计划 / 私密：「保存」，没改动时看得见不能点；点了直接保存。
 * - 未发布、能发布：「发布」（发布时间在将来叫「计划…」），点了打开右侧的「发布前检查」面板，面板里再点一次才发
 *   （偏好「总是显示发布前检查」关了就直接发，见 sidebar/publish.ts）；
 * - 不能发布：窄屏显示「发布」，其它宽度显示「提交审核」，均先打开提交审核面板。
 * 正在发 / 存的时候按钮带条纹（is-busy）、文字换成「正在发布…」「正在保存…」。
 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { openWorkspaceReview, pendingWorkspaceChanges, siteWorkspace } from "../../../../site-workspace";
import { isFuture, isPublished, navigationOverlayNeedsReview, saveNavigationOverlay, update, workspaceNeedsReview } from "../actions";
import { Button } from "../components/Button";
import { useApp, usePendingUploads, usePost } from "../services";
import { openPublish } from "../sidebar/publish";
import { useUi } from "../ui";
import { useBlockGlobals } from "../components/useBlockGlobals";
import { useNavigationOverlays } from "../navigation-overlays";
import { useNavigationMenus } from "../../navigation-menus";
import { useSiteIdentity } from "../../site-identity";
import { useRelatedDiscussions } from "../components/useRelatedDiscussions";
import { useViewportMatch } from "../components/useViewportMatch";

/** 主按钮。 */
export function PublishButton() {
  const app = useApp();
  const related = useRelatedDiscussions(app.store.canvas.relatedDiscussions);
  const post = usePost(app.post);
  const uploading = usePendingUploads(app.store.canvas);
  const ui = useUi(app.ui);
  const narrow = useViewportMatch("(max-width: 781px)");
  const globals = useBlockGlobals(app.overlayRoot?.store ?? app.store);
  const overlays = useNavigationOverlays(app);
  const menus = useNavigationMenus(app);
  const identity = useSiteIdentity(app.siteIdentity);
  const workspace = (app.overlayRoot ?? app).workspace;
  const [, refresh] = useState(0);
  useLayoutEffect(() => {
    const { events } = siteWorkspace();
    const update = () => refresh((value) => value + 1);
    events.addEventListener("change", update);
    return () => events.removeEventListener("change", update);
  }, []);
  const current = app.post.current();
  const status = post.record.status;
  if (status === "trashed") return null;
  const pending = pendingWorkspaceChanges();
  const siteEntity = app.overlayRoot || app.data.type.name === "navigation";
  if ((workspace && siteEntity) || (isPublished(status) && workspaceNeedsReview(app, pending.length))) {
    const busy = siteWorkspace().reviewing || menus.busy || overlays.busy || globals.busy || post.saving !== null || related?.busy === true;
    return <Button class="npe-header__publish" variant="primary" size="compact" busy={busy}
      disabled={busy || uploading || pending.length === 0} accessibleWhenDisabled shortcut="Ctrl+S"
      title={uploading ? __("Files.WaitForUploadsBeforeSaving") : undefined}
      aria-haspopup="dialog" onClick={openWorkspaceReview}>
      {busy ? __("PublishButton.Saving") : uploading ? __("Files.Uploading") : __("Common.Save")}
    </Button>;
  }
  if (app.overlayRoot && overlays.active) {
    const busy = menus.busy || overlays.busy || globals.busy || post.saving !== null || related?.busy === true;
    const review = navigationOverlayNeedsReview(app);
    return <Button class="npe-header__publish" variant="primary" size="compact" busy={busy}
      disabled={busy || uploading || (!review && !overlays.dirty(overlays.active))} accessibleWhenDisabled shortcut="Ctrl+S"
      title={uploading ? __("Files.WaitForUploadsBeforeSaving") : undefined}
      aria-expanded={review ? ui.publishPanel === "save" : undefined} aria-haspopup={review || undefined}
      onClick={() => {
        if (ui.publishPanel === "save") app.ui.set({ publishPanel: null });
        else void saveNavigationOverlay(app);
      }}>{busy ? __("PublishButton.Saving") : uploading ? __("Files.Uploading") : __("Common.Save")}</Button>;
  }
  if (menus.pending.length || identity?.pending.length || overlays.pending.length || overlays.linkedParts.size || globals.pending || related?.pending.length || ui.publishPanel === "save") {
    const busy = menus.busy || overlays.busy || globals.busy || post.saving !== null || related?.busy === true;
    return (
      <Button
        class="npe-header__publish"
        variant="primary"
        size="compact"
        busy={busy}
        disabled={busy || uploading}
        accessibleWhenDisabled
        shortcut="Ctrl+S"
        title={uploading ? __("Files.WaitForUploadsBeforeSaving") : undefined}
        aria-expanded={ui.publishPanel === "save"}
        aria-haspopup="true"
        onClick={() => app.ui.set({ publishPanel: ui.publishPanel === "save" ? null : "save" })}
      >
        {busy ? __("PublishButton.Saving") : uploading ? __("Files.Uploading") : __("Common.Save")}
      </Button>
    );
  }
  if (isPublished(status)) {
    const busy = post.saving === "save";
    return (
      <Button
        class="npe-header__publish"
        variant="primary"
        size="compact"
        busy={busy}
        disabled={busy || uploading || !app.post.isDirty()}
        accessibleWhenDisabled
        shortcut="Ctrl+S"
        title={uploading ? __("Files.WaitForUploadsBeforeSaving") : undefined}
        onClick={() => void update(app)}
      >
        {busy ? __("PublishButton.Saving") : uploading ? __("Files.Uploading") : __("Common.Save")}
      </Button>
    );
  }
  const busy = post.saving === "publish";
  const label = busy
    ? app.data.can.publish
      ? __("PublishButton.Publishing")
      : __("PublishButton.Submitting")
    : uploading
      ? __("Files.Uploading")
      : !app.data.can.publish
        ? (narrow ? __("Content.Publish") : __("PublishButton.SubmitForReview"))
        : isFuture(current.publishedAt)
          ? __("PublishButton.Schedule")
          : __("Content.Publish");
  return (
    <Button
      class="npe-header__publish"
      variant="primary"
      size="compact"
      busy={busy}
      disabled={post.saving !== null || uploading}
      accessibleWhenDisabled
      title={uploading ? __("Files.WaitForUploadsBeforeSaving") : undefined}
      aria-expanded={ui.publishPanel === "pre"}
      aria-haspopup="true"
      onClick={() =>
        ui.publishPanel === "pre" ? app.ui.set({ publishPanel: null }) : openPublish(app)
      }
    >
      {label}
    </Button>
  );
}
