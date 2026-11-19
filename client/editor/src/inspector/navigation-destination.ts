import { apiFetch } from "@netpress/editor-sdk";
import { useEffect, useMemo, useState } from "preact/hooks";
import type { MountContext } from "../context";

interface NavigationDestination {
  readonly editUrl: string | null;
  readonly viewUrl: string | null;
}

/** 空查询解析站点首页；undefined 表示当前没有可解析的目标。 */
export function useNavigationDestination(context: MountContext | null, query: string | undefined) {
  const [revision, setRevision] = useState(0);
  const request = useMemo(() => {
    if (!context || query === undefined) return null;
    const url = `${context.apiBase.replace(/\/+$/, "")}/admin/editor/navigation-destination${query}`;
    return { context, url, revision };
  }, [context, query, revision]);
  const [result, setResult] = useState<{ request: NonNullable<typeof request>; destination: NavigationDestination }>();

  useEffect(() => {
    if (!request) return;
    const { context, url } = request;
    const controller = new AbortController();
    void apiFetch<NavigationDestination>(context, url, { signal: controller.signal })
      .then((destination) => {
        if (!controller.signal.aborted) setResult({ request, destination });
      })
      .catch(() => {
        // 目标无法解析时保留现有区块设置。
      });
    return () => controller.abort();
  }, [request]);

  const destination = request && result?.request.context === request.context && result.request.url === request.url
    ? result.destination : undefined;
  return [destination, () => setRevision((value) => value + 1)] as const;
}
