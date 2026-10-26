/**
 * 发布面板（照 WordPress 的 PostPublishPanel）：点顶栏「发布」先出「发布前检查」——顶上「发布」「取消」两个按钮，
 * 下面「准备好发布了吗？」与可见性、发布时间等摘要；发出去之后换成「发布之后」——「{标题} 已上线。」+ 地址 + 查看文章。
 * 盖住整个设置栏，从右侧滑入（.1s）。外壳阶段先放按钮与标题，摘要各项随后补齐。
 */
import { isFuture, publish } from "../actions";
import { Button } from "../components/Button";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";

/** 发布面板。 */
export function PublishPanel() {
  const app = useApp();
  const ui = useUi(app.ui);
  const post = usePost(app.post);
  const close = () => app.ui.set({ publishPanel: null });
  if (ui.publishPanel === "post") {
    const record = post.record;
    const label = app.data.type.label;
    return (
      <div class="npe-publish-panel is-post">
        <div class="npe-publish-panel__header">
          <h2 class="npe-publish-panel__header-title">
            {record.status === "scheduled" ? "已计划" : "已发布"}
          </h2>
          <Button size="compact" icon="close-small" label="关闭面板" onClick={close} />
        </div>
        <div class="npe-publish-panel__content">
          <p class="npe-publish-panel__lead">
            <a href={record.url ?? "#"}>{record.title.trim() || "（无标题）"}</a>{" "}
            {record.status === "scheduled" ? "已计划发布。" : "已上线。"}
          </p>
          {record.url && (
            <div class="npe-publish-panel__actions">
              <Button variant="primary" href={record.url}>
                查看{label}
              </Button>
            </div>
          )}
        </div>
      </div>
    );
  }
  const busy = post.saving === "publish";
  const can = app.data.can.publish;
  const label = !can ? "提交审核" : isFuture(app.post.current().publishedAt) ? "计划" : "发布";
  return (
    <div class="npe-publish-panel is-pre">
      <div class="npe-publish-panel__header">
        <div class="npe-publish-panel__header-publish">
          <Button
            variant="primary"
            size="compact"
            busy={busy}
            disabled={busy}
            accessibleWhenDisabled
            onClick={() => void publish(app)}
          >
            {busy ? (can ? "正在发布…" : "正在提交…") : label}
          </Button>
        </div>
        <div class="npe-publish-panel__header-cancel">
          <Button
            variant="secondary"
            size="compact"
            disabled={busy}
            accessibleWhenDisabled
            onClick={close}
          >
            取消
          </Button>
        </div>
      </div>
      <div class="npe-publish-panel__content">
        <p class="npe-publish-panel__lead">
          <strong>{can ? "准备好发布了吗？" : "准备好提交审核了吗？"}</strong>{" "}
          {can ? "发布前请仔细检查设置。" : "提交后由编辑审核发布。"}
        </p>
      </div>
    </div>
  );
}
