import { apiFetch } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import type { MountContext } from "./context";

/** 与站点搜索接口及命令面板共用的内容字段。未生成永久链接的内容没有 URL。 */
export interface SearchHit {
  readonly id?: number;
  readonly title: string;
  readonly url: string | null;
  readonly type: string;
}

/** 输入停顿后搜索，改词或卸载时取消同一个请求。 */
export function useContentSearch(context: MountContext | null, query: string, options?: { readonly suggestions?: boolean; readonly scope?: unknown; readonly type?: string | undefined }) {
  const suggestions = options?.suggestions === true;
  const scope = options?.scope;
  const type = options?.type;
  const [result, setResult] = useState<{ context: MountContext; query: string; suggestions: boolean; scope: unknown; type: string | undefined; hits: (SearchHit & { readonly url: string })[] } | null>(null);

  useLayoutEffect(() => {
    setResult(null);
    if (!context || query === "" && !suggestions) return;
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      void apiFetch<{ items: SearchHit[] }>(
        context,
        `${context.apiBase}/search?q=${encodeURIComponent(query)}${suggestions ? "&suggestions=true" : ""}${type ? "&type=" + encodeURIComponent(type) : ""}`,
        { signal: controller.signal },
      ).then(
        ({ items }) => {
          if (controller.signal.aborted) return;
          setResult({ context, query, suggestions, scope, type, hits: items.filter((hit): hit is SearchHit & { url: string } => Boolean(hit.url)) });
        },
        () => {
          // 搜索不可用时仍可直接应用输入的网址。
        },
      );
    }, 250);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [context, query, suggestions, scope, type]);

  return result?.query === query && result.context === context && result.suggestions === suggestions && result.scope === scope && result.type === type ? result.hits : [];
}
