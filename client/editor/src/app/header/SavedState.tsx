/**
 * 保存状态（照 WordPress 的 PostSavedState）：未发布的内容显示「保存草稿」（第三按钮，蓝字），
 * 正在保存 / 自动保存时「正在保存…」（灰字，一闪一闪），刚存完且没再改「✓ 已保存」（灰字，不能点）；
 * 待审的叫「另存为待审」。已发布 / 计划 / 私密的内容不显示（主按钮那里叫「保存」）。
 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { openWorkspaceReview, pendingWorkspaceChanges, siteWorkspace } from "../../../../site-workspace";
import { isPublished, retryAutosave, saveDraft, workspaceNeedsReview } from "../actions";
import { Button } from "../components/Button";
import { useApp, useAutosave, usePendingUploads, usePost } from "../services";

/** 保存状态按钮。 */
export function SavedState() {
  const app = useApp();
  const post = usePost(app.post);
  const autosave = useAutosave(app.autosave);
  const uploading = usePendingUploads(app.store.canvas);
  const workspace = siteWorkspace();
  const [, refresh] = useState(0);
  useLayoutEffect(() => {
    const update = () => refresh(value => value + 1);
    workspace.events.addEventListener("change", update);
    return () => workspace.events.removeEventListener("change", update);
  }, [workspace]);
  const status = post.record.status;
  if (autosave.error && status !== "trashed") {
    const label = autosave.retrying ? __("Autosave.Retrying") : __("Autosave.Retry");
    return <Button class="npe-header__save-draft" icon="cloud-upload" label={label}
      variant="tertiary" size="compact" destructive busy={autosave.retrying}
      disabled={autosave.saving || post.saving !== null || workspace.reviewing}
      onClick={() => void retryAutosave(app)}>
      <span class="npe-saved-state__text">{label}</span>
    </Button>;
  }
  if (isPublished(status) || status === "trashed") return null;
  const dirty = app.post.isDirty();
  const review = post.record.id !== null && workspaceNeedsReview(app, pendingWorkspaceChanges().length);
  if (uploading) {
    return (
      <Button
        class="npe-saved-state is-saving"
        size="compact"
        disabled
        accessibleWhenDisabled
        icon="cloud-upload"
        label={__("Files.Uploading")}
        title={__("Files.WaitForUploadsBeforeSaving")}
        aria-live="polite"
      >
        <span class="npe-saved-state__text">{__("Files.Uploading")}</span>
      </Button>
    );
  }
  if (post.saving === "draft" || (autosave.saving && post.saving === null)) {
    return (
      <Button
        class="npe-saved-state is-saving"
        size="compact"
        disabled
        accessibleWhenDisabled
        icon="cloud-upload"
        label={__("PublishButton.Saving")}
        aria-live="polite"
      >
        <span class="npe-saved-state__text">{__("PublishButton.Saving")}</span>
      </Button>
    );
  }
  if (!dirty && !review && post.record.id !== null && (post.savedAt !== null || autosave.savedAt !== null)) {
    return (
      <Button
        class="npe-saved-state is-saved"
        size="compact"
        icon="check"
        label={__("SavedState.Saved")}
        disabled
        accessibleWhenDisabled
      >
        <span class="npe-saved-state__text">{__("SavedState.Saved")}</span>
      </Button>
    );
  }
  return (
    <Button
      class="npe-header__save-draft"
      icon="cloud-upload"
      label={status === "pending" ? __("SavedState.SaveAsPending") : __("SavedState.SaveDraft")}
      variant="tertiary"
      size="compact"
      disabled={post.saving !== null || workspace.reviewing}
      shortcut="Ctrl+S"
      aria-haspopup={review ? "dialog" : undefined}
      onClick={() => { if (review) openWorkspaceReview(); else void saveDraft(app); }}
    >
      <span class="npe-saved-state__text">
        {status === "pending" ? __("SavedState.SaveAsPending") : __("SavedState.SaveDraft")}
      </span>
    </Button>
  );
}
