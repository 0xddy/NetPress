/** 服务端预览中由画布节点承担父布局的区块。 */
export const LAYOUT_PREVIEW_CLASS: Readonly<Record<string, string>> = {
  "core/avatar": "np-block-avatar",
  "core/post-date": "np-post-date",
  "core/post-comments-count": "np-post-comments-count",
  "core/post-comments-link": "np-post-comments-link",
  "core/post-time-to-read": "np-post-time-to-read",
  "core/post-author-biography": "np-post-author-biography",
  "core/comment-date": "np-comment-date",
  "core/comment-author-name": "np-comment-author-name",
  "core/comment-content": "np-comment-content",
};

export const isPreviewLayoutProperty = (name: string): boolean =>
  name.startsWith("margin-") || name.startsWith("flex-") ||
  name === "grid-column" || name === "grid-row" || name === "box-sizing";
