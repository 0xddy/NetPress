import { __, ApiError, apiFetch, type BlockEditContext } from "@netpress/editor-sdk";

/** 查询预览经服务端鉴权的文章快照；不进入区块正文。 */
export interface DiscussionOwner {
  readonly id: number;
  readonly type: string;
  readonly title: string;
  readonly version: number;
  readonly commentsOpen: boolean;
  readonly editable: boolean;
}

export interface RelatedDiscussionDraft {
  readonly key: string;
  readonly owner: DiscussionOwner;
  readonly commentsOpen: boolean;
  readonly error: string | null;
  readonly conflict: boolean;
}

type Entry = { owner: DiscussionOwner; open: boolean; error: string | null; conflict: boolean };

/** 相关文章只暂存讨论开关；统一审阅后按各自版本保存，失败保留草稿。 */
export class RelatedDiscussions {
  private readonly entries = new Map<string, Entry>();
  private readonly listeners = new Set<() => void>();
  private flight: Promise<void> | undefined;
  private readonly controller = new AbortController();

  constructor(private readonly context: Pick<BlockEditContext, "apiBase" | "csrf">) {}

  static key(owner: Pick<DiscussionOwner, "id" | "type">) { return `${owner.type}:${owner.id}`; }

  get busy() { return this.flight !== undefined; }

  get pending(): readonly RelatedDiscussionDraft[] {
    return [...this.entries].filter(([, entry]) => entry.open !== entry.owner.commentsOpen)
      .map(([key, entry]) => this.snapshot(key, entry));
  }

  subscribe(listener: () => void) {
    this.listeners.add(listener);
    return () => { this.listeners.delete(listener); };
  }

  /** 较旧的缓存预览不能回退保存后的版本；已有本地改动保留原始并发基线。 */
  seed(owner: DiscussionOwner) {
    if (!Number.isSafeInteger(owner.id) || owner.id <= 0 || !owner.type || !Number.isSafeInteger(owner.version) || owner.version < 0) return;
    const key = RelatedDiscussions.key(owner), entry = this.entries.get(key);
    if (!entry) this.entries.set(key, { owner: { ...owner }, open: owner.commentsOpen, error: null, conflict: false });
    else if (owner.version >= entry.owner.version) {
      if (entry.open === entry.owner.commentsOpen && !this.busy) {
        entry.owner = { ...owner };
        entry.open = owner.commentsOpen;
      } else entry.owner = { ...entry.owner, editable: owner.editable, title: owner.title };
    }
  }

  read(key: string): RelatedDiscussionDraft | undefined {
    const entry = this.entries.get(key);
    return entry ? this.snapshot(key, entry) : undefined;
  }

  /** 历史步骤只写预播种的文章；权限丢失仍可撤回到基线，不能新增修改。 */
  write(key: string, before: boolean, after: boolean) {
    const entry = this.entries.get(key);
    if (!entry || entry.open !== before || (!entry.owner.editable && after !== entry.owner.commentsOpen)) return;
    entry.open = after;
    entry.error = null;
    entry.conflict = false;
    this.notify();
  }

  discard(key: string) {
    if (this.busy) return;
    const entry = this.entries.get(key);
    if (!entry) return;
    entry.open = entry.owner.commentsOpen;
    entry.error = null;
    entry.conflict = false;
    this.notify();
  }

  /** 只保存审阅中选定的文章；期间继续撤销/修改的本地值不被响应覆盖。 */
  save(keys: readonly string[] = this.pending.map((entry) => entry.key)): Promise<void> {
    if (this.flight) return this.flight.then(() => this.save(keys));
    const selected = keys.flatMap((key) => {
      const entry = this.entries.get(key);
      return entry && entry.open !== entry.owner.commentsOpen ? [{ key, owner: { ...entry.owner }, open: entry.open }] : [];
    });
    if (!selected.length || this.controller.signal.aborted) return Promise.resolve();
    return this.run(async () => {
      for (const change of selected) {
        if (this.controller.signal.aborted) return;
        const entry = this.entries.get(change.key)!;
        try {
          if (!entry.owner.editable) throw new Error(__("RelatedDiscussions.CannotEdit"));
          const saved = await apiFetch<{ version: number; commentsOpen: boolean }>(this.context,
            this.url(change.owner), { method: "PUT", signal: this.controller.signal,
              body: { version: change.owner.version, commentsOpen: change.open } });
          this.accept(entry, saved);
          this.notify();
        } catch (reason) { this.fail(entry, reason); throw reason; }
      }
    });
  }

  /** 冲突时显式重读版本，保留本地选择；若服务端已实现目标则自然恢复干净。 */
  reload(key: string): Promise<void> {
    if (this.flight) return this.flight.then(() => this.reload(key));
    const entry = this.entries.get(key);
    if (!entry || this.controller.signal.aborted) return Promise.resolve();
    const before = entry.open, hadChange = entry.open !== entry.owner.commentsOpen;
    return this.run(async () => {
      try {
        const saved = await apiFetch<{ version: number; commentsOpen: boolean; title: string }>(this.context, this.url(entry.owner), { signal: this.controller.signal });
        this.accept(entry, saved);
        if (!hadChange && entry.open === before) entry.open = saved.commentsOpen;
        if (typeof saved.title === "string") entry.owner = { ...entry.owner, title: saved.title };
        this.notify();
      } catch (reason) { this.fail(entry, reason); throw reason; }
    });
  }

  /** 组合保存字段时，用同一响应推进讨论开关的并发基线。 */
  acceptWorkspaceSave(key: string, saved: { version: number; commentsOpen: boolean }, submitted?: boolean) {
    const entry = this.entries.get(key);
    if (!entry || saved.version < entry.owner.version) return;
    const retain = entry.open !== (submitted ?? entry.owner.commentsOpen);
    this.accept(entry, saved);
    if (!retain) entry.open = saved.commentsOpen;
    this.notify();
  }

  dispose() {
    this.controller.abort();
    this.listeners.clear();
  }

  private snapshot(key: string, entry: Entry): RelatedDiscussionDraft {
    return { key, owner: { ...entry.owner }, commentsOpen: entry.open, error: entry.error, conflict: entry.conflict };
  }
  private url(owner: DiscussionOwner) { return `${this.context.apiBase}/content/${encodeURIComponent(owner.type)}/${owner.id}`; }
  private accept(entry: Entry, saved: { version: number; commentsOpen: boolean }) {
    if (!Number.isSafeInteger(saved.version) || saved.version < entry.owner.version || typeof saved.commentsOpen !== "boolean")
      throw new Error(__("Actions.SavingFailed"));
    entry.owner = { ...entry.owner, version: saved.version, commentsOpen: saved.commentsOpen };
    entry.error = null;
    entry.conflict = false;
  }
  private fail(entry: Entry, reason: unknown) {
    entry.error = reason instanceof Error ? reason.message : __("Actions.SavingFailed");
    entry.conflict = reason instanceof ApiError && (reason.status === 409 || reason.status === 412);
    this.notify();
  }
  private run(work: () => Promise<void>) {
    // 先登记 busy，再开始网络工作，订阅者不会在首个请求发出时重复触发保存。
    const flight = Promise.resolve().then(work).finally(() => { this.flight = undefined; this.notify(); });
    this.flight = flight;
    this.notify();
    return flight;
  }
  private notify() { for (const listener of this.listeners) listener(); }
}
