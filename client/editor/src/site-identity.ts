import { __, ApiError, apiFetch } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import type { MountContext } from "./context";

type TextIdentityField = "name" | "description";
type MediaIdentityField = "logoId" | "iconId";
export type IdentityField = TextIdentityField | MediaIdentityField;
const fields = ["name", "description", "logoId", "iconId"] as const;
const previousFields = { name: "previousName", description: "previousDescription", logoId: "previousLogoId", iconId: "previousIconId" } as const;

interface IdentityResponse {
  readonly name: string;
  readonly description: string | null;
  readonly url: string;
  readonly logoId?: number;
  readonly iconId?: number;
}

function draft(row: IdentityResponse) {
  return { name: row.name, description: row.description ?? "", logoId: row.logoId ?? 0, iconId: row.iconId ?? 0 };
}

/** 一个编辑会话共享站点文字与媒体草稿；区块只持有呈现设置。 */
export class SiteIdentityStore {
  private snapshot = { name: "", description: "", logoId: 0, iconId: 0, url: "", loaded: false, editable: false };
  private saved = { name: "", description: "", logoId: 0, iconId: 0 };
  private loading: Promise<void> | null = null;
  private saving: Promise<void> | null = null;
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
        this.saved = draft(row);
        this.snapshot = { ...this.saved, url: row.url, loaded: true, editable: this.context.user.capabilities.includes("site:settings") };
        this.notify();
      }).finally(() => { this.loading = null; });
    return this.loading;
  }
  edit(field: TextIdentityField, value: string): void;
  edit(field: MediaIdentityField, value: number): void;
  edit(field: IdentityField, value: string | number) {
    if (field === "logoId" || field === "iconId") {
      if (typeof value !== "number" || !Number.isSafeInteger(value) || value < 0) return;
    } else if (typeof value !== "string") return;
    if (!this.snapshot.editable || this.snapshot[field] === value) return;
    this.snapshot = { ...this.snapshot, [field]: value };
    this.notify();
  }
  save(selected: readonly IdentityField[]): Promise<void> {
    const saving = this.saving
      ? this.saving.catch(() => {}).then(() => this.saveFields(selected))
      : this.saveFields(selected);
    this.saving = saving;
    return saving.finally(() => { if (this.saving === saving) this.saving = null; });
  }

  private async saveFields(selected: readonly IdentityField[]) {
    const request = this.snapshot;
    const changes = this.pending.filter((key) => selected.includes(key));
    if (!changes.length || !request.editable) return;
    const pendingBefore = new Set(this.pending);
    const body: Record<string, string | number> = {};
    for (const key of changes) {
      body[key] = request[key];
      body[previousFields[key]] = this.saved[key];
    }
    let row: IdentityResponse;
    try {
      row = await apiFetch<IdentityResponse>(this.context, `${this.context.apiBase}/settings/site/identity`, { method: "PATCH", body });
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) throw new Error(__("SiteIdentity.Conflict"));
      throw error;
    }
    const next = draft(this.snapshot);
    const values = draft(row);
    const reconcile = <K extends IdentityField>(key: K) => {
      // 未勾选的草稿保持其原版本；请求发出后继续输入的内容进入下一次保存。
      if (!changes.includes(key) && (pendingBefore.has(key) || this.snapshot[key] !== request[key])) return;
      this.saved[key] = values[key];
      if (this.snapshot[key] === request[key]) next[key] = this.saved[key];
    };
    for (const key of fields) reconcile(key);
    this.snapshot = { ...this.snapshot, ...next, url: row.url };
    this.notify();
  }
}

export function useSiteIdentity(store: SiteIdentityStore | undefined) {
  const [, update] = useState(0);
  useLayoutEffect(() => store?.subscribe(() => update((tick) => tick + 1)), [store]);
  return store;
}
