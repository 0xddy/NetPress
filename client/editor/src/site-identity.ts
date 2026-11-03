import { __, ApiError, apiFetch } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import type { MountContext } from "./context";

export type IdentityField = "name" | "description";
const fields = ["name", "description"] as const;

interface IdentityResponse {
  readonly name: string;
  readonly description: string | null;
  readonly url: string;
}

/** 一个编辑会话共享站点草稿；块只持有级别、对齐和链接设置。 */
export class SiteIdentityStore {
  private snapshot = { name: "", description: "", url: "", loaded: false, editable: false };
  private saved = { name: "", description: "" };
  private loading: Promise<void> | null = null;
  private readonly listeners = new Set<() => void>();

  constructor(private readonly context: MountContext) {}
  get = () => this.snapshot;
  get pending() { return fields.filter((field) => this.snapshot[field] !== this.saved[field]); }
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => { this.listeners.delete(listener); };
  };
  private notify() { for (const listener of this.listeners) listener(); }
  load(): Promise<void> {
    if (this.snapshot.loaded) return Promise.resolve();
    this.loading ??= apiFetch<IdentityResponse>(this.context, `${this.context.apiBase}/settings/site`)
      .then((row) => {
        this.saved = { name: row.name, description: row.description ?? "" };
        this.snapshot = { ...this.saved, url: row.url, loaded: true, editable: this.context.user.capabilities.includes("site:settings") };
        this.notify();
      }).finally(() => { this.loading = null; });
    return this.loading;
  }
  edit(field: IdentityField, value: string) {
    if (!this.snapshot.editable || this.snapshot[field] === value) return;
    this.snapshot = { ...this.snapshot, [field]: value };
    this.notify();
  }
  async save(selected: readonly IdentityField[]) {
    const request = this.snapshot;
    const changes = this.pending.filter((key) => selected.includes(key));
    if (!changes.length || !request.editable) return;
    const pendingBefore = new Set(this.pending);
    const body: Record<string, string> = {};
    for (const key of changes) {
      body[key] = request[key];
      body[key === "name" ? "previousName" : "previousDescription"] = this.saved[key];
    }
    let row: IdentityResponse;
    try {
      row = await apiFetch<IdentityResponse>(this.context, `${this.context.apiBase}/settings/site/identity`, { method: "PATCH", body });
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) throw new Error(__("SiteIdentity.Conflict"));
      throw error;
    }
    const next = { ...this.snapshot, url: row.url };
    for (const key of fields) {
      // 未勾选的草稿保持其原版本；请求发出后继续输入的内容进入下一次保存。
      if (!changes.includes(key) && (pendingBefore.has(key) || this.snapshot[key] !== request[key])) continue;
      this.saved[key] = row[key] ?? "";
      if (this.snapshot[key] === request[key]) next[key] = this.saved[key];
    }
    this.snapshot = next;
    this.notify();
  }
}

export function useSiteIdentity(store: SiteIdentityStore | undefined) {
  const [, update] = useState(0);
  useLayoutEffect(() => store?.subscribe(() => update((tick) => tick + 1)), [store]);
  return store;
}
