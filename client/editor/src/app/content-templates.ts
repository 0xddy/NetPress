import { useEffect } from "preact/hooks";
import type { ContentTemplate } from "./data";
import type { PostState } from "./post";
import type { AppServices } from "./services";

const preferenceWrites = new WeakMap<AppServices, Promise<void>>();

/** 当场更新画布，按点击顺序写入账号偏好。 */
export function setContentTemplateDisplay(app: AppServices, showTemplate: boolean): void {
  app.ui.set({ showContentTemplate: showTemplate, ...(showTemplate && { mode: "visual", zoomedOut: false }) });
  if (!app.data.contentTemplateTheme) return;
  const query = new URLSearchParams({ theme: app.data.contentTemplateTheme });
  const path = `${app.context.apiBase}/admin/template-workbench/preferences/${app.data.type.name}?${query}`;
  const previous = preferenceWrites.get(app) ?? Promise.resolve();
  const pending = previous.then(() => apiFetch<void>(app.context, path, {
    method: "PUT",
    body: { showTemplate },
    fetcher: (input, init) => fetch(input, { ...init, keepalive: true }),
  })).catch(() => {
    if (preferenceWrites.get(app) !== pending) return;
    app.notices.notify(__("Rows.TemplatePreferenceFailed"), {
      label: __("Preview.Retry"),
      onClick: () => setContentTemplateDisplay(app, app.ui.get().showContentTemplate),
    }, "content-template-preference");
  });
  preferenceWrites.set(app, pending);
  void pending.then(() => {
    if (preferenceWrites.get(app) === pending) preferenceWrites.delete(app);
  });
}

export async function loadContentTemplate(app: AppServices, id: number, template: string | null, signal: AbortSignal, choices = false): Promise<ContentTemplate | null> {
  const type = app.data.type.name;
  const query = new URLSearchParams({ template: template ?? "default" });
  if (choices) query.set("choices", "true");
  const response = await fetch(`${app.context.apiBase}/admin/template-workbench/content/${type}/${id}?${query}`, { signal });
  return response.ok ? await response.json() as ContentTemplate : null;
}

/** 当前模板按内容实体和草稿中的分配变化，独立于侧栏弹出层。 */
export function useContentTemplate(app: AppServices, post: PostState, paused: boolean): void {
  const { id } = post.record;
  const assignment = post.edits.template === undefined ? post.record.template : post.edits.template;
  useEffect(() => {
    if (paused || !app.data.canUseContentTemplate || id === null) return;
    const request = new AbortController();
    app.ui.set({ contentTemplate: undefined });
    const finish = (snapshot: ContentTemplate | null) => {
      if (!request.signal.aborted) app.ui.set({ contentTemplate: snapshot });
    };
    void loadContentTemplate(app, id, assignment, request.signal).then(finish, () => finish(null));
    return () => request.abort();
  }, [app, id, assignment, paused]);
}
import { __, apiFetch } from "@netpress/editor-sdk";
