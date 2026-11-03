import { createPreviewClient, type PreviewClient } from "@netpress/editor-sdk";
import type { AppServices } from "../app/services";
import type { VisualRevisionSnapshot } from "./visual-model";

/** 修订预览使用所选快照的字段和正文，独立于仍然挂载的编辑器草稿。 */
export function revisionPreviewClient(
  app: AppServices,
  snapshot: VisualRevisionSnapshot,
): PreviewClient {
  const post = app.post.get().record;
  const client = createPreviewClient({ apiBase: app.context.apiBase, csrf: app.context.csrf });
  client.setContext?.({
    contentId: post.id,
    contentType: post.type,
    draft: {
      title: snapshot.title,
      excerpt: snapshot.excerpt,
      fields: snapshot.fields ?? {},
      body: snapshot.body,
    },
  });
  return client;
}
