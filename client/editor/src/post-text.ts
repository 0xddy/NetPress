/** 宿主拥有的文章文字草稿；不读写区块属性，也不自行请求其他文章。 */
export type PostTextField = "title" | "excerpt";
export interface PostTextState {
  readonly contentId: number | null;
  readonly contentType: string;
  readonly title: string;
  readonly excerpt: string;
  readonly editableTitle: boolean;
  readonly editableExcerpt: boolean;
}
export interface PostTextEditor {
  /** 会话内身份：新文章首次保存取得 ID 后仍保持。 */
  readonly key: string;
  get(): PostTextState | null;
  write(field: PostTextField, value: string, expected: string, key: string): boolean;
  subscribe(listener: () => void): () => void;
}
/** 由宿主推送同步信号；陈旧实例与已卸载的端口不能改到新草稿。 */
export class PostTextPort implements PostTextEditor {
  private readonly listeners = new Set<() => void>();
  private closed = false;
  constructor(readonly key: string, private readonly read: () => PostTextState | null,
    private readonly edit: (field: PostTextField, value: string) => void) {}
  get() { return this.closed ? null : this.read(); }
  write(field: PostTextField, value: string, expected: string, key: string): boolean {
    if ((field !== "title" && field !== "excerpt") || typeof value !== "string" || typeof expected !== "string" || key !== this.key) return false;
    const state = this.get();
    if (!state || !state[field === "title" ? "editableTitle" : "editableExcerpt"] || state[field] !== expected) return false;
    if (value !== expected) this.edit(field, value);
    return true;
  }
  subscribe(listener: () => void) { if (this.closed) return () => {}; this.listeners.add(listener); return () => { this.listeners.delete(listener); }; }
  notify() { if (!this.closed) for (const listener of [...this.listeners]) listener(); }
  destroy() { this.closed = true; this.listeners.clear(); }
}
