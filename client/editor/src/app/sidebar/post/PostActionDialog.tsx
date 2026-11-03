/** 文章卡与面板底部各自保留 WordPress 的确认文案、尺寸和初始焦点。 */
import { useRef, useState } from "preact/hooks";
import { __, sprintf } from "@netpress/editor-sdk";
import { trash } from "../../actions";
import { Button } from "../../components/Button";
import { Modal } from "../../components/Modal";
import { useApp, usePost } from "../../services";
import "./post-actions.css";

export type PostAction = "rename" | "card-trash" | "bottom-trash";

/** 只有明确提交才修改文章；未保存的新稿重命名保持本地状态。 */
export function PostActionDialog({
  action,
  onClose,
}: {
  readonly action: PostAction;
  readonly onClose: () => void;
}) {
  const app = useApp();
  const post = usePost(app.post);
  const [name, setName] = useState(app.post.current().title);
  const [busy, setBusy] = useState(false);
  const running = useRef(false);
  const [error, setError] = useState("");
  const rename = action === "rename";
  const bottom = action === "bottom-trash";
  const title = rename
    ? __("ListView.Rename")
    : bottom
      ? __("PostSummary.MoveToTrashBottom")
      : __("PostSummary.MoveToTrash");
  const close = () => {
    if (!running.current) onClose();
  };
  const submit = async () => {
    if (running.current || post.saving !== null || (rename && !name.trim())) return;
    running.current = true;
    setBusy(true);
    setError("");
    try {
      if (rename) {
        app.post.edit({ title: name });
        if (app.post.current().id !== null) {
          const outcome = await app.post.save("save");
          if (!outcome.ok) {
            setError(outcome.message || __("Actions.SavingFailed"));
            return;
          }
        }
      } else if (!(await trash(app))) {
        setError(__("Actions.SavingFailed"));
        return;
      }
      onClose();
    } catch {
      setError(__("Actions.SavingFailed"));
    } finally {
      running.current = false;
      setBusy(false);
    }
  };
  return (
    <Modal
      title={title}
      showHeader={rename}
      onClose={close}
      class={`npe-post-action npe-post-action--${action}`}
      initialFocus={rename ? "input" : bottom ? undefined : ".npe-post-action__cancel"}
      busy={busy}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault();
          void submit();
        }}
        aria-busy={busy}
      >
        {rename ? (
          <label class="npe-post-action__label">
            <span>{__("CreatePatternDialog.DisplayName")}</span>
            <input
              class="npe-post-action__input"
              type="text"
              required
              value={name}
              disabled={busy}
              onInput={(event) => setName(event.currentTarget.value)}
            />
          </label>
        ) : (
          <p class="npe-post-action__message">
            {sprintf(
              __("PostSummary.ConfirmTrash"),
              bottom
                ? post.record.title
                : app.post.current().title.trim() || __("PublishPanel.NoTitle"),
            )}
          </p>
        )}
        {error && (
          <p class="npe-post-action__error" role="alert">
            {error}
          </p>
        )}
        <div class="npe-post-action__buttons">
          <Button
            variant="tertiary"
            class="npe-post-action__cancel"
            disabled={busy}
            onClick={close}
          >
            {__("Common.Cancel")}
          </Button>
          <Button
            variant="primary"
            type="submit"
            busy={busy}
            disabled={busy || post.saving !== null || (rename && !name.trim())}
          >
            {rename ? __("Common.Save") : title}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
