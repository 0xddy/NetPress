/**
 * 版本冲突（别人在你打开后改过这条内容，保存时 REST 回 409 / 412）：对话框说清楚，给「重新加载」（丢掉这次改动）
 * 与「覆盖」（取服务端现在的版本号再存一次，用你的版本盖掉对方的）。你这版先自动保存一份，可以去修订页对比。
 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { siteWorkspace } from "../../../../site-workspace";
import { loadPost, type PostState } from "../post";
import { isPublished, saveDraft, update } from "../actions";
import { Button } from "../components/Button";
import { Modal } from "../components/Modal";
import { useApp, usePost, type AppServices } from "../services";

function TemplateConflictDialog({ app, post }: { app: AppServices; post: PostState }) {
  const [error, setError] = useState<string | null>(null);
  const part = app.sharedTemplatePart;
  const busy = post.saving !== null;
  const overwrite = async () => {
    if (!part) return;
    setError(null);
    const result = await part.post.overwritePart();
    if (!result.ok) {
      const message = result.message ?? __("Actions.SavingFailed");
      if (part.post.get().conflict) setError(message);
      else app.notices.notify(message, undefined, "editor-save");
    }
  };
  return <Modal title={__("ConflictDialog.ThisContentWasChangedAfterYouOpenedIt")}
    onClose={() => app.post.clearConflict()} size="medium" class="npe-conflict" busy={busy}>
    <p>{__("TemplateWorkbench.PartConflict")}</p>
    {part && <p>{__("TemplateWorkbench.PartOverwrite")}</p>}
    {error && <p role="alert">{error}</p>}
    <div class="npe-conflict__actions">
      <Button variant="secondary" disabled={busy} onClick={() => app.post.clearConflict()}>{__("Common.Close")}</Button>
      {part && <Button variant="primary" destructive busy={busy} disabled={busy} onClick={() => void overwrite()}>
        {__("ConflictDialog.Overwrite")}
      </Button>}
    </div>
  </Modal>;
}

/** 冲突对话框。 */
export function ConflictDialog() {
  const app = useApp();
  const post = usePost(app.post);
  const workspace = siteWorkspace();
  const [reviewing, setReviewing] = useState(workspace.reviewing);
  useLayoutEffect(() => {
    const update = () => setReviewing(workspace.reviewing);
    workspace.events.addEventListener("change", update);
    return () => workspace.events.removeEventListener("change", update);
  }, [workspace]);
  if (reviewing || !post.conflict) return null;
  if (app.data.region?.versioned) return <TemplateConflictDialog app={app} post={post} />;
  const id = post.record.id;
  const compare =
    id !== null && app.data.urls.revisions
      ? `${app.data.urls.revisions.replace("{id}", String(id))}?compare=mine`
      : null;
  const overwrite = async () => {
    if (id === null) return;
    const latest = await loadPost(app.context, app.data.type.name, id, app.data);
    app.post.rebase(latest.version);
    if (isPublished(post.record.status)) await update(app);
    else await saveDraft(app);
  };
  return (
    <Modal
      title={__("ConflictDialog.ThisContentWasChangedAfterYouOpenedIt")}
      onClose={() => app.post.clearConflict()}
      size="medium"
      class="npe-conflict"
    >
      <p>
        {__("ConflictDialog.ReloadingWillDiscardYourChangesOverwritingWillReplaceTheOther")}
        {compare &&
          // translators: {0} 是「对比两个版本」的链接。
          __("ConflictDialog.YourVersionHasBeenAutosavedYouCanBeforeDeciding")
            .split(/(\{0\})/)
            .map((part, index) =>
              part === "{0}" ? (
                <a key={index} href={compare} target="_blank" rel="noopener">
                  {__("ConflictDialog.CompareTwoVersions")}
                </a>
              ) : (
                part
              ),
            )}
      </p>
      <div class="npe-conflict__actions">
        <Button variant="tertiary" onClick={() => app.post.clearConflict()}>
          {__("Common.Cancel")}
        </Button>
        <Button variant="secondary" onClick={() => window.location.reload()}>
          {__("ConflictDialog.Reload")}
        </Button>
        <Button variant="primary" destructive onClick={() => void overwrite()}>
          {__("ConflictDialog.Overwrite")}
        </Button>
      </div>
    </Modal>
  );
}
