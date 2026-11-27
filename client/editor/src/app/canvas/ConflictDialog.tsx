/**
 * 版本冲突（别人在你打开后改过这条内容，保存时 REST 回 409 / 412）：对话框说清楚，给「重新加载」（丢掉这次改动）
 * 与「覆盖」（取服务端现在的版本号再存一次，用你的版本盖掉对方的）。当前版本成功备份后才允许重新加载或对比。
 */
import { __, ApiError, isAbortError } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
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
    try {
      const result = await part.post.overwritePart();
      if (!result.ok) {
        const message = result.message ?? __("Actions.SavingFailed");
        if (part.post.get().conflict) setError(message);
        else app.notices.notify(message, undefined, "editor-save", { persistent: true });
      } else app.notices.dismissKey("editor-save");
    } catch (error) {
      if (!isAbortError(error)) setError(error instanceof ApiError ? error.message : __("Actions.SavingFailed"));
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
  return <PostConflictDialog app={app} post={post} />;
}

function PostConflictDialog({ app, post }: { app: AppServices; post: PostState }) {
  const supportsAutosave = app.data.type.supports.includes("revisions");
  const [backup, setBackup] = useState<"saving" | "saved" | "failed" | "unsupported">(
    supportsAutosave ? "saving" : "unsupported",
  );
  const [backupError, setBackupError] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const generation = useRef(0);
  const id = post.record.id;
  const backUp = async () => {
    if (!supportsAutosave) return;
    const attempt = ++generation.current;
    setBackup("saving");
    setBackupError(null);
    try {
      const saver = app.autosave.current;
      if (!saver || id === null) {
        if (attempt === generation.current) setBackup("failed");
        return;
      }
      let fields: Readonly<Record<string, unknown>> | undefined;
      if (app.post.parseFields) {
        const parsed = await app.post.parseFields();
        if (attempt !== generation.current) return;
        if (parsed?.errors && Object.keys(parsed.errors).length > 0) {
          setBackup("failed");
          setBackupError(Object.values(parsed.errors)[0] ?? __("Post.InvalidField"));
          return;
        }
        if (parsed?.fields) {
          fields = parsed.fields;
          app.post.edit({ fields: parsed.fields });
        }
      }
      const latest = await loadPost(app.context, app.data.type.name, id, app.data);
      if (attempt !== generation.current) return;
      saver.markChanged();
      const ok = await saver.flush({
        ...(fields === undefined ? {} : { fields }),
        version: latest.version,
      });
      if (attempt !== generation.current) return;
      setBackup(ok ? "saved" : "failed");
      if (!ok) setBackupError(app.autosave.get().error);
    } catch (error) {
      if (attempt !== generation.current) return;
      setBackup("failed");
      if (!isAbortError(error)) setBackupError(error instanceof ApiError ? error.message : __("Actions.SavingFailed"));
    }
  };
  useLayoutEffect(() => {
    if (!supportsAutosave) return;
    void backUp();
    return () => { generation.current++; };
  }, [app, supportsAutosave]);
  const backedUp = backup === "saved" && !app.autosave.current?.pending;
  const canReload = backedUp || backup === "unsupported";
  const busy = loading || post.saving !== null;
  const compare =
    backedUp && id !== null && app.data.urls.revisions
      ? `${app.data.urls.revisions.replace("{id}", String(id))}?compare=mine`
      : null;
  const overwrite = async () => {
    if (id === null || busy) return;
    const attempt = generation.current;
    setLoading(true);
    setError(null);
    try {
      const latest = await loadPost(app.context, app.data.type.name, id, app.data);
      if (attempt !== generation.current) return;
      app.post.rebase(latest.version);
      if (isPublished(post.record.status)) await update(app);
      else await saveDraft(app);
    } catch (error) {
      if (attempt === generation.current && !isAbortError(error))
        setError(error instanceof ApiError ? error.message : __("Actions.SavingFailed"));
    } finally {
      if (attempt === generation.current) setLoading(false);
    }
  };
  return (
    <Modal
      title={__("ConflictDialog.ThisContentWasChangedAfterYouOpenedIt")}
      onClose={() => app.post.clearConflict()}
      size="medium"
      class="npe-conflict"
      busy={busy}
    >
      <p>
        {__("ConflictDialog.ReloadingWillDiscardYourChangesOverwritingWillReplaceTheOther")}
      </p>
      {backup === "unsupported" ? null : backup === "saving" ? <p role="status">{__("ConflictDialog.BackupSaving")}</p> : backedUp ? <p role="status">
        {compare ?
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
            ) : __("ConflictDialog.BackupSaved")}
      </p> : <div class="npe-notice npe-notice--error" role="alert">
        <span class="npe-notice__text">{__("ConflictDialog.BackupFailed")}{backupError && ` ${backupError}`}</span>
        <Button variant="link" disabled={busy} onClick={() => void backUp()}>{__("ConflictDialog.BackupRetry")}</Button>
      </div>}
      {error && <p role="alert">{error}</p>}
      <div class="npe-conflict__actions">
        <Button variant="tertiary" disabled={busy} onClick={() => app.post.clearConflict()}>
          {__("Common.Cancel")}
        </Button>
        <Button variant="secondary" disabled={busy || !canReload} onClick={() => window.location.reload()}>
          {__("ConflictDialog.Reload")}
        </Button>
        <Button variant="primary" destructive busy={busy} disabled={busy || backup === "saving"} onClick={() => void overwrite()}>
          {__("ConflictDialog.Overwrite")}
        </Button>
      </div>
    </Modal>
  );
}
