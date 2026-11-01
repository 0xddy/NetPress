/**
 * 保存状态（照 WordPress 的 PostSavedState）：未发布的内容显示「保存草稿」（第三按钮，蓝字），
 * 正在保存 / 自动保存时「正在保存…」（灰字，一闪一闪），刚存完且没再改「✓ 已保存」（灰字，不能点）；
 * 待审的叫「另存为待审」。已发布 / 计划 / 私密的内容不显示（主按钮那里叫「保存」）。
 */
import { __ } from "@netpress/editor-sdk";
import { isPublished, saveDraft } from "../actions";
import { Button } from "../components/Button";
import { useApp, useAutosave, usePost } from "../services";

/** 保存状态按钮。 */
export function SavedState() {
  const app = useApp();
  const post = usePost(app.post);
  const autosave = useAutosave(app.autosave);
  const status = post.record.status;
  if (isPublished(status) || status === "trashed") return null;
  const dirty = app.post.isDirty();
  if (post.saving === "draft" || (autosave.saving && post.saving === null)) {
    return (
      <Button
        class="npe-saved-state is-saving"
        size="compact"
        disabled
        accessibleWhenDisabled
        aria-live="polite"
      >
        {__("PublishButton.Saving")}
      </Button>
    );
  }
  if (!dirty && post.record.id !== null && (post.savedAt !== null || autosave.savedAt !== null)) {
    return (
      <Button
        class="npe-saved-state is-saved"
        size="compact"
        icon="check"
        disabled
        accessibleWhenDisabled
      >
        {__("SavedState.Saved")}
      </Button>
    );
  }
  return (
    <Button
      class="npe-header__save-draft"
      variant="tertiary"
      size="compact"
      disabled={post.saving !== null}
      shortcut="Ctrl+S"
      onClick={() => void saveDraft(app)}
    >
      {status === "pending" ? __("SavedState.SaveAsPending") : __("SavedState.SaveDraft")}
    </Button>
  );
}
