import { useEffect } from "preact/hooks";
import type { ContentTemplate } from "./data";
import type { PostState } from "./post";
import type { AppServices } from "./services";

export async function loadContentTemplate(app: AppServices, id: number, template: string | null, signal: AbortSignal, choices = false): Promise<ContentTemplate | null> {
  const type = app.data.type.name;
  const query = new URLSearchParams({ template: template ?? "default" });
  if (choices) query.set("choices", "true");
  const response = await fetch(`${app.context.apiBase}/admin/template-workbench/content/${type}/${id}?${query}`, { signal });
  return response.ok ? await response.json() as ContentTemplate : null;
}

/** 当前模板按内容实体和草稿中的分配变化，独立于侧栏弹出层。 */
export function useContentTemplate(app: AppServices, post: PostState): void {
  const { id } = post.record;
  const assignment = post.edits.template === undefined ? post.record.template : post.edits.template;
  useEffect(() => {
    if (!app.data.canUseContentTemplate || id === null) return;
    const request = new AbortController();
    app.ui.set({ contentTemplate: undefined });
    const finish = (snapshot: ContentTemplate | null) => {
      if (!request.signal.aborted) app.ui.set({ contentTemplate: snapshot });
    };
    void loadContentTemplate(app, id, assignment, request.signal).then(finish, () => finish(null));
    return () => request.abort();
  }, [app, id, assignment]);
}
