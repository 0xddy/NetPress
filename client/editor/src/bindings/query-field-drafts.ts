export interface QueryFieldTarget {
  readonly id: number;
  readonly type: string;
  readonly name: string;
  readonly label: string;
  readonly multiline: boolean;
  readonly richText: boolean;
  readonly version: number;
  readonly value: string | null;
}

export function queryFieldKey(target: QueryFieldTarget): string {
  return JSON.stringify([target.type, target.id, target.name]);
}

/** 普通正文编辑器中，查询结果的字段编辑只留在当前画布会话。 */
export class QueryFieldDrafts {
  private readonly entries = new Map<string, { version: number; saved: string | null; value: string | null }>();
  private readonly changes = new EventTarget();

  seed(target: QueryFieldTarget): string {
    const key = queryFieldKey(target);
    const entry = this.entries.get(key);
    if (!entry || (entry.saved === entry.value && target.version > entry.version)) {
      this.entries.set(key, { version: target.version, saved: target.value, value: target.value });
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
    }
  }

  subscribe(key: string, update: () => void): () => void {
    this.changes.addEventListener(key, update);
    return () => this.changes.removeEventListener(key, update);
  }
}
