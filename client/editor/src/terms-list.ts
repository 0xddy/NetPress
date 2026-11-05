/** 分类法与术语按画布缓存，供动态术语块共享完整分页结果。 */
import { useLayoutEffect, useState } from "preact/hooks";
import type { EditorView } from "prosemirror-view";
import { safeAddress } from "./canvas/figure-html";

export interface TaxonomyItem {
  readonly name: string;
  readonly label: string;
  readonly itemLabel?: string;
  readonly hierarchical: boolean;
  readonly isPublic: boolean;
  readonly showTagCloud?: boolean;
}
export interface TermItem {
  readonly id: number;
  readonly name: string;
  readonly slug: string;
  readonly parentId: number | null;
  readonly count: number;
  readonly url: string;
}
export interface TermsSnapshot<T> {
  readonly items: readonly T[];
  readonly status: "loading" | "ready" | "error";
}
const loading = <T>(): TermsSnapshot<T> => ({ items: [], status: "loading" });

export class TermsListData {
  taxonomies: TermsSnapshot<TaxonomyItem> = loading();
  tagCloudTaxonomies: TermsSnapshot<TaxonomyItem> = loading();
  private readonly terms = new Map<string, TermsSnapshot<TermItem>>();
  private readonly listeners = new Set<() => void>();
  constructor(private readonly apiBase: string) {
    this.loadTaxonomies();
  }
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };
  private notify() {
    for (const listener of this.listeners) listener();
  }
  private async read(path: string) {
    const response = await fetch(`${this.apiBase.replace(/\/+$/, "")}/${path}`, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    if (!response.ok) throw new Error("terms-list");
    return response.json();
  }
  private loadTaxonomies() {
    this.taxonomies = loading();
    void this.read("taxonomies/")
      .then((items: TaxonomyItem[]) => {
        if (
          !Array.isArray(items) ||
          items.some((item) => typeof item.name !== "string" || typeof item.label !== "string")
        )
          throw new Error("taxonomies");
        this.taxonomies = { items: items.filter((item) => item.isPublic), status: "ready" };
        this.tagCloudTaxonomies = {
          items: items.filter((item) => item.showTagCloud ?? item.isPublic),
          status: "ready",
        };
      })
      .catch(() => {
        this.taxonomies = { items: [], status: "error" };
        this.tagCloudTaxonomies = { items: [], status: "error" };
      })
      .finally(() => this.notify());
  }
  get(taxonomy: string): TermsSnapshot<TermItem> {
    let snapshot = this.terms.get(taxonomy);
    if (!snapshot) {
      snapshot = loading();
      this.terms.set(taxonomy, snapshot);
      void this.loadTerms(taxonomy);
    }
    return snapshot;
  }
  retry = (taxonomy: string) => {
    if (this.taxonomies.status === "error") this.loadTaxonomies();
    if (this.terms.get(taxonomy)?.status === "error") {
      this.terms.set(taxonomy, loading());
      void this.loadTerms(taxonomy);
    }
    this.notify();
  };
  private async loadTerms(taxonomy: string) {
    try {
      const items: TermItem[] = [],
        seen = new Set<number>();
      let total = -1,
        pages = 1;
      for (let page = 1; page <= pages; page++) {
        const body = (await this.read(
          `terms/${encodeURIComponent(taxonomy)}/?page=${page}&pageSize=100&hideEmpty=false`,
        )) as { items: TermItem[]; page: number; total: number; totalPages: number };
        if (
          !Array.isArray(body.items) ||
          body.page !== page ||
          !Number.isSafeInteger(body.total) ||
          body.total < 0 ||
          !Number.isSafeInteger(body.totalPages) ||
          body.totalPages < 0 ||
          (total >= 0 && (total !== body.total || pages !== body.totalPages)) ||
          (body.total > 0 && (!body.items.length || body.totalPages < 1))
        )
          throw new Error("terms-pagination");
        total = body.total;
        pages = body.totalPages;
        for (const item of body.items) {
          if (
            !Number.isSafeInteger(item.id) ||
            item.id <= 0 ||
            seen.has(item.id) ||
            typeof item.name !== "string" ||
            !Number.isSafeInteger(item.count) ||
            item.count < 0 ||
            !(
              item.parentId === null ||
              (Number.isSafeInteger(item.parentId) && item.parentId >= 0)
            ) ||
            typeof item.url !== "string" ||
            !safeAddress(item.url, true)
          )
            throw new Error("terms-item");
          seen.add(item.id);
          items.push(item);
        }
      }
      if (items.length !== total) throw new Error("terms-total");
      // 快照按分类法分槽；迟到响应只能更新自己的缓存，不能覆盖当前选择。
      this.terms.set(taxonomy, { items, status: "ready" });
    } catch {
      this.terms.set(taxonomy, { items: [], status: "error" });
    }
    this.notify();
  }
}
const datasets = new WeakMap<EditorView, TermsListData>();
export function termsListData(view: EditorView, apiBase = "/api/v1") {
  let data = datasets.get(view);
  if (!data) {
    data = new TermsListData(apiBase);
    datasets.set(view, data);
  }
  return data;
}
export function useTermsList(view: EditorView, taxonomy: string, apiBase?: string) {
  const data = termsListData(view, apiBase);
  const [, update] = useState(0);
  useLayoutEffect(() => data.subscribe(() => update((value) => value + 1)), [data]);
  return { data, taxonomies: data.taxonomies, terms: data.get(taxonomy) };
}

/** 标签云只读取分类法配置，避免为了选择器逐页读取所有术语。 */
export function useTagCloudTaxonomies(view: EditorView, apiBase?: string) {
  const data = termsListData(view, apiBase);
  const [, update] = useState(0);
  useLayoutEffect(() => data.subscribe(() => update((value) => value + 1)), [data]);
  return data.tagCloudTaxonomies;
}
