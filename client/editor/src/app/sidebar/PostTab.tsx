/**
 * 设置栏的「文章」标签（照 WordPress 的 PostSummary）：上半是文章卡、特色图片、摘要、统计与那一行行设置，
 * 下半是各分类法的可折叠面板。类型不支持的（没有摘要、没有特色图片……）不出。
 */
import { PostSummary } from "./post/PostSummary";
import { TaxonomyPanels } from "./post/Taxonomies";
import { DocumentPanels } from "./DocumentPanels";

/** 文章标签。 */
export function PostTab() {
  return (
    <div class="npe-post-tab">
      <PostSummary />
      <DocumentPanels />
      <TaxonomyPanels />
    </div>
  );
}
