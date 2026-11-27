/**
 * `@netpress/editor/revisions`：修订对比页（照 WordPress revision.php）的 JS 应用页模块，默认导出 mount(el, ctx)。
 * 宿主页面（ContentRevisions.razor）给挂载点的 data-np-content-type / data-np-content-id / data-np-edit-url，
 * 修订列表在子元素 script[data-np-revisions] 里；正文按需从 API 取，对比在前端算。
 */
import { h, render } from "preact";
import { __, apiFetch } from "@netpress/editor-sdk";
import type { MountContext } from "../context";
import { loadDefinitions } from "../schema/load";
import { createAnnouncer } from "../ui/announce";
import { RevisionsApp, type RevisionSource, type RevisionsPayload } from "./RevisionsApp";
import "./revisions.css";

export type { MountContext } from "../context";

function readPayload(element: HTMLElement): RevisionsPayload {
  const script = element.querySelector<HTMLScriptElement>("script[data-np-revisions]");
  try {
    const parsed = JSON.parse(script?.textContent ?? "") as Partial<RevisionsPayload>;
    return {
      current: parsed.current ?? {
        title: "",
        author: "",
        at: "",
        atFull: "",
        version: 0,
        userId: null,
      },
      revisions: Array.isArray(parsed.revisions) ? parsed.revisions : [],
    };
  } catch {
    return {
      current: { title: "", author: "", at: "", atFull: "", version: 0, userId: null },
      revisions: [],
    };
  }
}

function themeRevisionSource(
  element: HTMLElement,
  context: MountContext,
  payload: RevisionsPayload,
): RevisionSource | undefined {
  const path = element.dataset.npHistoryPath;
  if (!path) return undefined;
  const endpoint = new URL(context.apiBase + path, window.location.origin);
  const restore = new URL(endpoint);
  restore.pathname += "/restore";
  const entityVersion = { id: Number(element.dataset.npContentId), version: payload.current.version };
  const current = payload.revisions.find((item) => item.isCurrent)?.id;
  type Snapshot = { version: number; document: { title: string | null; body: unknown } };
  let snapshots: Promise<Snapshot[]> | undefined;
  const readSnapshots = async () => {
    endpoint.searchParams.set("snapshot", "true");
    const history = await apiFetch<{ entityVersion: typeof entityVersion | null; revisions: Snapshot[] }>(context, endpoint.href);
    if (history.entityVersion?.id !== entityVersion.id || history.entityVersion.version !== entityVersion.version)
      throw new Error(__("TemplateWorkbench.HistoryConflict"));
    return history.revisions;
  };
  return {
    async read(revisionId) {
      const versions = await (snapshots ??= readSnapshots().catch((error: unknown) => {
        snapshots = undefined;
        throw error;
      }));
      const document = versions.find((item) => item.version === (revisionId ?? current))?.document;
      if (!document) throw new Error("Missing theme revision");
      return { ...document, title: document.title ?? payload.current.title };
    },
    restore(revisionId) {
      restore.searchParams.set("revision", String(revisionId));
      return apiFetch(context, restore.href, { method: "POST", body: { entityVersion } });
    },
  };
}

function replaceRevisionUrl(query: string, entity?: string): void {
  const url = new URL(window.location.href);
  for (const key of ["revision", "from", "to", "compare"]) url.searchParams.delete(key);
  for (const [key, value] of new URLSearchParams(query)) url.searchParams.set(key, value);
  if (entity) url.searchParams.set("revisionEntity", entity);
  history.replaceState(history.state, "", url);
}

/** 挂载；返回卸载函数。 */
export default function mount(element: HTMLElement, context: MountContext): () => void {
  const payload = readPayload(element);
  const contentType = element.dataset.npContentType ?? "";
  const contentId = Number(element.dataset.npContentId ?? "0");
  const editUrl = element.dataset.npEditUrl ?? "";
  const compare = new URLSearchParams(window.location.search).get("compare");
  const revisionSource = themeRevisionSource(element, context, payload);
  const revisionEntity = revisionSource ? element.dataset.npContentId : undefined;
  const fallback = element.querySelector<HTMLElement>(".pg-revisions__nojs");
  fallback?.setAttribute("hidden", "");
  const host = document.createElement("div");
  host.className = "npe-rev-host";
  element.appendChild(host);
  // 播报区放在 Preact 接管的容器旁边（不然重画时会被拿掉）
  const announcer = createAnnouncer(element);
  let disposed = false;
  void loadDefinitions(context.apiBase).then(
    (definitions) => {
      if (disposed) return;
      render(
        h(RevisionsApp, {
          context,
          contentType,
          contentId,
          editUrl,
          payload,
          definitions,
          compare,
          search: window.location.search,
          restoredMessage: element.dataset.npRestored,
          revisionSource,
          replaceUrl: (query: string) => replaceRevisionUrl(query, revisionEntity),
          announce: announcer.announce,
        }),
        host,
      );
    },
    (error: unknown) => {
      if (disposed) return;
      console.warn("[revisions] 取不到区块定义，回退到服务端页面", error); // i18n: ignore — 开发者诊断。
      host.remove();
      fallback?.removeAttribute("hidden");
    },
  );
  return () => {
    disposed = true;
    render(null, host);
    announcer.destroy();
    host.remove();
  };
}
