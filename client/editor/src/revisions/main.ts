/**
 * `@netpress/editor/revisions`：修订对比页（照 WordPress revision.php）的 JS 应用页模块，默认导出 mount(el, ctx)。
 * 宿主页面（ContentRevisions.razor）给挂载点的 data-np-content-type / data-np-content-id / data-np-edit-url，
 * 修订列表在子元素 script[data-np-revisions] 里；正文按需从 API 取，对比在前端算。
 */
import { h, render } from "preact";
import type { MountContext } from "../context";
import { loadDefinitions } from "../schema/load";
import { createAnnouncer } from "../ui/announce";
import { RevisionsApp, type RevisionsPayload } from "./RevisionsApp";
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

/** 挂载；返回卸载函数。 */
export default function mount(element: HTMLElement, context: MountContext): () => void {
  const payload = readPayload(element);
  const contentType = element.dataset.npContentType ?? "";
  const contentId = Number(element.dataset.npContentId ?? "0");
  const editUrl = element.dataset.npEditUrl ?? "";
  const compare = new URLSearchParams(window.location.search).get("compare");
  element.querySelector<HTMLElement>(".pg-revisions__nojs")?.setAttribute("hidden", "");
  const host = document.createElement("div");
  host.className = "npe-rev-host";
  element.appendChild(host);
  // 播报区放在 Preact 接管的容器旁边（不然重画时会被拿掉）
  const announcer = createAnnouncer(element);
  let disposed = false;
  void loadDefinitions(context.apiBase).then((definitions) => {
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
        announce: announcer.announce,
      }),
      host,
    );
  });
  return () => {
    disposed = true;
    render(null, host);
    announcer.destroy();
    host.remove();
  };
}
