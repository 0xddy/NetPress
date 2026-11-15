export interface QueryFieldTarget {
  readonly id: number;
  readonly type: string;
  readonly name: string;
  readonly title: string;
  readonly typeLabel: string;
  readonly label: string;
  readonly multiline: boolean;
  readonly richText: boolean;
  readonly version: number;
  readonly value: string | null;
}

export function queryFieldKey(target: QueryFieldTarget): string {
  return JSON.stringify([target.type, target.id, target.name]);
}

export interface QueryFieldDraft {
  readonly key: string;
  readonly target: QueryFieldTarget;
  readonly value: string | null;
}

type Entry = { target: QueryFieldTarget; value: string | null };

/** 查询结果的字段草稿。正文编辑器按画布暂存，站点编辑器按工作区暂存。 */
export class QueryFieldDrafts {
  private readonly entries = new Map<string, Entry>();
  private readonly changes = new EventTarget();
  private readonly listeners = new Set<() => void>();

  get pending(): readonly QueryFieldDraft[] {
    return [...this.entries].flatMap(([key, entry]) =>
      entry.target.value === entry.value ? [] : [{ key, ...entry }]);
  }

  seed(target: QueryFieldTarget): string {
    const key = queryFieldKey(target);
    const entry = this.entries.get(key);
    if (!entry || (entry.target.value === entry.value && target.version > entry.target.version)) {
      this.entries.set(key, { target, value: target.value });
      this.changes.dispatchEvent(new Event(key));
    }
    return key;
  }

  read(key: string): string | null {
    return this.entries.get(key)?.value ?? null;
  }

  write(key: string, before: string | null, after: string | null) {
    const entry = this.entries.get(key);
    if (entry && entry.value === before && before !== after) {
      entry.value = after;
      this.changes.dispatchEvent(new Event(key));
      this.notify();
    }
  }

  subscribe(key: string, update: () => void): () => void {
    this.changes.addEventListener(key, update);
    return () => this.changes.removeEventListener(key, update);
  }

  subscribeAll(update: () => void): () => void {
    this.listeners.add(update);
    return () => { this.listeners.delete(update); };
  }

  /** 持久化后同步同一文章所有已见字段。等待期间写入的新草稿继续保留。 */
  accept(
    owner: Pick<QueryFieldTarget, "type" | "id">,
    document: { title: string; version: number; fields: Readonly<Record<string, unknown>> },
    submitted: ReadonlyMap<string, string | null>,
  ) {
    for (const [key, entry] of this.entries) {
      const { id, type, name } = entry.target;
      if (id !== owner.id || type !== owner.type || document.version < entry.target.version) continue;
      const item = document.fields[name];
      const value = typeof item === "string" ? item : null;
      if (submitted.has(key) ? submitted.get(key) === entry.value : entry.target.value === entry.value)
        entry.value = value;
      entry.target = { ...entry.target, title: document.title, version: document.version, value };
      this.changes.dispatchEvent(new Event(key));
    }
    this.notify();
  }

  private notify() {
    for (const update of this.listeners) update();
  }
}
