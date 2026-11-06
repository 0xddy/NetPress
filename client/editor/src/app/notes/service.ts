import { apiFetch } from "@netpress/editor-sdk";
import type { MountContext } from "../../context";
export interface EditorNote {
  readonly id: number; readonly contentId: number; readonly parentId: number | null;
  readonly avatarUrl?: string | null;
  readonly userId: number | null; readonly authorName: string; readonly body: string;
  readonly status: "pending" | "approved"; readonly createdAt: string; readonly updatedAt: string;
  readonly version: number; readonly statusChange: null | "resolved" | "reopen";
}
export interface NoteMention { readonly id: number; readonly name: string; readonly slug: string; readonly avatarUrl?: string | null }
export function notesService(context: MountContext, type: string, contentId: number, signal: AbortSignal) {
  const base = `${context.apiBase}/content/${encodeURIComponent(type)}/${contentId}/notes`;
  return {
    mentions: (search: string) => apiFetch<{ items: NoteMention[] }>(context, `${base}/mentions?search=${encodeURIComponent(search)}`, { signal }).then(response => response.items),
    async list(): Promise<EditorNote[]> {
      const notes: EditorNote[] = [];
      for (let page = 1; ; page++) {
        const response = await apiFetch<{ items: EditorNote[]; total: number; page: number; pageSize: number }>(context, `${base}?page=${page}&pageSize=100`, { signal });
        notes.push(...response.items);
        if (notes.length >= response.total || !response.items.length) return notes;
      }
    },
    create: (body: string, parentId?: number) => apiFetch<EditorNote>(context, base, { signal, method: "POST", body: { body, parentId } }),
    update: (note: EditorNote, values: { body?: string; status?: EditorNote["status"] }) => apiFetch<EditorNote>(context, `${base}/${note.id}`, { signal, method: "PUT", body: { ...values, version: note.version } }),
    remove: (note: EditorNote) => apiFetch<void>(context, `${base}/${note.id}?version=${note.version}`, { signal, method: "DELETE" }),
  };
}
