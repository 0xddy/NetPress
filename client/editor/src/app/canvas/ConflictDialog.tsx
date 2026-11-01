/**
 * 版本冲突（别人在你打开后改过这条内容，保存时 REST 回 409 / 412）：对话框说清楚，给「重新加载」（丢掉这次改动）
 * 与「覆盖」（取服务端现在的版本号再存一次，用你的版本盖掉对方的）。你这版先自动保存一份，可以去修订页对比。
 */
import { __ } from "@netpress/editor-sdk";
import { loadPost } from "../post";
import { isPublished, saveDraft, update } from "../actions";
import { Button } from "../components/Button";
import { Modal } from "../components/Modal";
import { useApp, usePost } from "../services";

/** 冲突对话框。 */
export function ConflictDialog() {
  const app = useApp();
  const post = usePost(app.post);
  if (!post.conflict) return null;
  const id = post.record.id;
  const compare =
    id !== null && app.data.urls.revisions
      ? `${app.data.urls.revisions.replace("{id}", String(id))}?compare=mine`
      : null;
  const overwrite = async () => {
    if (id === null) return;
    const latest = await loadPost(app.context, app.data.type.name, id);
    app.post.rebase(latest.version);
    if (isPublished(post.record.status)) await update(app);
    else await saveDraft(app);
  };
  return (
    <Modal
      title={__("这条内容在你打开后被改过")}
      onClose={() => app.post.clearConflict()}
      size="medium"
      class="npe-conflict"
    >
      <p>
        {__("重新加载会丢掉你这次的改动；覆盖会用你的版本盖掉对方的。")}
        {compare &&
          // translators: {0} 是「对比两个版本」的链接。
          __("你的这版已自动保存，可以先{0}再决定。")
            .split(/(\{0\})/)
            .map((part, index) =>
              part === "{0}" ? (
                <a key={index} href={compare} target="_blank" rel="noopener">
                  {__("对比两个版本")}
                </a>
              ) : (
                part
              ),
            )}
      </p>
      <div class="npe-conflict__actions">
        <Button variant="tertiary" onClick={() => app.post.clearConflict()}>
          {__("取消")}
        </Button>
        <Button variant="secondary" onClick={() => window.location.reload()}>
          {__("重新加载")}
        </Button>
        <Button variant="primary" destructive onClick={() => void overwrite()}>
          {__("覆盖")}
        </Button>
      </div>
    </Modal>
  );
}
