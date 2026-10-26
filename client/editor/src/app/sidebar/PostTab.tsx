/**
 * 设置栏的「文章」标签（照 WordPress 的 PostSummary）：文章卡（图标、标题、⋮）、特色图片、摘要、上次编辑、
 * 状态 / 发布 / 别名 / 作者 / 模板 / 讨论几行（每行点开一个弹出层），下面各分类法的面板。
 * 外壳阶段先放卡片与几项只读信息；各行与面板随后补齐。
 */
import { WpIcon } from "@netpress/editor-sdk";
import { useApp, usePost } from "../services";

const STATUS_LABELS: Readonly<Record<string, string>> = {
  draft: "草稿",
  pending: "待审",
  scheduled: "已计划",
  published: "已发布",
  private: "私密",
  trashed: "回收站",
};

/** 文章标签。 */
export function PostTab() {
  const app = useApp();
  const post = usePost(app.post);
  const current = app.post.current();
  return (
    <div class="npe-post-tab">
      <div class="npe-post-card">
        <span class="npe-post-card__icon" aria-hidden="true">
          <WpIcon name={app.data.type.icon || "post"} />
        </span>
        <h2 class="npe-post-card__title">{current.title.trim() || "无标题"}</h2>
      </div>
      <div class="npe-post-rows">
        <div class="npe-post-row">
          <span class="npe-post-row__label">状态</span>
          <span class="npe-post-row__value">
            {STATUS_LABELS[post.record.status] ?? post.record.status}
          </span>
        </div>
      </div>
    </div>
  );
}
