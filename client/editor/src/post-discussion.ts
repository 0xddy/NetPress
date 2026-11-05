/** 文章讨论草稿的私有画布端口；区域编辑器不提供。 */
export interface PostDiscussionEditor {
  readonly changes?: EventTarget | undefined;
  get(): { readonly contentId?: number | null | undefined; readonly contentType: string; readonly commentsOpen: boolean; readonly supportsComments: boolean };
  setOpen(open: boolean): void;
}

/** 文章讨论状态改变后刷新所有表单示意，不写入区块。 */
export const POST_DISCUSSION_CHANGED = "npe:post-discussion";
